namespace Condo.Infrastructure.Persistence;

/// <summary>
/// Bloqueo a nivel de base de datos de las notas de credito: una NC nunca se elimina (ni sus lineas, adjuntos o bitacora), no vuelve atras de
/// estado (Rechazada y Anulada son finales; Aprobada no vuelve a borrador) y, una vez que sale de borrador, no cambian su importe, factura,
/// unidad, edificio, motivo ni su numeracion y timbrado. Los datos del documento fiscal oficial (tipo, CDC, estado, observaciones) si se pueden
/// registrar. Frenan hasta una modificacion hecha a mano en la base: para una correccion excepcional hay que desactivar el trigger de forma
/// deliberada (DISABLE TRIGGER) y dejar constancia.
/// </summary>
public static class CreditNoteProtection
{
    public const string NoteDeleteTrigger = "TR_CreditNotes_NoDelete";
    public const string NoteUpdateTrigger = "TR_CreditNotes_Protected";
    public const string LineDeleteTrigger = "TR_CreditNoteLines_NoDelete";
    public const string AttachmentDeleteTrigger = "TR_CreditNoteAttachments_NoDelete";
    public const string AuditDeleteTrigger = "TR_CreditNoteAuditLogs_NoDelete";
    public const string AuditUpdateTrigger = "TR_CreditNoteAuditLogs_NoUpdate";

    public const string DeleteMessage = "Una nota de credito no se puede eliminar: se rechaza o se anula con motivo.";
    public const string UpdateMessage = "Una nota de credito no se puede modificar de esa forma: solo cambia de estado (Borrador, Aprobada, Rechazada, Anulada).";
    public const string AuditMessage = "La bitacora de notas de credito es de solo insercion: no se modifica ni se borra.";

    public static string CreateNoteDeleteSql() =>
        $"CREATE TRIGGER [{NoteDeleteTrigger}] ON [CreditNotes] INSTEAD OF DELETE AS BEGIN THROW 50000, N'{DeleteMessage}', 1; END";

    public static string CreateNoteUpdateSql() =>
        $"CREATE TRIGGER [{NoteUpdateTrigger}] ON [CreditNotes] AFTER UPDATE AS BEGIN "
        + "IF EXISTS (SELECT 1 FROM deleted d INNER JOIN inserted i ON i.[Id] = d.[Id] WHERE d.[IsDeleted] = 0 AND i.[IsDeleted] = 1) "
        + $"THROW 50000, N'{DeleteMessage}', 1; "
        + "IF EXISTS (SELECT 1 FROM deleted d INNER JOIN inserted i ON i.[Id] = d.[Id] "
        + "WHERE (d.[Status] IN (N'Rejected', N'Voided') AND i.[Status] <> d.[Status]) "
        + "OR (d.[Status] = N'Approved' AND i.[Status] IN (N'Draft', N'Rejected'))) "
        + $"THROW 50000, N'{UpdateMessage}', 1; "
        + "IF EXISTS (SELECT 1 FROM deleted d INNER JOIN inserted i ON i.[Id] = d.[Id] WHERE d.[Status] <> N'Draft' AND ("
        + "i.[Amount] <> d.[Amount] OR i.[InvoiceId] <> d.[InvoiceId] OR i.[UnitId] <> d.[UnitId] OR i.[BuildingId] <> d.[BuildingId] "
        + "OR i.[CompanyId] <> d.[CompanyId] OR i.[Motivo] <> d.[Motivo] "
        + "OR ISNULL(i.[Numero], -1) <> ISNULL(d.[Numero], -1) "
        + "OR ISNULL(i.[InvoiceSeriesId], '00000000-0000-0000-0000-000000000000') <> ISNULL(d.[InvoiceSeriesId], '00000000-0000-0000-0000-000000000000') "
        + "OR ISNULL(i.[FiscalNumero], N'') <> ISNULL(d.[FiscalNumero], N'') "
        + "OR ISNULL(i.[FiscalTimbrado], N'') <> ISNULL(d.[FiscalTimbrado], N'') "
        + "OR ISNULL(i.[FiscalFechaEmisionUtc], '19000101') <> ISNULL(d.[FiscalFechaEmisionUtc], '19000101'))) "
        + $"THROW 50000, N'{UpdateMessage}', 1; "
        + "END";

    public static string CreateLineDeleteSql() =>
        $"CREATE TRIGGER [{LineDeleteTrigger}] ON [CreditNoteLines] INSTEAD OF DELETE AS BEGIN THROW 50000, N'{DeleteMessage}', 1; END";

    public static string CreateAttachmentDeleteSql() =>
        $"CREATE TRIGGER [{AttachmentDeleteTrigger}] ON [CreditNoteAttachments] INSTEAD OF DELETE AS BEGIN THROW 50000, N'{DeleteMessage}', 1; END";

    public static string CreateAuditDeleteSql() =>
        $"CREATE TRIGGER [{AuditDeleteTrigger}] ON [CreditNoteAuditLogs] INSTEAD OF DELETE AS BEGIN THROW 50000, N'{AuditMessage}', 1; END";

    public static string CreateAuditUpdateSql() =>
        $"CREATE TRIGGER [{AuditUpdateTrigger}] ON [CreditNoteAuditLogs] AFTER UPDATE AS BEGIN THROW 50000, N'{AuditMessage}', 1; END";

    public static string DropSql(string trigger) => $"DROP TRIGGER IF EXISTS [{trigger}]";
}
