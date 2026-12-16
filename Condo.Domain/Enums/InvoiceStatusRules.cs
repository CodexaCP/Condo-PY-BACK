namespace Condo.Domain.Enums;

/// <summary>
/// Ciclo de vida de la factura (unica fuente de verdad). Una factura nunca se elimina: solo cambia de estado.
/// Borrador → Emitida (emitir) | Anulada por reversion (descartar sin numero).
/// Emitida → Anulada (anular con motivo; el numero queda consumido) | Anulada por reversion (despublicar el periodo sin pagos; el numero se puede reutilizar).
/// Anulada y Anulada por reversion son finales.
/// </summary>
public static class InvoiceStatusRules
{
    /// <summary>Factura vigente: la que todavia cubre sus cargos (borrador o emitida). Anulada y revertida ya no.</summary>
    public static bool IsLive(InvoiceStatus status) => status is InvoiceStatus.Draft or InvoiceStatus.Issued;

    public static bool CanTransition(InvoiceStatus from, InvoiceStatus to) =>
        from == to || (from, to) switch
        {
            (InvoiceStatus.Draft, InvoiceStatus.Issued) => true,
            (InvoiceStatus.Draft, InvoiceStatus.Reverted) => true,
            (InvoiceStatus.Issued, InvoiceStatus.Voided) => true,
            (InvoiceStatus.Issued, InvoiceStatus.Reverted) => true,
            _ => false
        };
}
