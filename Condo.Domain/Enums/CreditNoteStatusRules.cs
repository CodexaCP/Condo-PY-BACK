namespace Condo.Domain.Enums;

/// <summary>
/// Ciclo de vida de la nota de credito (unica fuente de verdad). Nunca se elimina: solo cambia de estado.
/// Borrador → Aprobada (aprobar y numerar) | Rechazada. Aprobada → Anulada (con motivo). Rechazada y Anulada son finales.
/// </summary>
public static class CreditNoteStatusRules
{
    public static bool CanTransition(CreditNoteStatus from, CreditNoteStatus to) =>
        from == to || (from, to) switch
        {
            (CreditNoteStatus.Draft, CreditNoteStatus.Approved) => true,
            (CreditNoteStatus.Draft, CreditNoteStatus.Rejected) => true,
            (CreditNoteStatus.Approved, CreditNoteStatus.Voided) => true,
            _ => false
        };
}
