using System.Text.Json;
using Condo.Application.Abstractions;
using Condo.Application.Models;
using Condo.Domain.Entities;
using Condo.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace Condo.Api.Services;

/// <summary>Resultado de comprobar si un edificio puede emitir las facturas de un periodo.</summary>
public sealed record InvoiceIssuanceCheck(InvoiceSeries? Series, int UnitsToInvoice, string? Error)
{
    public bool CanIssue => Error is null && Series is not null;
}

/// <summary>Avance de la emision de facturas de un periodo (para la pantalla "Emitiendo X de N").</summary>
public sealed record InvoiceIssuanceProgress(int Total, int Issued, int Pending, bool Completed);

/// <summary>
/// Emite las facturas validas de la liquidacion. Una factura por unidad, cada una en su propia transaccion corta
/// (nunca todas las de un edificio juntas), con el correlativo del timbrado y la factura guardados en la misma transaccion:
/// si algo falla, el numero vuelve atras y no quedan saltos. Es reanudable e idempotente: un cargo se factura una sola vez,
/// y el indice unico (unidad + periodo) impide dos facturas vigentes del mismo periodo aunque dos procesos corran a la vez.
/// </summary>
public sealed class InvoiceIssuanceService(ICondoDbContext dbContext, ILogger<InvoiceIssuanceService> logger)
{
    // Cargos facturables de las unidades del periodo: los que no son mora, ni reversos, ni estan reversados, ni ya estan
    // en una factura vigente. Mora y reversos no se facturan al publicar.
    private async Task<List<ExpenseCharge>> LoadInvoiceableChargesAsync(
        Guid periodId, Guid? unitId, InvoiceKind kind, CancellationToken ct)
    {
        var reversedIds = await dbContext.ExpenseCharges.AsNoTracking()
            .Where(x => !x.IsDeleted && x.IsReversal && x.ReversalOfChargeId != null && x.ExpensePeriodId == periodId)
            .Select(x => x.ReversalOfChargeId!.Value)
            .ToListAsync(ct);

        var alreadyInvoiced = dbContext.InvoiceCharges.AsNoTracking()
            .Where(ic => !ic.IsDeleted && ic.Invoice != null && !ic.Invoice.IsDeleted
                         && ic.Invoice.Status != InvoiceStatus.Voided && ic.Invoice.Status != InvoiceStatus.Reverted)
            .Select(ic => ic.ExpenseChargeId);

        var query = dbContext.ExpenseCharges.AsNoTracking()
            .Where(x => !x.IsDeleted && !x.IsReversal && x.ExpensePeriodId == periodId
                        && x.IsLateFee == (kind == InvoiceKind.LateFee)
                        && !alreadyInvoiced.Contains(x.Id));
        if (unitId.HasValue) query = query.Where(x => x.UnitId == unitId.Value);

        var charges = await query.OrderBy(x => x.Concept).ThenBy(x => x.CreatedAtUtc).ToListAsync(ct);
        return charges.Where(c => !reversedIds.Contains(c.Id) && c.Amount > 0m).ToList();
    }

    /// <summary>Timbrado de facturas activo y vigente del edificio, y cuantas unidades faltan por facturar en el periodo.</summary>
    public async Task<InvoiceIssuanceCheck> CheckAsync(ExpensePeriod period, CancellationToken ct)
    {
        var units = (await LoadInvoiceableChargesAsync(period.Id, null, InvoiceKind.Period, ct))
            .Select(c => c.UnitId).Distinct().Count();

        var series = await FindSeriesAsync(period.BuildingId, ct);
        if (series is null)
        {
            return new InvoiceIssuanceCheck(null, units,
                "No se puede publicar: el edificio no tiene un timbrado de facturas activo y vigente. Cargá el timbrado en Facturación › Timbrados y volvé a publicar.");
        }

        var available = series.RangoHasta - series.CorrelativoActual;
        if (available < units)
        {
            return new InvoiceIssuanceCheck(series, units,
                $"No se puede publicar: el timbrado tiene {Math.Max(available, 0)} números disponibles y hacen falta {units} facturas. Cargá un timbrado nuevo antes de publicar.");
        }

        return new InvoiceIssuanceCheck(series, units, null);
    }

    public async Task<InvoiceSeries?> FindSeriesAsync(Guid buildingId, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        return await dbContext.InvoiceSeries.AsNoTracking()
            .Where(x => !x.IsDeleted && x.Activo && x.BuildingId == buildingId
                        && x.DocumentType == InvoiceSeriesDocumentType.Invoice
                        && x.VigenciaDesde <= today && x.VigenciaHasta >= today
                        && x.CorrelativoActual < x.RangoHasta)
            .OrderBy(x => x.VigenciaHasta)
            .FirstOrDefaultAsync(ct);
    }

    public async Task<InvoiceIssuanceProgress> GetProgressAsync(Guid periodId, CancellationToken ct)
    {
        var pending = (await LoadInvoiceableChargesAsync(periodId, null, InvoiceKind.Period, ct))
            .Select(c => c.UnitId).Distinct().Count();
        var issued = await dbContext.Invoices.AsNoTracking()
            .CountAsync(x => !x.IsDeleted && x.ExpensePeriodId == periodId && x.Kind == InvoiceKind.Period
                             && x.PaymentId == null && x.Status == InvoiceStatus.Issued, ct);
        return new InvoiceIssuanceProgress(issued + pending, issued, pending, pending == 0);
    }

    /// <summary>
    /// Emite un lote de facturas del periodo (la proxima tanda de unidades sin factura). Devuelve cuantas emitio.
    /// Si el timbrado se agota o vence, se detiene sin error: el periodo queda en emision y se reanuda al cargar otro timbrado.
    /// </summary>
    public async Task<int> IssueBatchAsync(ExpensePeriod period, int batchSize, Guid userId, CancellationToken ct)
    {
        var charges = await LoadInvoiceableChargesAsync(period.Id, null, InvoiceKind.Period, ct);
        var unitIds = charges.Select(c => c.UnitId).Distinct().OrderBy(x => x).Take(batchSize).ToList();

        var issued = 0;
        foreach (var unitId in unitIds)
        {
            var unitCharges = charges.Where(c => c.UnitId == unitId).ToList();
            var result = await IssueForUnitAsync(period, unitId, unitCharges, InvoiceKind.Period, userId, ct);
            if (result == IssueResult.SeriesExhausted) break;
            if (result == IssueResult.Issued) issued++;
        }

        return issued;
    }

    /// <summary>Emite la factura de mora (manual) de una unidad: los cargos de mora del periodo que todavia no estan facturados.</summary>
    public async Task<(IssueResult Result, Guid? InvoiceId)> IssueLateFeeAsync(
        ExpensePeriod period, Guid unitId, Guid userId, CancellationToken ct)
    {
        var charges = await LoadInvoiceableChargesAsync(period.Id, unitId, InvoiceKind.LateFee, ct);
        if (charges.Count == 0) return (IssueResult.NothingToInvoice, null);

        var result = await IssueForUnitAsync(period, unitId, charges, InvoiceKind.LateFee, userId, ct);
        if (result != IssueResult.Issued) return (result, null);

        var invoiceId = await dbContext.Invoices.AsNoTracking()
            .Where(x => !x.IsDeleted && x.UnitId == unitId && x.ExpensePeriodId == period.Id && x.Kind == InvoiceKind.LateFee
                        && x.Status == InvoiceStatus.Issued)
            .OrderByDescending(x => x.CreatedAtUtc)
            .Select(x => (Guid?)x.Id)
            .FirstOrDefaultAsync(ct);
        return (IssueResult.Issued, invoiceId);
    }

    /// <summary>
    /// Devuelve al timbrado los numeros de facturas que se acaban de pasar a "anulada por reversion" (despublicar el periodo), para
    /// que se vuelvan a usar. Solo se retrocede si esos numeros son la cola del timbrado y consecutivos, y la comparacion con el
    /// correlativo es atomica: si otra factura se emitio despues, no se toca nada. Devuelve cuantos numeros NO se pudieron liberar
    /// (quedan en la factura revertida, sin reutilizar). Llamar despues de guardar la reversion.
    /// </summary>
    public async Task<int> ReleaseNumbersAsync(IEnumerable<Invoice> reverted, CancellationToken ct)
    {
        var notReleased = 0;
        var groups = reverted
            .Where(x => x.InvoiceSeriesId.HasValue && x.Numero.HasValue)
            .GroupBy(x => x.InvoiceSeriesId!.Value);

        foreach (var group in groups)
        {
            var numbers = group.Select(x => x.Numero!.Value).Distinct().OrderBy(x => x).ToList();
            var min = numbers[0];
            var max = numbers[^1];
            var consecutive = numbers.Count == max - min + 1;

            var rows = 0;
            if (consecutive)
            {
                var seriesId = group.Key;
                rows = await dbContext.InvoiceSeries
                    .Where(x => x.Id == seriesId && x.CorrelativoActual == max)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.CorrelativoActual, min - 1), ct);
            }

            if (rows == 0)
            {
                notReleased += numbers.Count;
                logger.LogWarning("No se pudieron liberar {Count} numeros del timbrado {SeriesId} al revertir la publicacion.", numbers.Count, group.Key);
            }
        }

        return notReleased;
    }

    public enum IssueResult { Issued, AlreadyIssued, NothingToInvoice, SeriesExhausted }

    private async Task<IssueResult> IssueForUnitAsync(
        ExpensePeriod period, Guid unitId, List<ExpenseCharge> charges, InvoiceKind kind, Guid userId, CancellationToken ct)
    {
        if (charges.Count == 0) return IssueResult.NothingToInvoice;

        var series = await FindSeriesAsync(period.BuildingId, ct);
        if (series is null) return IssueResult.SeriesExhausted;

        var result = IssueResult.Issued;
        var strategy = dbContext.Database.CreateExecutionStrategy();
        try
        {
        await strategy.ExecuteAsync(async () =>
        {
            dbContext.ChangeTracker.Clear();
            result = IssueResult.Issued;

            await using var transaction = await dbContext.Database.BeginTransactionAsync(ct);

            // Doble comprobacion dentro de la transaccion: otro proceso pudo facturar estos cargos mientras tanto.
            var chargeIds = charges.Select(c => c.Id).ToList();
            var taken = await dbContext.InvoiceCharges.AsNoTracking().AnyAsync(ic =>
                !ic.IsDeleted && chargeIds.Contains(ic.ExpenseChargeId) && ic.Invoice != null && !ic.Invoice.IsDeleted
                && ic.Invoice.Status != InvoiceStatus.Voided && ic.Invoice.Status != InvoiceStatus.Reverted, ct);
            if (taken)
            {
                await transaction.RollbackAsync(ct);
                result = IssueResult.AlreadyIssued;
                return;
            }

            // Correlativo: comparar y cambiar (atomico). Si otro proceso se adelanto, se relee y se reintenta.
            long numero = 0;
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            for (var attempt = 0; attempt < 20; attempt++)
            {
                var current = await dbContext.InvoiceSeries.AsNoTracking()
                    .Where(x => x.Id == series.Id && !x.IsDeleted && x.Activo
                                && x.VigenciaDesde <= today && x.VigenciaHasta >= today)
                    .Select(x => new { x.CorrelativoActual, x.RangoHasta })
                    .FirstOrDefaultAsync(ct);
                if (current is null || current.CorrelativoActual >= current.RangoHasta) break;

                var expected = current.CorrelativoActual;
                var rows = await dbContext.InvoiceSeries
                    .Where(x => x.Id == series.Id && x.CorrelativoActual == expected)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.CorrelativoActual, expected + 1), ct);
                if (rows == 1) { numero = expected + 1; break; }
            }

            if (numero == 0)
            {
                await transaction.RollbackAsync(ct);
                result = IssueResult.SeriesExhausted;
                return;
            }

            var unit = await dbContext.Units.AsNoTracking().FirstAsync(x => x.Id == unitId, ct);
            var lines = charges
                .Select(c => new InvoiceLineDto { Concepto = c.Concept, ChargeType = c.ChargeType, Monto = c.Amount })
                .ToList();

            var invoice = new Invoice
            {
                CompanyId = period.CompanyId,
                BuildingId = period.BuildingId,
                UnitId = unitId,
                ExpensePeriodId = period.Id,
                PaymentId = null,
                Kind = kind,
                InvoiceSeriesId = series.Id,
                Status = InvoiceStatus.Issued,
                Numero = numero,
                NumeroFormateado = $"{series.Establecimiento}-{series.PuntoExpedicion}-{numero:D7}",
                FechaEmisionUtc = DateTime.UtcNow,
                MontoTotal = charges.Sum(c => c.Amount),
                DetalleSnapshotJson = JsonSerializer.Serialize(lines),
                CreatedByUserId = userId
            };

            // El cliente queda guardado en la factura: un documento fiscal emitido no cambia aunque despues cambie el propietario.
            var client = await BillingClientResolver.LoadLiveAsync(dbContext, unitId, ct);
            if (client is not null) BillingClientResolver.ApplySnapshot(invoice, client);

            foreach (var charge in charges)
            {
                invoice.Charges.Add(new InvoiceCharge
                {
                    CompanyId = period.CompanyId, ExpenseChargeId = charge.Id, Amount = charge.Amount
                });
            }

            dbContext.Invoices.Add(invoice);
            dbContext.InvoiceAuditLogs.Add(new InvoiceAuditLog
            {
                CompanyId = period.CompanyId,
                Invoice = invoice,
                InvoiceSeriesId = series.Id,
                Action = InvoiceAuditAction.Issued,
                UserId = userId,
                TimestampUtc = DateTime.UtcNow,
                DatosDespuesJson = JsonSerializer.Serialize(new { invoice.Status, invoice.Numero, invoice.NumeroFormateado, invoice.Kind }),
                Detalle = (kind == InvoiceKind.Period
                    ? $"Factura emitida automáticamente al publicar {period.Name} (unidad {unit.Code}): {invoice.NumeroFormateado}."
                    : $"Factura de mora emitida (unidad {unit.Code}, {period.Name}): {invoice.NumeroFormateado}.")
                    + (client is null ? " La unidad no tiene propietario ni residente: la factura quedó sin cliente." : string.Empty)
            });

            await dbContext.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        });
        }
        catch (DbUpdateException ex)
        {
            // El indice unico (unidad + periodo) corto una doble emision simultanea: la transaccion hizo rollback, el numero no se consumio.
            logger.LogWarning(ex, "Doble emision evitada para la unidad {UnitId} del periodo {PeriodId}.", unitId, period.Id);
            dbContext.ChangeTracker.Clear();
            return IssueResult.AlreadyIssued;
        }

        if (result == IssueResult.Issued)
            logger.LogInformation("Factura emitida para la unidad {UnitId} del periodo {PeriodId}.", unitId, period.Id);
        return result;
    }
}
