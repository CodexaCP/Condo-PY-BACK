namespace Condo.Infrastructure.Persistence;

/// <summary>
/// Bloqueo a nivel de base de datos de las facturas: una factura nunca se elimina (ni sus cargos ni su bitacora), no vuelve atras de estado,
/// y una vez emitida no cambian su numero, timbrado, monto, detalle, fecha de emision, unidad ni edificio. Lo unico que cambia en una factura
/// es su estado (Borrador → Emitida → Anulada o Anulada por reversion). Frenan hasta una modificacion hecha a mano en la base: para una
/// correccion excepcional hay que desactivar el trigger de forma deliberada (DISABLE TRIGGER) y dejar constancia.
/// </summary>
public static class InvoiceProtection
{
    public const string InvoiceDeleteTrigger = "TR_Invoices_NoDelete";
    public const string InvoiceUpdateTrigger = "TR_Invoices_Protected";
    public const string ChargeDeleteTrigger = "TR_InvoiceCharges_NoDelete";
    public const string AuditDeleteTrigger = "TR_InvoiceAuditLogs_NoDelete";
    public const string AuditUpdateTrigger = "TR_InvoiceAuditLogs_NoUpdate";

    public const string DeleteMessage = "Una factura no se puede eliminar: se anula con motivo.";
    public const string UpdateMessage = "Una factura no se puede modificar de esa forma: solo cambia de estado (Borrador, Emitida, Anulada, Anulada por reversion).";
    public const string AuditMessage = "La bitacora de facturas es de solo insercion: no se modifica ni se borra.";

    public static string CreateInvoiceDeleteSql() =>
        $"CREATE TRIGGER [{InvoiceDeleteTrigger}] ON [Invoices] INSTEAD OF DELETE AS BEGIN THROW 50000, N'{DeleteMessage}', 1; END";

    public static string CreateInvoiceUpdateSql() =>
        $"CREATE TRIGGER [{InvoiceUpdateTrigger}] ON [Invoices] AFTER UPDATE AS BEGIN "
        // Nunca se marca como borrada.
        + "IF EXISTS (SELECT 1 FROM deleted d INNER JOIN inserted i ON i.[Id] = d.[Id] WHERE d.[IsDeleted] = 0 AND i.[IsDeleted] = 1) "
        + $"THROW 50000, N'{DeleteMessage}', 1; "
        // Anulada y anulada por reversion son finales; una emitida no vuelve a borrador.
        + "IF EXISTS (SELECT 1 FROM deleted d INNER JOIN inserted i ON i.[Id] = d.[Id] "
        + "WHERE (d.[Status] IN (N'Voided', N'Reverted') AND i.[Status] <> d.[Status]) OR (d.[Status] = N'Issued' AND i.[Status] = N'Draft')) "
        + $"THROW 50000, N'{UpdateMessage}', 1; "
        // Una vez emitida (o anulada) el documento fiscal no cambia.
        + "IF EXISTS (SELECT 1 FROM deleted d INNER JOIN inserted i ON i.[Id] = d.[Id] WHERE d.[Status] <> N'Draft' AND ("
        + "ISNULL(i.[Numero], -1) <> ISNULL(d.[Numero], -1) "
        + "OR ISNULL(i.[NumeroFormateado], N'') <> ISNULL(d.[NumeroFormateado], N'') "
        + "OR ISNULL(i.[InvoiceSeriesId], '00000000-0000-0000-0000-000000000000') <> ISNULL(d.[InvoiceSeriesId], '00000000-0000-0000-0000-000000000000') "
        + "OR i.[MontoTotal] <> d.[MontoTotal] "
        + "OR i.[DetalleSnapshotJson] <> d.[DetalleSnapshotJson] "
        + "OR ISNULL(i.[FechaEmisionUtc], '19000101') <> ISNULL(d.[FechaEmisionUtc], '19000101') "
        + "OR i.[UnitId] <> d.[UnitId] OR i.[BuildingId] <> d.[BuildingId] OR i.[CompanyId] <> d.[CompanyId])) "
        + $"THROW 50000, N'{UpdateMessage}', 1; "
        + "END";

    public static string CreateChargeDeleteSql() =>
        $"CREATE TRIGGER [{ChargeDeleteTrigger}] ON [InvoiceCharges] INSTEAD OF DELETE AS BEGIN THROW 50000, N'{DeleteMessage}', 1; END";

    public static string CreateAuditDeleteSql() =>
        $"CREATE TRIGGER [{AuditDeleteTrigger}] ON [InvoiceAuditLogs] INSTEAD OF DELETE AS BEGIN THROW 50000, N'{AuditMessage}', 1; END";

    public static string CreateAuditUpdateSql() =>
        $"CREATE TRIGGER [{AuditUpdateTrigger}] ON [InvoiceAuditLogs] AFTER UPDATE AS BEGIN THROW 50000, N'{AuditMessage}', 1; END";

    public static string DropSql(string trigger) => $"DROP TRIGGER IF EXISTS [{trigger}]";
}
