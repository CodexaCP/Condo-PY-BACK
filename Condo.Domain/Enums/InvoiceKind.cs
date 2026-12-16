namespace Condo.Domain.Enums;

/// <summary>Origen de la factura: la emitida al publicar la liquidación, o la de mora emitida a mano.</summary>
public enum InvoiceKind
{
    Period = 1,
    LateFee = 2
}
