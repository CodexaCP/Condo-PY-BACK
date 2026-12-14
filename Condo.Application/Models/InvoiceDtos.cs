using Condo.Domain.Enums;

namespace Condo.Application.Models;

public class InvoiceSeriesDto
{
    public Guid Id { get; set; }
    public Guid CompanyId { get; set; }
    public Guid BuildingId { get; set; }
    public string BuildingName { get; set; } = string.Empty;
    public InvoiceSeriesDocumentType DocumentType { get; set; }
    public string Ruc { get; set; } = string.Empty;
    public string RazonSocial { get; set; } = string.Empty;
    public string Establecimiento { get; set; } = string.Empty;
    public string PuntoExpedicion { get; set; } = string.Empty;
    public string NumeroTimbrado { get; set; } = string.Empty;
    public long RangoDesde { get; set; }
    public long RangoHasta { get; set; }
    public long CorrelativoActual { get; set; }
    public long NumerosDisponibles { get; set; }
    public DateOnly VigenciaDesde { get; set; }
    public DateOnly VigenciaHasta { get; set; }
    public bool Activo { get; set; }
    public bool ProximoAAgotarse { get; set; }
    public bool ProximoAVencer { get; set; }
    public string DireccionEstablecimiento { get; set; } = string.Empty;
    public string ActividadEconomica { get; set; } = string.Empty;
    public string? ImprentaNumeroHabilitacion { get; set; }
    public string? ImprentaRuc { get; set; }
    public string? ImprentaRazonSocial { get; set; }
    public string? FieldPositionsJson { get; set; }
    public string? ReferenceScanUrl { get; set; }
    public bool HideFrame { get; set; }
    public bool HalfPage { get; set; }
}

public class FieldOffsetDto
{
    public float Dx { get; set; }
    public float Dy { get; set; }
    public float? FontSize { get; set; }
    public float? Width { get; set; }
    public bool? Hidden { get; set; }
}

public class UpdateInvoiceSeriesCalibrationRequest
{
    public Dictionary<string, FieldOffsetDto> Positions { get; set; } = new();
    public string? ReferenceScanUrl { get; set; }
    public bool HideFrame { get; set; }
    public bool HalfPage { get; set; }
}

public class CreateInvoiceSeriesRequest
{
    public Guid BuildingId { get; set; }
    public InvoiceSeriesDocumentType DocumentType { get; set; } = InvoiceSeriesDocumentType.Invoice;
    public string Ruc { get; set; } = string.Empty;
    public string RazonSocial { get; set; } = string.Empty;
    public string Establecimiento { get; set; } = string.Empty;
    public string PuntoExpedicion { get; set; } = string.Empty;
    public string NumeroTimbrado { get; set; } = string.Empty;
    public long RangoDesde { get; set; }
    public long RangoHasta { get; set; }
    public long ProximoNumero { get; set; }
    public DateOnly VigenciaDesde { get; set; }
    public DateOnly VigenciaHasta { get; set; }
    public string DireccionEstablecimiento { get; set; } = string.Empty;
    public string ActividadEconomica { get; set; } = string.Empty;
    public string? ImprentaNumeroHabilitacion { get; set; }
    public string? ImprentaRuc { get; set; }
    public string? ImprentaRazonSocial { get; set; }
}

public class InvoiceLineDto
{
    public string Concepto { get; set; } = string.Empty;
    public ExpenseChargeType? ChargeType { get; set; }
    public decimal Monto { get; set; }
}

public class InvoiceDto
{
    public Guid Id { get; set; }
    public Guid CompanyId { get; set; }
    public Guid BuildingId { get; set; }
    public string BuildingName { get; set; } = string.Empty;
    public Guid UnitId { get; set; }
    public string UnitCode { get; set; } = string.Empty;
    // null en las facturas emitidas al publicar la liquidacion (no nacen de un pago).
    public Guid? PaymentId { get; set; }
    public Guid? ExpensePeriodId { get; set; }
    public InvoiceKind Kind { get; set; }
    public Guid? InvoiceSeriesId { get; set; }
    public string? SeriesRazonSocial { get; set; }
    public string? SeriesRuc { get; set; }
    public string? SeriesNumeroTimbrado { get; set; }
    public string? SeriesEstablecimiento { get; set; }
    public string? SeriesPuntoExpedicion { get; set; }
    public DateOnly? SeriesVigenciaDesde { get; set; }
    public DateOnly? SeriesVigenciaHasta { get; set; }
    // Direccion del establecimiento y actividad economica declaradas en el timbrado (salen en el encabezado del emisor).
    public string? SeriesDireccionEstablecimiento { get; set; }
    public string? SeriesActividadEconomica { get; set; }
    public string? BuildingAddress { get; set; }
    public string? BuildingPhone { get; set; }
    public DateOnly? PeriodDueDate { get; set; }
    public int? PeriodYear { get; set; }
    public int? PeriodMonth { get; set; }
    public decimal UnitCoefficient { get; set; }
    // Suma de cargos Ordinary de TODAS las unidades del edificio en el periodo (presupuesto sobre el que
    // se aplica el coeficiente). Se calcula aparte porque no depende de esta factura sino del periodo entero.
    public decimal BuildingOrdinaryTotal { get; set; }
    public string? FieldPositionsJson { get; set; }
    public bool HideFrame { get; set; }
    public bool HalfPage { get; set; }
    public string? ClienteNombre { get; set; }
    public string? ClienteDocumento { get; set; }
    public string? ClienteTipoDocumento { get; set; }
    public string? ClienteDireccion { get; set; }
    public string? ClienteEmail { get; set; }
    // true = el cliente se completo despues con el propietario vigente al migrar (la factura se emitio antes de guardar el cliente).
    public bool ClienteReconstruido { get; set; }
    public InvoiceStatus Status { get; set; }
    public long? Numero { get; set; }
    public string? NumeroFormateado { get; set; }
    public decimal MontoTotal { get; set; }
    public List<InvoiceLineDto> Detalle { get; set; } = new();
    public DateTime? FechaEmisionUtc { get; set; }
    public DateTime? FechaAnulacionUtc { get; set; }
    public string? MotivoAnulacion { get; set; }
    public Guid? ReemplazadaPorInvoiceId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}

// ─── Consulta / trazabilidad de facturas ────────────────────────────────────

public class InvoiceLedgerQuery
{
    public Guid? BuildingId { get; set; }
    public Guid? UnitId { get; set; }
    public InvoiceStatus? Status { get; set; }
    public int? Year { get; set; }
    public int? Month { get; set; }
    public DateOnly? From { get; set; }
    public DateOnly? To { get; set; }
    public string? Search { get; set; }
    public Guid? OwnerPaymentId { get; set; }
    public string? SortBy { get; set; }
    public string? SortDir { get; set; }
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 25;
}

public class InvoiceLedgerRowDto
{
    // Factura
    public Guid Id { get; set; }
    public InvoiceStatus Status { get; set; }
    public long? Numero { get; set; }
    public string? NumeroFormateado { get; set; }
    public decimal MontoTotal { get; set; }
    public DateTime? FechaEmisionUtc { get; set; }
    public DateTime? FechaAnulacionUtc { get; set; }
    public string? MotivoAnulacion { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public int LineCount { get; set; }
    public decimal MoraTotal { get; set; }

    // Emisor / timbrado
    public string? SeriesRazonSocial { get; set; }
    public string? SeriesRuc { get; set; }
    public string? SeriesNumeroTimbrado { get; set; }
    public string? SeriesEstablecimiento { get; set; }
    public string? SeriesPuntoExpedicion { get; set; }

    // Edificio, unidad y cliente
    public Guid BuildingId { get; set; }
    public string BuildingName { get; set; } = string.Empty;
    public Guid UnitId { get; set; }
    public string UnitCode { get; set; } = string.Empty;
    public string? ClienteNombre { get; set; }
    public string? ClienteDocumento { get; set; }
    // true = el cliente se completo despues, con el propietario vigente al migrar (no es necesariamente el de la emision).
    public bool ClienteReconstruido { get; set; }

    // Comprobante (unidad + periodo) y liquidacion
    public Guid ExpensePeriodId { get; set; }
    public int PeriodYear { get; set; }
    public int PeriodMonth { get; set; }
    public string PeriodName { get; set; } = string.Empty;
    public string PeriodStatus { get; set; } = string.Empty;
    public DateOnly PeriodDueDate { get; set; }
    public decimal ComprobanteTotal { get; set; }
    public string? LiquidationStatus { get; set; }
    public DateTime? LiquidationApprovedAtUtc { get; set; }
    public string? LiquidationApprovedBy { get; set; }
    public DateTime? LiquidationPublishedAtUtc { get; set; }
    public string? LiquidationPublishedBy { get; set; }

    // Pago (vacio en las facturas emitidas al publicar la liquidacion)
    public Guid? PaymentId { get; set; }
    public string PaymentReference { get; set; } = string.Empty;
    public DateOnly PaymentDate { get; set; }
    public decimal PaymentAmount { get; set; }
    public Guid? OwnerPaymentId { get; set; }
    public string? OwnerPaymentReference { get; set; }
    public string? OwnerPaymentStatus { get; set; }
    public string? OwnerName { get; set; }
    public string? OwnerPaymentReviewedBy { get; set; }
    public DateTime? OwnerPaymentResolvedAtUtc { get; set; }
}

public class InvoiceLedgerSummaryDto
{
    public int DraftCount { get; set; }
    public int IssuedCount { get; set; }
    public int VoidedCount { get; set; }
    // Anuladas por reversion (periodo despublicado): aparte de las anuladas con motivo.
    public int ReversedCount { get; set; }
    public decimal DraftAmount { get; set; }
    public decimal IssuedAmount { get; set; }
    public decimal VoidedAmount { get; set; }
    public decimal ReversedAmount { get; set; }
}

public class InvoiceLedgerDto
{
    public List<InvoiceLedgerRowDto> Items { get; set; } = new();
    public int TotalCount { get; set; }
    public int Page { get; set; }
    public int PageSize { get; set; }
    public InvoiceLedgerSummaryDto Summary { get; set; } = new();
}

public class CreateInvoiceDraftRequest
{
    public Guid PaymentId { get; set; }
}

public class CreateOwnerPaymentInvoiceDraftsRequest
{
    public Guid OwnerPaymentId { get; set; }
}

// Avance de la emision de facturas al publicar un periodo ("Emitiendo X de N").
public class PeriodIssuanceProgressDto
{
    public Guid ExpensePeriodId { get; set; }
    public ExpensePeriodStatus Status { get; set; }
    public int Total { get; set; }
    public int Issued { get; set; }
    public int Pending { get; set; }
    public bool Completed { get; set; }
}

public class IssueLateFeeInvoiceRequest
{
    public Guid ExpensePeriodId { get; set; }
    public Guid UnitId { get; set; }
}

public class EmitInvoiceRequest
{
    public Guid InvoiceSeriesId { get; set; }
}

public class VoidInvoiceRequest
{
    public string Motivo { get; set; } = string.Empty;
}

// Embudo de facturacion: pagos aprobados sin factura, borradores sin emitir, y emitidas — para
// detectar visualmente pagos que se quedaron sin facturar en vez de depender de que alguien lo note.
public class InvoiceFunnelDto
{
    public int PaymentsWithoutInvoice { get; set; }
    public int DraftsNotEmitted { get; set; }
    public int Issued { get; set; }
    public int Page { get; set; }
    public int PageSize { get; set; }
    public List<InvoiceFunnelPaymentItemDto> PaymentsWithoutInvoiceItems { get; set; } = new();
}

public class InvoiceFunnelPaymentItemDto
{
    public Guid PaymentId { get; set; }
    public Guid BuildingId { get; set; }
    public string BuildingName { get; set; } = string.Empty;
    public string UnitCode { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public DateOnly PaymentDate { get; set; }
    public string Reference { get; set; } = string.Empty;
}

// Cliente de una factura despues de actualizarlo con los datos actuales del propietario.
public class InvoiceClientDto
{
    public string? ClienteNombre { get; set; }
    public string? ClienteDocumento { get; set; }
    public string? ClienteTipoDocumento { get; set; }
    public string? ClienteDireccion { get; set; }
    public string? ClienteEmail { get; set; }
    public bool ClienteReconstruido { get; set; }
}
