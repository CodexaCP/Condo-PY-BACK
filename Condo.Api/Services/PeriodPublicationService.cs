using Condo.Application.Abstractions;
using Condo.Domain.Entities;
using Condo.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace Condo.Api.Services;

/// <summary>
/// Termina la publicacion de las liquidaciones. Publicar deja el periodo en "Emitiendo" y este servicio emite las facturas en
/// lotes escalonados (una transaccion corta por unidad). Cuando no queda ninguna unidad sin factura, el periodo pasa a Publicado
/// y recien ahi los propietarios lo ven y reciben su aviso. Es reanudable: si el proceso se corta o el timbrado se agota, el
/// periodo queda en Emitiendo y la proxima pasada sigue donde quedo, sin duplicar ni dejar huecos.
/// </summary>
public sealed class PeriodPublicationService(
    ICondoDbContext dbContext, InvoiceIssuanceService issuance, PushDispatcher pushDispatcher, ILogger<PeriodPublicationService> logger)
{
    public const int DefaultBatchSize = 20;

    /// <summary>Una pasada sobre todos los periodos en emision. Devuelve cuantas facturas emitio.</summary>
    public async Task<int> ProcessAllAsync(int batchSize, CancellationToken ct)
    {
        var periodIds = await dbContext.ExpensePeriods.AsNoTracking()
            .Where(x => !x.IsDeleted && x.Status == ExpensePeriodStatus.Issuing)
            .OrderBy(x => x.CreatedAtUtc)
            .Select(x => x.Id)
            .ToListAsync(ct);

        var total = 0;
        foreach (var id in periodIds)
        {
            try
            {
                total += await ProcessPeriodAsync(id, batchSize, ct);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Error emitiendo las facturas del periodo {PeriodId}; se reintenta en la proxima pasada.", id);
                dbContext.ChangeTracker.Clear();
            }
        }

        return total;
    }

    /// <summary>Emite un lote del periodo y, si ya no queda ninguna unidad sin factura, lo publica. Devuelve cuantas emitio.</summary>
    public async Task<int> ProcessPeriodAsync(Guid periodId, int batchSize, CancellationToken ct)
    {
        var period = await dbContext.ExpensePeriods.AsNoTracking()
            .FirstOrDefaultAsync(x => !x.IsDeleted && x.Id == periodId && x.Status == ExpensePeriodStatus.Issuing, ct);
        if (period is null) return 0;

        var publisherId = await dbContext.ExpenseSettlements.AsNoTracking()
            .Where(x => !x.IsDeleted && x.ExpensePeriodId == periodId)
            .Select(x => x.PublishedByUserId)
            .FirstOrDefaultAsync(ct) ?? Guid.Empty;

        var issued = await issuance.IssueBatchAsync(period, batchSize, publisherId, ct);

        var progress = await issuance.GetProgressAsync(periodId, ct);
        if (!progress.Completed)
        {
            // Sin avance y con unidades pendientes: casi seguro el timbrado se agoto o vencio.
            if (issued == 0) await WarnStalledAsync(period, publisherId, progress.Pending, ct);
            return issued;
        }

        await FinishAsync(periodId, ct);
        return issued;
    }

    private async Task FinishAsync(Guid periodId, CancellationToken ct)
    {
        dbContext.ChangeTracker.Clear();
        var period = await dbContext.ExpensePeriods.FirstOrDefaultAsync(x => !x.IsDeleted && x.Id == periodId, ct);
        if (period is null || period.Status != ExpensePeriodStatus.Issuing) return;

        var settlement = await dbContext.ExpenseSettlements
            .FirstOrDefaultAsync(x => !x.IsDeleted && x.ExpensePeriodId == periodId, ct);

        period.Status = ExpensePeriodStatus.Published;
        if (settlement is not null) settlement.PublishedAtUtc = DateTime.UtcNow;
        await dbContext.SaveChangesAsync(ct);

        await NotifyAsync(period, ct);
    }

    // Aviso a cada unidad con su factura. Se puede apagar por edificio (aviso de periodo publicado), igual que antes.
    private async Task NotifyAsync(ExpensePeriod period, CancellationToken ct)
    {
        if (!await NoticeRules.IsActiveAsync(dbContext, period.BuildingId, NoticeKind.PeriodPublished, ct)) return;

        var invoices = await dbContext.Invoices.AsNoTracking()
            .Where(x => !x.IsDeleted && x.ExpensePeriodId == period.Id && x.Kind == InvoiceKind.Period
                        && x.PaymentId == null && x.Status == InvoiceStatus.Issued)
            .Select(x => new { x.Id, x.UnitId, UnitCode = x.Unit != null ? x.Unit.Code : string.Empty, x.NumeroFormateado, x.MontoTotal })
            .ToListAsync(ct);
        if (invoices.Count == 0) return;

        var unitIds = invoices.Select(i => i.UnitId).ToList();
        var owners = await dbContext.UnitOwners.AsNoTracking()
            .Where(x => !x.IsDeleted && unitIds.Contains(x.UnitId))
            .Select(x => new { x.UnitId, UserId = x.OwnerId })
            .ToListAsync(ct);
        var residents = await dbContext.UnitResidents.AsNoTracking()
            .Where(x => !x.IsDeleted && x.EndDate == null && unitIds.Contains(x.UnitId)
                        && x.Resident != null && !x.Resident.IsDeleted && x.Resident.ApplicationUserId != null)
            .Select(x => new { x.UnitId, UserId = x.Resident!.ApplicationUserId!.Value })
            .ToListAsync(ct);
        var recipientsByUnit = owners.Concat(residents)
            .GroupBy(x => x.UnitId)
            .ToDictionary(g => g.Key, g => g.Select(x => x.UserId).Distinct().ToList());

        foreach (var invoice in invoices)
        {
            if (!recipientsByUnit.TryGetValue(invoice.UnitId, out var recipients) || recipients.Count == 0) continue;

            var title = $"Tu factura de {period.Name} ya está disponible";
            var body = $"Factura {invoice.NumeroFormateado} de la unidad {invoice.UnitCode}. Tocá para verla y pagarla.";

            foreach (var recipient in recipients)
            {
                dbContext.Notifications.Add(new Notification
                {
                    CompanyId = period.CompanyId,
                    RecipientId = recipient,
                    Type = NotificationType.InvoiceIssued,
                    Title = title,
                    Body = body,
                    EntityType = "Invoice",
                    EntityId = invoice.Id
                });
            }

            await dbContext.SaveChangesAsync(ct);
            await pushDispatcher.NotifyUsersAsync(recipients, title, body, "Invoice", invoice.Id, ct);
        }
    }

    // Avisa a quien publico que la emision esta detenida. A lo sumo una vez cada 6 horas por periodo.
    private async Task WarnStalledAsync(ExpensePeriod period, Guid publisherId, int pending, CancellationToken ct)
    {
        if (publisherId == Guid.Empty) return;

        var since = DateTime.UtcNow.AddHours(-6);
        var alreadyWarned = await dbContext.Notifications.AsNoTracking().AnyAsync(x =>
            x.Type == NotificationType.InvoiceIssuanceStalled && x.EntityId == period.Id && x.CreatedAtUtc >= since, ct);
        if (alreadyWarned) return;

        const string title = "La publicación del período está detenida";
        var body = $"Faltan {pending} facturas de {period.Name}: el timbrado de facturas está agotado, vencido o inactivo. Cargá un timbrado nuevo y la emisión sigue sola.";

        dbContext.Notifications.Add(new Notification
        {
            CompanyId = period.CompanyId,
            RecipientId = publisherId,
            Type = NotificationType.InvoiceIssuanceStalled,
            Title = title,
            Body = body,
            EntityType = "ExpensePeriod",
            EntityId = period.Id
        });
        await dbContext.SaveChangesAsync(ct);
        await pushDispatcher.NotifyUserAsync(publisherId, title, body, "ExpensePeriod", period.Id, ct);
    }
}

/// <summary>Proceso de fondo: retoma cada pocos segundos los periodos que estan emitiendo facturas.</summary>
public sealed class PeriodPublicationWorker(IServiceScopeFactory scopeFactory, ILogger<PeriodPublicationWorker> logger) : BackgroundService
{
    private static readonly TimeSpan BusyInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan IdleInterval = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan StartDelay = TimeSpan.FromSeconds(10);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(StartDelay, stoppingToken);

            while (!stoppingToken.IsCancellationRequested)
            {
                var worked = 0;
                try
                {
                    using var scope = scopeFactory.CreateScope();
                    var service = scope.ServiceProvider.GetRequiredService<PeriodPublicationService>();
                    worked = await service.ProcessAllAsync(PeriodPublicationService.DefaultBatchSize, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Error en la emision de facturas de los periodos publicados.");
                }

                await Task.Delay(worked > 0 ? BusyInterval : IdleInterval, stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
            // El servicio se esta deteniendo.
        }
    }
}
