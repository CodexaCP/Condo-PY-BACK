using Condo.Domain.Common;

namespace Condo.Domain.Entities;

/// <summary>Cargo cubierto por una factura emitida desde la liquidación. Un cargo se factura una sola vez (salvo anulación).</summary>
public class InvoiceCharge : CompanyScopedEntity
{
    public Guid InvoiceId { get; set; }
    public Guid ExpenseChargeId { get; set; }
    public decimal Amount { get; set; }

    public Invoice? Invoice { get; set; }
    public ExpenseCharge? ExpenseCharge { get; set; }
}
