using System.Text.Json;
using Condo.Application.Abstractions;
using Condo.Domain.Entities;
using Condo.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace Condo.Api.Services;

/// <summary>
/// Que hacer con las notas de credito cuando se anula una factura o se despublica un periodo: una NC aprobada ya bajo el saldo con cargos de
/// reverso, asi que bloquea la operacion (hay que anularla primero); las NC en borrador todavia no movieron nada y pasan solas a Rechazada.
/// </summary>
public static class CreditNoteImpact
{
    /// <summary>Numeros (o ids, si no tienen numero) de las NC aprobadas sobre esas facturas.</summary>
    public static async Task<List<string>> ApprovedNumbersAsync(ICondoDbContext dbContext, IReadOnlyCollection<Guid> invoiceIds, CancellationToken ct)
    {
        if (invoiceIds.Count == 0) return [];
        var rows = await dbContext.CreditNotes.AsNoTracking()
            .Where(x => !x.IsDeleted && x.Status == CreditNoteStatus.Approved && invoiceIds.Contains(x.InvoiceId))
            .Select(x => new { x.Id, x.FiscalNumero })
            .ToListAsync(ct);
        return rows.Select(x => x.FiscalNumero ?? x.Id.ToString()[..8]).ToList();
    }

    /// <summary>Rechaza las NC en borrador de esas facturas (con motivo y auditoria). No guarda: lo hace el llamador en su SaveChanges.</summary>
    public static async Task<int> RejectDraftsAsync(
        ICondoDbContext dbContext, IReadOnlyCollection<Guid> invoiceIds, string motivo, Guid userId, CancellationToken ct)
    {
        if (invoiceIds.Count == 0) return 0;
        if (motivo.Length > 500) motivo = motivo[..500];

        var drafts = await dbContext.CreditNotes
            .Where(x => !x.IsDeleted && x.Status == CreditNoteStatus.Draft && invoiceIds.Contains(x.InvoiceId))
            .ToListAsync(ct);
        var now = DateTime.UtcNow;
        foreach (var draft in drafts)
        {
            draft.Status = CreditNoteStatus.Rejected;
            draft.RejectionReason = motivo;
            draft.RejectedAtUtc = now;
            draft.RejectedByUserId = userId;
            dbContext.CreditNoteAuditLogs.Add(new CreditNoteAuditLog
            {
                CompanyId = draft.CompanyId,
                CreditNoteId = draft.Id,
                Action = CreditNoteAuditAction.Rejected,
                UserId = userId,
                TimestampUtc = now,
                DatosAntesJson = JsonSerializer.Serialize(new { Status = CreditNoteStatus.Draft }),
                DatosDespuesJson = JsonSerializer.Serialize(new { draft.Status, draft.RejectionReason }),
                Detalle = $"Nota de crédito rechazada automáticamente. Motivo: {motivo}."
            });
        }
        return drafts.Count;
    }
}
