namespace Condo.Domain.Enums;

public enum InvoiceStatus
{
    Draft = 1,
    Issued = 2,
    Voided = 3,
    // Anulada por reversion: se despublico el periodo (error humano, sin pagos). No es una anulacion contable: el numero se puede volver a usar.
    Reverted = 4
}
