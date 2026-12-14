using Condo.Application.Localization;
using System.Linq.Expressions;
using System.Text.Json;
using Condo.Api.Documents;
using Condo.Api.Services;
using Condo.Application.Abstractions;
using Condo.Application.Models;
using Condo.Domain.Entities;
using Condo.Domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using QuestPDF.Fluent;

namespace Condo.Api.Controllers;

// Nota de credito interna: ajuste sobre una factura ya emitida. Nunca modifica ni reemplaza la
// factura original — se crea en borrador (sin efecto en el saldo), y recien al aprobarse (rol
// superior al que la crea) genera los ExpenseCharge de reverso que bajan el saldo real. El
// documento fiscal oficial de la NC (papel o electronico) se registra aparte, en cualquier momento.
[ApiController]
[Authorize]
[Route("api/credit-notes")]
[RequiresCapability("EmitsInvoices")]
public class CreditNotesController(
    ICondoDbContext dbContext, IAccessScopeService accessScope, ITenantContext tenantContext, OwnerCreditService credits,
    PushDispatcher pushDispatcher) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<CreditNoteDto>>> GetAll(
        [FromQuery] Guid? invoiceId,
        [FromQuery] Guid? buildingId,
        [FromQuery] CreditNoteStatus? status,
        CancellationToken cancellationToken)
    {
        var accessibleBuildingIds = await accessScope.GetAccessibleBuildingIdsAsync(cancellationToken);

        var query = dbContext.CreditNotes.AsNoTracking().Where(x => !x.IsDeleted);

        if (!accessScope.IsSuperAdmin)
        {
            if (accessScope.IsCompanyAdmin && accessScope.CompanyId.HasValue)
                query = query.Where(x => x.CompanyId == accessScope.CompanyId.Value);
            else
                query = query.Where(x => accessibleBuildingIds.Contains(x.BuildingId));
        }

        if (invoiceId.HasValue) query = query.Where(x => x.InvoiceId == invoiceId.Value);
        if (buildingId.HasValue) query = query.Where(x => x.BuildingId == buildingId.Value);
        if (status.HasValue) query = query.Where(x => x.Status == status.Value);

        var rows = await query
            .OrderByDescending(x => x.CreatedAtUtc)
            .Select(ToRowProjection)
            .ToListAsync(cancellationToken);

        return Ok(rows.Select(r => ToDto(r, [], [])).ToList());
    }

    // Cargos que componen una factura: los ligados al emitirla desde la liquidacion; en las anteriores, los que cubrio su pago.
    private async Task<List<Guid>> LoadInvoiceChargeIdsAsync(Invoice invoice, CancellationToken cancellationToken)
    {
        if (invoice.PaymentId is null)
        {
            return await dbContext.InvoiceCharges.AsNoTracking()
                .Where(x => !x.IsDeleted && x.InvoiceId == invoice.Id)
                .Select(x => x.ExpenseChargeId)
                .ToListAsync(cancellationToken);
        }

        return await dbContext.PaymentAllocations.AsNoTracking()
            .Where(a => !a.IsDeleted && a.PaymentId == invoice.PaymentId)
            .Select(a => a.ExpenseChargeId)
            .Distinct()
            .ToListAsync(cancellationToken);
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<CreditNoteDto>> GetById(Guid id, CancellationToken cancellationToken)
    {
        var row = await LoadRowAsync(id, cancellationToken);
        if (row is null) return NotFound();

        if (!await accessScope.CanAccessBuildingAsync(row.BuildingId, cancellationToken)) return Forbid();

        var lines = await LoadLinesAsync(id, cancellationToken);
        var attachments = await LoadAttachmentsAsync(id, cancellationToken);
        var dto = ToDto(row, lines, attachments);
        await EnrichWithInvoiceDataAsync(dto, cancellationToken);
        return Ok(dto);
    }

    // Cargos del comprobante de esta factura que todavia admiten ajuste (para armar el formulario
    // de "nueva NC" en el front sin que tenga que adivinar los ExpenseChargeId).
    [HttpGet("adjustable-charges")]
    public async Task<ActionResult<IReadOnlyList<AdjustableChargeDto>>> GetAdjustableCharges(
        [FromQuery] Guid invoiceId, CancellationToken cancellationToken)
    {
        var invoice = await dbContext.Invoices.AsNoTracking()
            .FirstOrDefaultAsync(x => !x.IsDeleted && x.Id == invoiceId, cancellationToken);
        if (invoice is null) return NotFound();
        if (!await accessScope.CanAccessBuildingAsync(invoice.BuildingId, cancellationToken)) return Forbid();

        var invoiceChargeIds = await LoadInvoiceChargeIdsAsync(invoice, cancellationToken);
        var charges = await dbContext.ExpenseCharges
            .AsNoTracking()
            .Where(c => !c.IsDeleted && !c.IsReversal && invoiceChargeIds.Contains(c.Id))
            .ToListAsync(cancellationToken);

        // Ajustado y pagado de TODOS los cargos en dos consultas (antes eran dos por cargo). Se suma en memoria para no depender de la
        // suma decimal del proveedor SQL.
        var chargeIds = charges.Select(c => c.Id).ToList();
        var adjustedRows = await dbContext.CreditNoteLines.AsNoTracking()
            .Where(l => !l.IsDeleted && chargeIds.Contains(l.ExpenseChargeId) && l.CreditNote!.Status == CreditNoteStatus.Approved)
            .Select(l => new { l.ExpenseChargeId, l.Amount })
            .ToListAsync(cancellationToken);
        var adjustedByCharge = adjustedRows.GroupBy(x => x.ExpenseChargeId).ToDictionary(g => g.Key, g => g.Sum(x => x.Amount));
        var paidRows = await dbContext.PaymentAllocations.AsNoTracking()
            .Where(a => !a.IsDeleted && chargeIds.Contains(a.ExpenseChargeId) && a.Payment != null && !a.Payment.IsReversed)
            .Select(a => new { a.ExpenseChargeId, a.AllocatedAmount })
            .ToListAsync(cancellationToken);
        var paidByCharge = paidRows.GroupBy(x => x.ExpenseChargeId).ToDictionary(g => g.Key, g => g.Sum(x => x.AllocatedAmount));

        var result = new List<AdjustableChargeDto>();
        foreach (var charge in charges)
        {
            var alreadyAdjusted = adjustedByCharge.GetValueOrDefault(charge.Id);
            var alreadyPaid = paidByCharge.GetValueOrDefault(charge.Id);

            result.Add(new AdjustableChargeDto
            {
                ExpenseChargeId = charge.Id,
                Concept = charge.Concept,
                ChargeType = charge.ChargeType,
                Amount = charge.Amount,
                AlreadyAdjusted = alreadyAdjusted,
                Adjustable = charge.Amount - alreadyAdjusted,
                AlreadyPaid = alreadyPaid
            });
        }

        return Ok(result.Where(x => x.Adjustable > 0).OrderBy(x => x.Concept).ToList());
    }

    [HttpPost]
    public async Task<ActionResult<CreditNoteDto>> Create([FromBody] CreateCreditNoteRequest request, CancellationToken cancellationToken)
    {
        if (!CanCreateCreditNotes()) return Forbid();

        var motivo = request.Motivo?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(motivo) || motivo.Length > 500)
            return BadRequest("El motivo es obligatorio (máximo 500 caracteres).");

        if (request.Lines is null || request.Lines.Count == 0)
            return BadRequest("La nota de crédito debe tener al menos una línea de ajuste.");

        var invoice = await dbContext.Invoices
            .FirstOrDefaultAsync(x => !x.IsDeleted && x.Id == request.InvoiceId, cancellationToken);
        if (invoice is null) return BadRequest("La factura no existe.");
        if (invoice.Status != InvoiceStatus.Issued)
            return BadRequest("Solo se puede emitir una nota de crédito sobre una factura emitida.");

        if (!await accessScope.CanAccessBuildingAsync(invoice.BuildingId, cancellationToken)) return Forbid();

        // Los cargos ajustables son los que efectivamente componen el comprobante de esta factura
        // (los que su Payment cubrio), no cualquier cargo de la unidad/periodo.
        var validChargeIds = (await LoadInvoiceChargeIdsAsync(invoice, cancellationToken)).ToHashSet();

        var lineErrors = new List<string>();
        var newLines = new List<CreditNoteLine>();
        decimal total = 0;

        foreach (var lineRequest in request.Lines)
        {
            if (!validChargeIds.Contains(lineRequest.ExpenseChargeId))
            {
                lineErrors.Add($"El cargo {lineRequest.ExpenseChargeId} no pertenece al comprobante de esta factura.");
                continue;
            }

            if (lineRequest.Amount <= 0)
            {
                lineErrors.Add("El importe de cada línea debe ser mayor a cero.");
                continue;
            }

            var (error, _) = await ValidateLineAmountAsync(lineRequest.ExpenseChargeId, lineRequest.Amount, null, cancellationToken);
            if (error is not null)
            {
                lineErrors.Add(error);
                continue;
            }

            newLines.Add(new CreditNoteLine
            {
                CompanyId = invoice.CompanyId,
                ExpenseChargeId = lineRequest.ExpenseChargeId,
                Amount = lineRequest.Amount,
                Concept = string.IsNullOrWhiteSpace(lineRequest.Concept) ? null : lineRequest.Concept.Trim()
            });
            total += lineRequest.Amount;
        }

        if (lineErrors.Count > 0) return BadRequest(string.Join(" ", lineErrors));

        var creditNote = new CreditNote
        {
            CompanyId = invoice.CompanyId,
            BuildingId = invoice.BuildingId,
            UnitId = invoice.UnitId,
            InvoiceId = invoice.Id,
            Motivo = motivo,
            Amount = total,
            Status = CreditNoteStatus.Draft,
            CreatedByUserId = tenantContext.UserId
        };
        foreach (var line in newLines) creditNote.Lines.Add(line);

        dbContext.CreditNotes.Add(creditNote);
        await dbContext.SaveChangesAsync(cancellationToken);

        await LogAsync(creditNote.Id, creditNote.CompanyId, CreditNoteAuditAction.Created, before: null,
            after: new { creditNote.Id, creditNote.InvoiceId, creditNote.Amount, creditNote.Status },
            detalle: $"Borrador creado sobre la factura {invoice.NumeroFormateado ?? invoice.Id.ToString()}. Motivo: {motivo}.",
            cancellationToken);

        var row = await LoadRowAsync(creditNote.Id, cancellationToken);
        var lines = await LoadLinesAsync(creditNote.Id, cancellationToken);
        return CreatedAtAction(nameof(GetById), new { id = creditNote.Id }, ToDto(row!, lines, []));
    }

    // Aprobar Y numerar es un solo paso obligatorio, igual que Invoice.Emit(): sin timbrado NC
    // valido no hay aprobacion. El correlativo se incrementa atomicamente en la misma transaccion
    // que genera los ExpenseCharge de reverso — si el timbrado esta agotado/vencido, se revierte
    // todo (la NC sigue en Draft, no queda "aprobada a medias" sin numero).
    [HttpPost("{id:guid}/approve")]
    public async Task<ActionResult<CreditNoteDto>> Approve(Guid id, [FromBody] ApproveCreditNoteRequest request, CancellationToken cancellationToken)
    {
        if (!CanApproveCreditNotes()) return Forbid();

        var creditNote = await dbContext.CreditNotes
            .Include(x => x.Lines)
            .FirstOrDefaultAsync(x => !x.IsDeleted && x.Id == id, cancellationToken);
        if (creditNote is null) return NotFound();

        if (!await accessScope.CanAccessBuildingAsync(creditNote.BuildingId, cancellationToken)) return Forbid();
        if (creditNote.Status != CreditNoteStatus.Draft)
            return Conflict("Solo se puede aprobar una nota de crédito en borrador.");

        // La factura pudo anularse despues de armar el borrador: sin factura emitida no hay nada que ajustar.
        var invoiceStatus = await dbContext.Invoices.AsNoTracking()
            .Where(x => x.Id == creditNote.InvoiceId).Select(x => (InvoiceStatus?)x.Status).FirstOrDefaultAsync(cancellationToken);
        if (invoiceStatus != InvoiceStatus.Issued)
            return Conflict("La factura de esta nota de crédito ya no está emitida: no se puede aprobar.");

        var series = await dbContext.InvoiceSeries
            .AsNoTracking()
            .FirstOrDefaultAsync(x => !x.IsDeleted && x.Id == request.InvoiceSeriesId, cancellationToken);

        if (series is null) return BadRequest("El timbrado no existe.");
        if (series.DocumentType != InvoiceSeriesDocumentType.CreditNote)
            return BadRequest("El timbrado seleccionado no está registrado para notas de crédito.");
        if (series.BuildingId != creditNote.BuildingId)
            return BadRequest("El timbrado no corresponde al edificio de la nota de crédito.");

        // Revalidar contra el estado actual: pudo haber cambiado desde que se armo el borrador
        // (otra NC aprobada sobre el mismo cargo, un pago nuevo aplicado, etc).
        foreach (var line in creditNote.Lines)
        {
            var (error, _) = await ValidateLineAmountAsync(line.ExpenseChargeId, line.Amount, creditNote.Id, cancellationToken);
            if (error is not null) return Conflict(error);
        }

        var beforeSnapshot = new { creditNote.Status, creditNote.Numero };
        var exhausted = false;
        CreditNoteNotice? approvedNotice = null;

        var strategy = dbContext.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            dbContext.ChangeTracker.Clear();
            exhausted = false;
            approvedNotice = null;
            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);

            var connection = dbContext.Database.GetDbConnection();
            await using var command = connection.CreateCommand();
            command.Transaction = transaction.GetDbTransaction();
            command.CommandText = """
                UPDATE InvoiceSeries
                SET CorrelativoActual = CorrelativoActual + 1
                OUTPUT INSERTED.CorrelativoActual
                WHERE Id = @seriesId
                  AND IsDeleted = 0
                  AND Activo = 1
                  AND CorrelativoActual < RangoHasta
                  AND CAST(GETUTCDATE() AS date) BETWEEN VigenciaDesde AND VigenciaHasta
                """;
            var parameter = command.CreateParameter();
            parameter.ParameterName = "@seriesId";
            parameter.Value = request.InvoiceSeriesId;
            command.Parameters.Add(parameter);

            var scalar = await command.ExecuteScalarAsync(cancellationToken);
            if (scalar is null or DBNull)
            {
                await transaction.RollbackAsync(cancellationToken);
                exhausted = true;
                return;
            }

            var numero = Convert.ToInt64(scalar);

            var tracked = await dbContext.CreditNotes.Include(x => x.Lines)
                .FirstAsync(x => x.Id == id, cancellationToken);

            var totalExcess = 0m;

            foreach (var line in tracked.Lines)
            {
                var originalCharge = await dbContext.ExpenseCharges
                    .FirstAsync(x => x.Id == line.ExpenseChargeId, cancellationToken);

                // El excedente se calcula ANTES de crear el reverso (compara contra lo ya pagado del
                // cargo original), sino GetLineExcessAsync se veria a si misma como "ya ajustado".
                totalExcess += await GetLineExcessAsync(line, cancellationToken);

                dbContext.ExpenseCharges.Add(new ExpenseCharge
                {
                    CompanyId = tracked.CompanyId,
                    ExpensePeriodId = originalCharge.ExpensePeriodId,
                    UnitId = originalCharge.UnitId,
                    ChargeType = ExpenseChargeType.Adjustment,
                    IsLateFee = false,
                    Concept = $"Nota de crédito: {originalCharge.Concept}",
                    Amount = -line.Amount,
                    Notes = line.Concept ?? tracked.Motivo,
                    IsReversal = true,
                    ReversalOfChargeId = originalCharge.Id,
                    SourceCreditNoteId = tracked.Id
                });
            }

            tracked.InvoiceSeriesId = series.Id;
            tracked.Numero = numero;
            tracked.FiscalNumero = $"{series.Establecimiento}-{series.PuntoExpedicion}-{numero:D7}";
            tracked.FiscalTimbrado = series.NumeroTimbrado;
            tracked.FiscalFechaEmisionUtc = DateTime.UtcNow;

            if (totalExcess > 0)
            {
                var ownerId = await GetUnitOwnerIdAsync(tracked.UnitId, cancellationToken);
                if (ownerId.HasValue)
                {
                    await credits.AddCreditNoteExcessLotAsync(ownerId.Value, tracked.CompanyId, totalExcess, tracked.Id, tracked.FiscalNumero, cancellationToken);
                }
            }

            tracked.Status = CreditNoteStatus.Approved;
            tracked.ApprovedAtUtc = DateTime.UtcNow;
            tracked.ApprovedByUserId = tenantContext.UserId;

            dbContext.CreditNoteAuditLogs.Add(new CreditNoteAuditLog
            {
                CompanyId = tracked.CompanyId,
                CreditNoteId = tracked.Id,
                Action = CreditNoteAuditAction.Approved,
                UserId = tenantContext.UserId,
                TimestampUtc = DateTime.UtcNow,
                DatosAntesJson = JsonSerializer.Serialize(beforeSnapshot),
                DatosDespuesJson = JsonSerializer.Serialize(new { tracked.Status, tracked.ApprovedAtUtc, tracked.Numero, tracked.FiscalNumero }),
                Detalle = $"Nota de crédito aprobada y numerada como {tracked.FiscalNumero} (timbrado {tracked.FiscalTimbrado}) por {Money.Format(tracked.Amount)}."
            });

            approvedNotice = await AddCreditNoteNoticeAsync(
                tracked, NotificationType.CreditNoteApproved, "Se aprobó una nota de crédito",
                (number, invoiceNumber) => $"Se aprobó la nota de crédito {number} por {Money.Format(tracked.Amount)} sobre tu factura {invoiceNumber}. Motivo: {tracked.Motivo}.",
                cancellationToken);

            await dbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        });

        if (exhausted)
            return Conflict("El timbrado está agotado, vencido o inactivo. Cargá un nuevo timbrado antes de aprobar.");

        await PushNoticeAsync(approvedNotice, cancellationToken);

        var row = await LoadRowAsync(id, cancellationToken);
        var lines = await LoadLinesAsync(id, cancellationToken);
        var attachments = await LoadAttachmentsAsync(id, cancellationToken);
        return Ok(ToDto(row!, lines, attachments));
    }

    [HttpPost("{id:guid}/reject")]
    public async Task<ActionResult<CreditNoteDto>> Reject(Guid id, [FromBody] RejectCreditNoteRequest request, CancellationToken cancellationToken)
    {
        if (!CanApproveCreditNotes()) return Forbid();

        var motivo = request.Motivo?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(motivo) || motivo.Length > 500)
            return BadRequest("El motivo de rechazo es obligatorio (máximo 500 caracteres).");

        var creditNote = await dbContext.CreditNotes.FirstOrDefaultAsync(x => !x.IsDeleted && x.Id == id, cancellationToken);
        if (creditNote is null) return NotFound();

        if (!await accessScope.CanAccessBuildingAsync(creditNote.BuildingId, cancellationToken)) return Forbid();
        if (creditNote.Status != CreditNoteStatus.Draft)
            return Conflict("Solo se puede rechazar una nota de crédito en borrador.");

        var beforeSnapshot = new { creditNote.Status };

        creditNote.Status = CreditNoteStatus.Rejected;
        creditNote.RejectionReason = motivo;
        creditNote.RejectedAtUtc = DateTime.UtcNow;
        creditNote.RejectedByUserId = tenantContext.UserId;
        await dbContext.SaveChangesAsync(cancellationToken);

        await LogAsync(creditNote.Id, creditNote.CompanyId, CreditNoteAuditAction.Rejected, before: beforeSnapshot,
            after: new { creditNote.Status, creditNote.RejectionReason },
            detalle: $"Nota de crédito rechazada. Motivo: {motivo}.", cancellationToken);

        var row = await LoadRowAsync(id, cancellationToken);
        var lines = await LoadLinesAsync(id, cancellationToken);
        return Ok(ToDto(row!, lines, []));
    }

    [HttpPost("{id:guid}/void")]
    public async Task<ActionResult<CreditNoteDto>> Void(Guid id, [FromBody] VoidCreditNoteRequest request, CancellationToken cancellationToken)
    {
        if (!CanApproveCreditNotes()) return Forbid();

        var motivo = request.Motivo?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(motivo) || motivo.Length > 500)
            return BadRequest("El motivo de anulación es obligatorio (máximo 500 caracteres).");

        var creditNote = await dbContext.CreditNotes.FirstOrDefaultAsync(x => !x.IsDeleted && x.Id == id, cancellationToken);
        if (creditNote is null) return NotFound();

        if (!await accessScope.CanAccessBuildingAsync(creditNote.BuildingId, cancellationToken)) return Forbid();
        if (creditNote.Status != CreditNoteStatus.Approved)
            return Conflict("Solo se puede anular una nota de crédito aprobada.");

        var beforeSnapshot = new { creditNote.Status };
        CreditNoteNotice? voidedNotice = null;

        var strategy = dbContext.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            dbContext.ChangeTracker.Clear();
            voidedNotice = null;
            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);

            var tracked = await dbContext.CreditNotes.FirstAsync(x => x.Id == id, cancellationToken);

            // Contra-reverso de cada cargo que genero esta NC al aprobarse — mismo mecanismo que
            // ExpenseChargesController.Reverse, sin tocar el cargo original ni perder trazabilidad.
            var reversalCharges = await dbContext.ExpenseCharges
                .Where(x => !x.IsDeleted && x.SourceCreditNoteId == tracked.Id)
                .ToListAsync(cancellationToken);

            foreach (var reversal in reversalCharges)
            {
                var alreadyUndone = await dbContext.ExpenseCharges
                    .AnyAsync(x => !x.IsDeleted && x.ReversalOfChargeId == reversal.Id, cancellationToken);
                if (alreadyUndone) continue;

                dbContext.ExpenseCharges.Add(new ExpenseCharge
                {
                    CompanyId = reversal.CompanyId,
                    ExpensePeriodId = reversal.ExpensePeriodId,
                    UnitId = reversal.UnitId,
                    ChargeType = ExpenseChargeType.Adjustment,
                    IsLateFee = false,
                    Concept = $"Anulación de nota de crédito: {reversal.Concept}",
                    Amount = -reversal.Amount,
                    Notes = $"Anula el ajuste de la nota de crédito. Motivo: {motivo}",
                    IsReversal = true,
                    ReversalOfChargeId = reversal.Id,
                    SourceCreditNoteId = tracked.Id
                });
            }

            tracked.Status = CreditNoteStatus.Voided;
            tracked.VoidReason = motivo;
            tracked.VoidedAtUtc = DateTime.UtcNow;
            tracked.VoidedByUserId = tenantContext.UserId;

            dbContext.CreditNoteAuditLogs.Add(new CreditNoteAuditLog
            {
                CompanyId = tracked.CompanyId,
                CreditNoteId = tracked.Id,
                Action = CreditNoteAuditAction.Voided,
                UserId = tenantContext.UserId,
                TimestampUtc = DateTime.UtcNow,
                DatosAntesJson = JsonSerializer.Serialize(beforeSnapshot),
                DatosDespuesJson = JsonSerializer.Serialize(new { tracked.Status, tracked.VoidReason }),
                Detalle = $"Nota de crédito anulada. Motivo: {motivo}."
            });

            // Aviso a propietarios y residentes: el saldo vuelve a su valor anterior.
            voidedNotice = await AddCreditNoteNoticeAsync(
                tracked, NotificationType.CreditNoteVoided, "Se anuló una nota de crédito",
                (number, invoiceNumber) => $"La nota de crédito {number} por {Money.Format(tracked.Amount)} sobre tu factura {invoiceNumber} fue anulada. Motivo: {motivo}. El saldo vuelve a su valor anterior.",
                cancellationToken);

            await dbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        });

        await PushNoticeAsync(voidedNotice, cancellationToken);

        var row = await LoadRowAsync(id, cancellationToken);
        var lines = await LoadLinesAsync(id, cancellationToken);
        var attachments = await LoadAttachmentsAsync(id, cancellationToken);
        return Ok(ToDto(row!, lines, attachments));
    }

    // PDF de la NC con el modelo del edificio: estandar de Expenses (colores de la marca) o, si el
    // edificio usa modelos propios, el mismo formato en blanco y negro. Personal del edificio, o el
    // propietario/residente de la unidad cuando la NC ya esta aprobada.
    [HttpGet("{id:guid}/pdf")]
    public async Task<IActionResult> DownloadPdf(Guid id, CancellationToken cancellationToken)
    {
        var creditNote = await dbContext.CreditNotes.AsNoTracking()
            .Where(x => !x.IsDeleted && x.Id == id)
            .Select(x => new
            {
                x.Id, x.InvoiceId, x.BuildingId, x.UnitId, x.Status, x.Motivo, x.Amount, x.CreatedAtUtc,
                x.RejectionReason, x.VoidReason, x.FiscalNumero, x.FiscalTimbrado, x.FiscalFechaEmisionUtc,
                x.FiscalCdc, x.FiscalEstado,
                BuildingName = x.Building != null ? x.Building.Name : string.Empty,
                BuildingAddress = x.Building != null ? x.Building.Address : null,
                BuildingPhone = x.Building != null ? ((x.Building.ContactPhonePrefix ?? "") + " " + (x.Building.ContactPhone ?? "")).Trim() : null,
                UseStandardTemplates = x.Building == null || x.Building.UseStandardTemplates,
                UnitCode = x.Unit != null ? x.Unit.Code : string.Empty,
                InvoiceNumero = x.Invoice != null ? x.Invoice.NumeroFormateado : null,
                InvoiceFecha = x.Invoice != null ? x.Invoice.FechaEmisionUtc : null,
                // Emisor: el timbrado de la NC; mientras no esta numerada, el de la factura original.
                RazonSocial = x.Series != null ? x.Series.RazonSocial : x.Invoice != null && x.Invoice.Series != null ? x.Invoice.Series.RazonSocial : null,
                Ruc = x.Series != null ? x.Series.Ruc : x.Invoice != null && x.Invoice.Series != null ? x.Invoice.Series.Ruc : null,
                VigenciaDesde = x.Series != null ? x.Series.VigenciaDesde : (DateOnly?)null,
                VigenciaHasta = x.Series != null ? x.Series.VigenciaHasta : (DateOnly?)null
            })
            .FirstOrDefaultAsync(cancellationToken);
        if (creditNote is null) return NotFound();

        var isStaff = await accessScope.CanAccessBuildingAsync(creditNote.BuildingId, cancellationToken);
        if (!isStaff && !(creditNote.Status is CreditNoteStatus.Approved or CreditNoteStatus.Voided && creditNote.FiscalNumero != null && await IsLinkedToUnitAsync(creditNote.UnitId, cancellationToken)))
            return Forbid();

        var lines = await LoadLinesAsync(id, cancellationToken);
        var (clienteNombre, clienteDocumento, clienteTipoDocumento) = await LoadClientAsync(creditNote.InvoiceId, creditNote.UnitId, cancellationToken);

        var data = new CreditNotePdfData(
            creditNote.BuildingName, creditNote.BuildingAddress, creditNote.BuildingPhone,
            creditNote.RazonSocial, creditNote.Ruc, creditNote.FiscalTimbrado,
            creditNote.VigenciaDesde, creditNote.VigenciaHasta,
            creditNote.FiscalNumero, creditNote.FiscalFechaEmisionUtc, creditNote.CreatedAtUtc,
            creditNote.InvoiceNumero, creditNote.InvoiceFecha,
            clienteNombre, clienteDocumento, clienteTipoDocumento, creditNote.UnitCode,
            creditNote.Motivo, creditNote.Amount, creditNote.Status,
            creditNote.RejectionReason, creditNote.VoidReason, creditNote.FiscalCdc, creditNote.FiscalEstado,
            lines.Select(l => new CreditNotePdfLine(string.IsNullOrWhiteSpace(l.Concept) ? l.ChargeConcept : l.Concept, l.Amount)).ToList());

        var pdfBytes = new CreditNotePdfDocument(data, creditNote.UseStandardTemplates).GeneratePdf();

        var fileNameSuffix = creditNote.FiscalNumero is not null
            ? creditNote.FiscalNumero.Replace("-", "_")
            : $"borrador_{creditNote.Id.ToString()[..8]}";
        return File(pdfBytes, "application/pdf", $"nota_credito_{creditNote.UnitCode}_{fileNameSuffix}.pdf");
    }

    [HttpPut("{id:guid}/fiscal-data")]
    public async Task<ActionResult<CreditNoteDto>> RegisterFiscalData(
        Guid id, [FromBody] RegisterCreditNoteFiscalDataRequest request, CancellationToken cancellationToken)
    {
        if (!CanCreateCreditNotes()) return Forbid();

        var creditNote = await dbContext.CreditNotes.FirstOrDefaultAsync(x => !x.IsDeleted && x.Id == id, cancellationToken);
        if (creditNote is null) return NotFound();
        if (!await accessScope.CanAccessBuildingAsync(creditNote.BuildingId, cancellationToken)) return Forbid();

        var beforeSnapshot = new
        {
            creditNote.FiscalDocumentType, creditNote.FiscalCdc, creditNote.FiscalEstado, creditNote.FiscalObservaciones
        };

        creditNote.FiscalDocumentType = request.DocumentType;
        creditNote.FiscalCdc = Trim(request.Cdc, 100);
        creditNote.FiscalEstado = Trim(request.Estado, 100);
        creditNote.FiscalObservaciones = Trim(request.Observaciones, 1000);
        await dbContext.SaveChangesAsync(cancellationToken);

        await LogAsync(creditNote.Id, creditNote.CompanyId, CreditNoteAuditAction.FiscalDataRegistered, before: beforeSnapshot,
            after: new { creditNote.FiscalDocumentType, creditNote.FiscalCdc, creditNote.FiscalEstado },
            detalle: "Datos del documento fiscal oficial registrados/actualizados.", cancellationToken);

        var row = await LoadRowAsync(id, cancellationToken);
        var lines = await LoadLinesAsync(id, cancellationToken);
        var attachments = await LoadAttachmentsAsync(id, cancellationToken);
        return Ok(ToDto(row!, lines, attachments));
    }

    [HttpPost("{id:guid}/attachments")]
    public async Task<ActionResult<CreditNoteAttachmentDto>> AddAttachment(
        Guid id, [FromBody] AddCreditNoteAttachmentRequest request, CancellationToken cancellationToken)
    {
        if (!CanCreateCreditNotes()) return Forbid();

        if (string.IsNullOrWhiteSpace(request.Url) || string.IsNullOrWhiteSpace(request.FileName))
            return BadRequest("La URL y el nombre del archivo son obligatorios.");

        var creditNote = await dbContext.CreditNotes.FirstOrDefaultAsync(x => !x.IsDeleted && x.Id == id, cancellationToken);
        if (creditNote is null) return NotFound();
        if (!await accessScope.CanAccessBuildingAsync(creditNote.BuildingId, cancellationToken)) return Forbid();

        var attachment = new CreditNoteAttachment
        {
            CompanyId = creditNote.CompanyId,
            CreditNoteId = creditNote.Id,
            Url = request.Url.Trim(),
            FileName = request.FileName.Trim(),
            Kind = request.Kind,
            UploadedByUserId = tenantContext.UserId
        };
        dbContext.CreditNoteAttachments.Add(attachment);
        await dbContext.SaveChangesAsync(cancellationToken);

        await LogAsync(creditNote.Id, creditNote.CompanyId, CreditNoteAuditAction.AttachmentAdded, before: null,
            after: new { attachment.Id, attachment.FileName, attachment.Kind },
            detalle: $"Adjunto agregado: {attachment.FileName}.", cancellationToken);

        return Ok(new CreditNoteAttachmentDto
        {
            Id = attachment.Id,
            Url = attachment.Url,
            FileName = attachment.FileName,
            Kind = attachment.Kind,
            UploadedByUserId = attachment.UploadedByUserId,
            UploadedAtUtc = attachment.UploadedAtUtc
        });
    }

    [HttpDelete("{id:guid}/attachments/{attachmentId:guid}")]
    public async Task<IActionResult> DeleteAttachment(Guid id, Guid attachmentId, CancellationToken cancellationToken)
    {
        if (!CanCreateCreditNotes()) return Forbid();

        var creditNote = await dbContext.CreditNotes.FirstOrDefaultAsync(x => !x.IsDeleted && x.Id == id, cancellationToken);
        if (creditNote is null) return NotFound();
        if (!await accessScope.CanAccessBuildingAsync(creditNote.BuildingId, cancellationToken)) return Forbid();

        // Solo mientras la nota esta en borrador: aprobada, rechazada o anulada es documentacion fiscal y no se quita nada.
        if (creditNote.Status != CreditNoteStatus.Draft)
            return Conflict("Solo se pueden quitar adjuntos de una nota de crédito en borrador.");

        var attachment = await dbContext.CreditNoteAttachments
            .FirstOrDefaultAsync(x => !x.IsDeleted && x.Id == attachmentId && x.CreditNoteId == id, cancellationToken);
        if (attachment is null) return NotFound();

        attachment.IsDeleted = true;
        await dbContext.SaveChangesAsync(cancellationToken);

        await LogAsync(creditNote.Id, creditNote.CompanyId, CreditNoteAuditAction.AttachmentRemoved, before: null,
            after: new { attachment.Id, attachment.FileName },
            detalle: $"Adjunto eliminado: {attachment.FileName}.", cancellationToken);

        return NoContent();
    }

    // ─── Helpers ──────────────────────────────────────────────────────────────

    private bool CanCreateCreditNotes() =>
        accessScope.IsSuperAdmin ||
        accessScope.IsCompanyAdmin ||
        string.Equals(tenantContext.Role, "BuildingManager", StringComparison.OrdinalIgnoreCase);

    // Aprobar/rechazar/anular es lo que efectivamente mueve el saldo — mismo nivel que hoy publica
    // o rechaza la liquidacion de expensas, un escalon por encima de quien arma el borrador.
    private bool CanApproveCreditNotes() =>
        accessScope.IsSuperAdmin || accessScope.IsCompanyAdmin;

    // Verifica que el importe de una linea no exceda lo que todavia se puede ajustar de ese cargo
    // (monto original menos lo ya reducido por otras NC Approved). Si el cargo ya tenia pagos por
    // encima del nuevo monto neto, el excedente NO bloquea la NC: se acredita como saldo a favor
    // del propietario al aprobar (ver GetExcessAsync/Approve), trazado a esta NC.
    private async Task<(string? Error, decimal Adjustable)> ValidateLineAmountAsync(
        Guid expenseChargeId, decimal amount, Guid? excludeCreditNoteId, CancellationToken cancellationToken)
    {
        var charge = await dbContext.ExpenseCharges
            .AsNoTracking()
            .FirstOrDefaultAsync(x => !x.IsDeleted && x.Id == expenseChargeId, cancellationToken);
        if (charge is null) return ($"El cargo {expenseChargeId} no existe.", 0);
        if (charge.IsReversal) return ($"El cargo {expenseChargeId} ya es una reversión, no se puede ajustar con una NC.", 0);

        var alreadyAdjusted = await GetAlreadyAdjustedAsync(expenseChargeId, excludeCreditNoteId, cancellationToken);

        var adjustable = charge.Amount - alreadyAdjusted;
        if (amount > adjustable)
            return ($"El cargo \"{charge.Concept}\" solo admite un ajuste de hasta {Money.Format(adjustable)} (ya tiene {Money.Format(alreadyAdjusted)} ajustados).", adjustable);

        return (null, adjustable);
    }

    private async Task<decimal> GetAlreadyAdjustedAsync(Guid expenseChargeId, Guid? excludeCreditNoteId, CancellationToken cancellationToken) =>
        await dbContext.CreditNoteLines
            .AsNoTracking()
            .Where(l => !l.IsDeleted && l.ExpenseChargeId == expenseChargeId
                        && l.CreditNote!.Status == CreditNoteStatus.Approved
                        && (!excludeCreditNoteId.HasValue || l.CreditNoteId != excludeCreditNoteId.Value))
            .SumAsync(l => (decimal?)l.Amount, cancellationToken) ?? 0m;

    // Cuanto excedente deja una linea aprobada: lo ya pagado del cargo menos lo que queda neto
    // despues de este ajuste (y de los previos ya aprobados). Positivo = hay que acreditarlo.
    private async Task<decimal> GetLineExcessAsync(CreditNoteLine line, CancellationToken cancellationToken)
    {
        var charge = await dbContext.ExpenseCharges.AsNoTracking()
            .FirstAsync(x => x.Id == line.ExpenseChargeId, cancellationToken);
        var alreadyAdjusted = await GetAlreadyAdjustedAsync(line.ExpenseChargeId, line.CreditNoteId, cancellationToken);
        var alreadyPaid = await dbContext.PaymentAllocations.AsNoTracking()
            .Where(a => !a.IsDeleted && a.ExpenseChargeId == line.ExpenseChargeId && a.Payment != null && !a.Payment.IsReversed)
            .SumAsync(a => (decimal?)a.AllocatedAmount, cancellationToken) ?? 0m;

        var netAfter = charge.Amount - alreadyAdjusted - line.Amount;
        return Math.Max(0, alreadyPaid - netAfter);
    }

    // Dueño principal de la unidad, a quien se le acredita el excedente. Igual criterio que ya usan
    // Invoice/AccountStatements para resolver "el propietario" de una unidad.
    private async Task<Guid?> GetUnitOwnerIdAsync(Guid unitId, CancellationToken cancellationToken) =>
        await dbContext.UnitOwners.AsNoTracking()
            .Where(x => !x.IsDeleted && x.UnitId == unitId)
            .OrderByDescending(x => x.IsPrimary).ThenBy(x => x.CreatedAtUtc)
            .Select(x => (Guid?)x.OwnerId)
            .FirstOrDefaultAsync(cancellationToken);

    private async Task<bool> IsLinkedToUnitAsync(Guid unitId, CancellationToken cancellationToken)
    {
        var userId = tenantContext.UserId;

        if (await dbContext.UnitOwners.AsNoTracking()
                .AnyAsync(x => !x.IsDeleted && x.UnitId == unitId && x.OwnerId == userId, cancellationToken))
            return true;

        return await dbContext.UnitResidents.AsNoTracking()
            .AnyAsync(x => !x.IsDeleted && x.UnitId == unitId && x.EndDate == null
                           && x.Resident != null && !x.Resident.IsDeleted && x.Resident.ApplicationUserId == userId, cancellationToken);
    }

    // Cliente de la NC: el mismo de la factura que ajusta (el que quedo guardado al emitirla; si no lo tiene, el actual de la unidad).
    private async Task<(string? Nombre, string? Documento, string? TipoDocumento)> LoadClientAsync(Guid invoiceId, Guid unitId, CancellationToken cancellationToken)
    {
        var (client, _) = await BillingClientResolver.LoadForInvoiceAsync(dbContext, invoiceId, unitId, cancellationToken);
        return (client?.Name, client?.Document, client?.DocumentType);
    }

    // Aviso de una NC a todos los propietarios y residentes vigentes de la unidad. Agrega las notificaciones al contexto (se guardan con la
    // transaccion del llamador) y devuelve lo necesario para mandar el push DESPUES del commit. Abre la factura (estado de cuenta en la app).
    private sealed record CreditNoteNotice(List<Guid> Recipients, string Title, string Body, Guid InvoiceId);

    private async Task<CreditNoteNotice?> AddCreditNoteNoticeAsync(
        CreditNote creditNote, NotificationType type, string title, Func<string, string, string> body, CancellationToken cancellationToken)
    {
        var invoiceNumber = await dbContext.Invoices.AsNoTracking()
            .Where(x => x.Id == creditNote.InvoiceId).Select(x => x.NumeroFormateado).FirstOrDefaultAsync(cancellationToken);

        var recipients = await UnitRecipients.ResolveAsync(dbContext, creditNote.UnitId, cancellationToken);
        if (recipients.Count == 0) return null;

        var text = body(creditNote.FiscalNumero ?? creditNote.Id.ToString()[..8], invoiceNumber ?? string.Empty);
        foreach (var recipient in recipients)
        {
            dbContext.Notifications.Add(new Notification
            {
                CompanyId = creditNote.CompanyId, RecipientId = recipient, Type = type,
                Title = title, Body = text, EntityType = "Invoice", EntityId = creditNote.InvoiceId
            });
        }

        return new CreditNoteNotice(recipients, title, text, creditNote.InvoiceId);
    }

    private async Task PushNoticeAsync(CreditNoteNotice? notice, CancellationToken cancellationToken)
    {
        if (notice is null) return;
        try
        {
            await pushDispatcher.NotifyUsersAsync(notice.Recipients, notice.Title, notice.Body, "Invoice", notice.InvoiceId, cancellationToken);
        }
        catch (Exception)
        {
            // La operacion ya quedo confirmada; un fallo del push no la deshace (el aviso queda en la campana).
        }
    }

    private async Task LogAsync(Guid creditNoteId, Guid companyId, CreditNoteAuditAction action, object? before, object? after, string detalle, CancellationToken cancellationToken)
    {
        dbContext.CreditNoteAuditLogs.Add(new CreditNoteAuditLog
        {
            CompanyId = companyId,
            CreditNoteId = creditNoteId,
            Action = action,
            UserId = tenantContext.UserId,
            TimestampUtc = DateTime.UtcNow,
            DatosAntesJson = before is null ? null : JsonSerializer.Serialize(before),
            DatosDespuesJson = after is null ? null : JsonSerializer.Serialize(after),
            Detalle = detalle
        });
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private static string? Trim(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        return trimmed.Length > maxLength ? trimmed[..maxLength] : trimmed;
    }

    private async Task<List<CreditNoteLineDto>> LoadLinesAsync(Guid creditNoteId, CancellationToken cancellationToken) =>
        await dbContext.CreditNoteLines
            .AsNoTracking()
            .Where(x => !x.IsDeleted && x.CreditNoteId == creditNoteId)
            .Select(x => new CreditNoteLineDto
            {
                Id = x.Id,
                ExpenseChargeId = x.ExpenseChargeId,
                ChargeConcept = x.ExpenseCharge != null ? x.ExpenseCharge.Concept : string.Empty,
                ChargeType = x.ExpenseCharge != null ? x.ExpenseCharge.ChargeType : ExpenseChargeType.Ordinary,
                ChargeAmount = x.ExpenseCharge != null ? x.ExpenseCharge.Amount : 0,
                Amount = x.Amount,
                Concept = x.Concept
            })
            .ToListAsync(cancellationToken);

    private async Task<List<CreditNoteAttachmentDto>> LoadAttachmentsAsync(Guid creditNoteId, CancellationToken cancellationToken) =>
        await dbContext.CreditNoteAttachments
            .AsNoTracking()
            .Where(x => !x.IsDeleted && x.CreditNoteId == creditNoteId)
            .OrderBy(x => x.UploadedAtUtc)
            .Select(x => new CreditNoteAttachmentDto
            {
                Id = x.Id,
                Url = x.Url,
                FileName = x.FileName,
                Kind = x.Kind,
                UploadedByUserId = x.UploadedByUserId,
                UploadedByName = x.UploadedByUser != null ? x.UploadedByUser.FullName : null,
                UploadedAtUtc = x.UploadedAtUtc
            })
            .ToListAsync(cancellationToken);

    // Expression (no metodo/delegado suelto) para que EF Core la traduzca a SQL con sus joins. Un
    // `.Select(x => ToRow(x))` que llame a un metodo aparte NO es traducible: EF lo evalua del lado
    // del cliente materializando solo la fila de CreditNote, sin ningun Include, así que Building,
    // Unit, Invoice y CreatedByUser llegan null y todo lo que depende de ellos sale vacio/0 (bug real,
    // reportado 2026-09-22: la factura y su monto aparecian vacios en el listado y en el detalle).
    private static readonly Expression<Func<CreditNote, CreditNoteRow>> ToRowProjection = x => new CreditNoteRow(
        x.Id, x.CompanyId, x.BuildingId, x.Building != null ? x.Building.Name : string.Empty,
        x.UnitId, x.Unit != null ? x.Unit.Code : string.Empty,
        x.InvoiceId, x.Invoice != null ? x.Invoice.NumeroFormateado : null, x.Invoice != null ? x.Invoice.MontoTotal : 0,
        x.Invoice != null ? x.Invoice.Status : InvoiceStatus.Draft,
        x.Motivo, x.Amount, x.Status,
        x.CreatedByUserId, x.CreatedByUser != null ? x.CreatedByUser.FullName : null, x.CreatedAtUtc,
        x.ApprovedAtUtc, x.ApprovedByUser != null ? x.ApprovedByUser.FullName : null,
        x.RejectionReason, x.RejectedAtUtc, x.RejectedByUser != null ? x.RejectedByUser.FullName : null,
        x.VoidReason, x.VoidedAtUtc, x.VoidedByUser != null ? x.VoidedByUser.FullName : null,
        x.InvoiceSeriesId, x.Numero,
        x.FiscalDocumentType, x.FiscalNumero, x.FiscalTimbrado, x.FiscalCdc, x.FiscalFechaEmisionUtc,
        x.FiscalEstado, x.FiscalObservaciones);

    private async Task<CreditNoteRow?> LoadRowAsync(Guid id, CancellationToken cancellationToken) =>
        await dbContext.CreditNotes
            .AsNoTracking()
            .Where(x => !x.IsDeleted && x.Id == id)
            .Select(ToRowProjection)
            .FirstOrDefaultAsync(cancellationToken);

    private static CreditNoteDto ToDto(CreditNoteRow r, List<CreditNoteLineDto> lines, List<CreditNoteAttachmentDto> attachments) => new()
    {
        Id = r.Id,
        CompanyId = r.CompanyId,
        BuildingId = r.BuildingId,
        BuildingName = r.BuildingName,
        UnitId = r.UnitId,
        UnitCode = r.UnitCode,
        InvoiceId = r.InvoiceId,
        InvoiceNumeroFormateado = r.InvoiceNumeroFormateado,
        InvoiceMontoTotal = r.InvoiceMontoTotal,
        InvoiceStatus = r.InvoiceStatus,
        Motivo = r.Motivo,
        Amount = r.Amount,
        Status = r.Status,
        CreatedByUserId = r.CreatedByUserId,
        CreatedByName = r.CreatedByName,
        CreatedAtUtc = r.CreatedAtUtc,
        ApprovedAtUtc = r.ApprovedAtUtc,
        ApprovedByName = r.ApprovedByName,
        RejectionReason = string.IsNullOrEmpty(r.RejectionReason) ? null : r.RejectionReason,
        RejectedAtUtc = r.RejectedAtUtc,
        RejectedByName = r.RejectedByName,
        VoidReason = string.IsNullOrEmpty(r.VoidReason) ? null : r.VoidReason,
        VoidedAtUtc = r.VoidedAtUtc,
        VoidedByName = r.VoidedByName,
        InvoiceSeriesId = r.InvoiceSeriesId,
        Numero = r.Numero,
        FiscalDocumentType = r.FiscalDocumentType,
        FiscalNumero = r.FiscalNumero,
        FiscalTimbrado = r.FiscalTimbrado,
        FiscalCdc = r.FiscalCdc,
        FiscalFechaEmisionUtc = r.FiscalFechaEmisionUtc,
        FiscalEstado = r.FiscalEstado,
        FiscalObservaciones = r.FiscalObservaciones,
        Lines = lines,
        Attachments = attachments
    };

    // Datos de la factura ajustada (cliente, emisor/timbrado, comprobante y pago), igual de completos
    // que el detalle de Factura. Solo se cargan para el detalle (GetById/PDF), no en el listado, para
    // no pagar estos joins extra en cada fila de la tabla.
    private async Task EnrichWithInvoiceDataAsync(CreditNoteDto dto, CancellationToken cancellationToken)
    {
        var (clienteNombre, clienteDocumento, clienteTipoDocumento) = await LoadClientAsync(dto.InvoiceId, dto.UnitId, cancellationToken);
        dto.ClienteNombre = clienteNombre;
        dto.ClienteDocumento = clienteDocumento;
        dto.ClienteTipoDocumento = clienteTipoDocumento;

        var extra = await dbContext.CreditNotes.AsNoTracking()
            .Where(x => x.Id == dto.Id)
            .Select(x => new
            {
                BuildingAddress = x.Building != null ? x.Building.Address : null,
                // Emisor: el timbrado propio de la NC si ya esta numerada; mientras no, el de la factura original.
                RazonSocial = x.Series != null ? x.Series.RazonSocial : x.Invoice != null && x.Invoice.Series != null ? x.Invoice.Series.RazonSocial : null,
                Ruc = x.Series != null ? x.Series.Ruc : x.Invoice != null && x.Invoice.Series != null ? x.Invoice.Series.Ruc : null,
                Timbrado = x.Series != null ? x.Series.NumeroTimbrado : x.Invoice != null && x.Invoice.Series != null ? x.Invoice.Series.NumeroTimbrado : null,
                Establecimiento = x.Series != null ? x.Series.Establecimiento : x.Invoice != null && x.Invoice.Series != null ? x.Invoice.Series.Establecimiento : null,
                PuntoExpedicion = x.Series != null ? x.Series.PuntoExpedicion : x.Invoice != null && x.Invoice.Series != null ? x.Invoice.Series.PuntoExpedicion : null,
                PeriodName = x.Invoice != null && x.Invoice.ExpensePeriod != null ? x.Invoice.ExpensePeriod.Name : null,
                PeriodDueDate = x.Invoice != null && x.Invoice.ExpensePeriod != null ? x.Invoice.ExpensePeriod.DueDate : (DateOnly?)null,
                PaymentReference = x.Invoice != null && x.Invoice.Payment != null ? x.Invoice.Payment.Reference : null,
                PaymentDate = x.Invoice != null && x.Invoice.Payment != null ? x.Invoice.Payment.PaymentDate : (DateOnly?)null,
                PaymentAmount = x.Invoice != null && x.Invoice.Payment != null ? x.Invoice.Payment.Amount : (decimal?)null,
                OwnerPaymentId = x.Invoice != null ? x.Invoice.OwnerPaymentId : null,
                OwnerName = x.Invoice != null && x.Invoice.OwnerPayment != null && x.Invoice.OwnerPayment.Owner != null ? x.Invoice.OwnerPayment.Owner.FullName : null
            })
            .FirstOrDefaultAsync(cancellationToken);
        if (extra is null) return;

        dto.BuildingAddress = extra.BuildingAddress;
        dto.EmisorRazonSocial = extra.RazonSocial;
        dto.EmisorRuc = extra.Ruc;
        dto.EmisorTimbrado = extra.Timbrado;
        dto.EmisorEstablecimiento = extra.Establecimiento;
        dto.EmisorPuntoExpedicion = extra.PuntoExpedicion;
        dto.PeriodName = extra.PeriodName;
        dto.PeriodDueDate = extra.PeriodDueDate;
        dto.PaymentReference = extra.PaymentReference;
        dto.PaymentDate = extra.PaymentDate;
        dto.PaymentAmount = extra.PaymentAmount;
        dto.OwnerPaymentId = extra.OwnerPaymentId;
        dto.OwnerName = extra.OwnerName;
    }

    private sealed record CreditNoteRow(
        Guid Id, Guid CompanyId, Guid BuildingId, string BuildingName, Guid UnitId, string UnitCode,
        Guid InvoiceId, string? InvoiceNumeroFormateado, decimal InvoiceMontoTotal, InvoiceStatus InvoiceStatus,
        string Motivo, decimal Amount, CreditNoteStatus Status,
        Guid CreatedByUserId, string? CreatedByName, DateTime CreatedAtUtc,
        DateTime? ApprovedAtUtc, string? ApprovedByName,
        string? RejectionReason, DateTime? RejectedAtUtc, string? RejectedByName,
        string? VoidReason, DateTime? VoidedAtUtc, string? VoidedByName,
        Guid? InvoiceSeriesId, long? Numero,
        CreditNoteFiscalDocumentType? FiscalDocumentType, string? FiscalNumero, string? FiscalTimbrado,
        string? FiscalCdc, DateTime? FiscalFechaEmisionUtc, string? FiscalEstado, string? FiscalObservaciones);
}
