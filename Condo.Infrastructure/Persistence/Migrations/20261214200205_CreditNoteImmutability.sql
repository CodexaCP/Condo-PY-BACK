-- ============================================================
-- Migracion EF: 20261214200205_CreditNoteImmutability
-- Una nota de credito nunca se elimina. Crea los triggers que impiden borrar notas de credito, sus lineas, adjuntos y bitacora, volver atras
-- de estado (Rechazada y Anulada son finales; Aprobada no vuelve a borrador) y cambiar importe, factura, unidad, edificio, motivo, numero
-- o timbrado de una nota que ya salio de borrador. No cambia columnas ni datos. Para una correccion excepcional hay que desactivar el
-- trigger a mano (DISABLE TRIGGER) y dejar constancia.
-- Va DESPUES de 20261214190704_InvoiceImmutability.
--
-- Correr en el VPS ANTES de desplegar el codigo, con -I y -b (abortar al primer error), igual que las demas migraciones .sql de esta carpeta.
--
-- Es idempotente (revisa __EFMigrationsHistory) y verifica al final que los 6 triggers existan de verdad; si algo falta, aborta antes del
-- COMMIT y no queda nada a medias.
-- ============================================================
BEGIN TRANSACTION;
GO

IF NOT EXISTS (SELECT * FROM [__EFMigrationsHistory] WHERE [MigrationId] = N'20261214200205_CreditNoteImmutability')
BEGIN
    EXEC(N'CREATE TRIGGER [TR_CreditNotes_NoDelete] ON [CreditNotes] INSTEAD OF DELETE AS BEGIN THROW 50000, N''Una nota de credito no se puede eliminar: se rechaza o se anula con motivo.'', 1; END');
END;
GO

IF NOT EXISTS (SELECT * FROM [__EFMigrationsHistory] WHERE [MigrationId] = N'20261214200205_CreditNoteImmutability')
BEGIN
    EXEC(N'CREATE TRIGGER [TR_CreditNotes_Protected] ON [CreditNotes] AFTER UPDATE AS BEGIN IF EXISTS (SELECT 1 FROM deleted d INNER JOIN inserted i ON i.[Id] = d.[Id] WHERE d.[IsDeleted] = 0 AND i.[IsDeleted] = 1) THROW 50000, N''Una nota de credito no se puede eliminar: se rechaza o se anula con motivo.'', 1; IF EXISTS (SELECT 1 FROM deleted d INNER JOIN inserted i ON i.[Id] = d.[Id] WHERE (d.[Status] IN (N''Rejected'', N''Voided'') AND i.[Status] <> d.[Status]) OR (d.[Status] = N''Approved'' AND i.[Status] IN (N''Draft'', N''Rejected''))) THROW 50000, N''Una nota de credito no se puede modificar de esa forma: solo cambia de estado (Borrador, Aprobada, Rechazada, Anulada).'', 1; IF EXISTS (SELECT 1 FROM deleted d INNER JOIN inserted i ON i.[Id] = d.[Id] WHERE d.[Status] <> N''Draft'' AND (i.[Amount] <> d.[Amount] OR i.[InvoiceId] <> d.[InvoiceId] OR i.[UnitId] <> d.[UnitId] OR i.[BuildingId] <> d.[BuildingId] OR i.[CompanyId] <> d.[CompanyId] OR i.[Motivo] <> d.[Motivo] OR ISNULL(i.[Numero], -1) <> ISNULL(d.[Numero], -1) OR ISNULL(i.[InvoiceSeriesId], ''00000000-0000-0000-0000-000000000000'') <> ISNULL(d.[InvoiceSeriesId], ''00000000-0000-0000-0000-000000000000'') OR ISNULL(i.[FiscalNumero], N'''') <> ISNULL(d.[FiscalNumero], N'''') OR ISNULL(i.[FiscalTimbrado], N'''') <> ISNULL(d.[FiscalTimbrado], N'''') OR ISNULL(i.[FiscalFechaEmisionUtc], ''19000101'') <> ISNULL(d.[FiscalFechaEmisionUtc], ''19000101''))) THROW 50000, N''Una nota de credito no se puede modificar de esa forma: solo cambia de estado (Borrador, Aprobada, Rechazada, Anulada).'', 1; END');
END;
GO

IF NOT EXISTS (SELECT * FROM [__EFMigrationsHistory] WHERE [MigrationId] = N'20261214200205_CreditNoteImmutability')
BEGIN
    EXEC(N'CREATE TRIGGER [TR_CreditNoteLines_NoDelete] ON [CreditNoteLines] INSTEAD OF DELETE AS BEGIN THROW 50000, N''Una nota de credito no se puede eliminar: se rechaza o se anula con motivo.'', 1; END');
END;
GO

IF NOT EXISTS (SELECT * FROM [__EFMigrationsHistory] WHERE [MigrationId] = N'20261214200205_CreditNoteImmutability')
BEGIN
    EXEC(N'CREATE TRIGGER [TR_CreditNoteAttachments_NoDelete] ON [CreditNoteAttachments] INSTEAD OF DELETE AS BEGIN THROW 50000, N''Una nota de credito no se puede eliminar: se rechaza o se anula con motivo.'', 1; END');
END;
GO

IF NOT EXISTS (SELECT * FROM [__EFMigrationsHistory] WHERE [MigrationId] = N'20261214200205_CreditNoteImmutability')
BEGIN
    EXEC(N'CREATE TRIGGER [TR_CreditNoteAuditLogs_NoDelete] ON [CreditNoteAuditLogs] INSTEAD OF DELETE AS BEGIN THROW 50000, N''La bitacora de notas de credito es de solo insercion: no se modifica ni se borra.'', 1; END');
END;
GO

IF NOT EXISTS (SELECT * FROM [__EFMigrationsHistory] WHERE [MigrationId] = N'20261214200205_CreditNoteImmutability')
BEGIN
    EXEC(N'CREATE TRIGGER [TR_CreditNoteAuditLogs_NoUpdate] ON [CreditNoteAuditLogs] AFTER UPDATE AS BEGIN THROW 50000, N''La bitacora de notas de credito es de solo insercion: no se modifica ni se borra.'', 1; END');
END;
GO

IF NOT EXISTS (SELECT * FROM [__EFMigrationsHistory] WHERE [MigrationId] = N'20261214200205_CreditNoteImmutability')
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261214200205_CreditNoteImmutability', N'8.0.8');
END;
GO

IF (SELECT COUNT(*) FROM sys.triggers WHERE name IN (N'TR_CreditNotes_NoDelete', N'TR_CreditNotes_Protected', N'TR_CreditNoteLines_NoDelete', N'TR_CreditNoteAttachments_NoDelete', N'TR_CreditNoteAuditLogs_NoDelete', N'TR_CreditNoteAuditLogs_NoUpdate')) <> 6
   OR NOT EXISTS (SELECT 1 FROM [__EFMigrationsHistory] WHERE [MigrationId] = N'20261214200205_CreditNoteImmutability')
    RAISERROR(N'CreditNoteImmutability: verificacion fallida, la migracion no quedo completa. Se revierte.', 16, 1);
GO

COMMIT;
GO

SELECT N'CreditNoteImmutability OK' AS Resultado,
       (SELECT COUNT(*) FROM sys.triggers WHERE name LIKE N'TR_CreditNote%') AS Triggers;
GO
