namespace Condo.Domain.Enums;

public enum InvoiceAuditAction
{
    SeriesCreated = 1,
    SeriesUpdated = 2,
    DraftCreated = 3,
    Issued = 4,
    Voided = 5,
    Printed = 6,
    ClientRefreshed = 7,
    Reverted = 8
}
