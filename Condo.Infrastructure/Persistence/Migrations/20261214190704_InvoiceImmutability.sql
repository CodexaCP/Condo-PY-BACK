-- ============================================================
-- Migracion EF: 20261214190704_InvoiceImmutability
-- Una factura nunca se elimina. Agrega el estado "Anulada por reversion" (Reverted, texto: no cambia la columna), hace que su numero se
-- pueda reutilizar (los indices unicos (timbrado + numero) y (unidad + periodo) lo excluyen) y crea los triggers que impiden borrar
-- facturas, sus cargos y su bitacora, volver atras de estado, y cambiar numero, timbrado, monto, detalle, fecha, unidad o edificio de una
-- factura ya emitida. Para una correccion excepcional hay que desactivar el trigger a mano (DISABLE TRIGGER) y dejar constancia.
-- Va DESPUES de 20261211182625_InvoiceFromSettlement.
--
-- Correr en el VPS ANTES de desplegar el codigo, con -I y -b (abortar al primer error):
--   /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -P '...' -C -d CondoPY -I -b -i /tmp/InvoiceImmutability.sql
--
-- Es idempotente (revisa __EFMigrationsHistory) y verifica al final que los 5 triggers y los 2 indices existan de verdad; si algo falta,
-- aborta antes del COMMIT y no queda nada a medias.
-- ============================================================
BEGIN TRANSACTION;
GO

IF NOT EXISTS (SELECT * FROM [__EFMigrationsHistory] WHERE [MigrationId] = N'20261214190704_InvoiceImmutability')
BEGIN
    DROP INDEX [IX_Invoices_InvoiceSeriesId_Numero] ON [Invoices];
END;
GO

IF NOT EXISTS (SELECT * FROM [__EFMigrationsHistory] WHERE [MigrationId] = N'20261214190704_InvoiceImmutability')
BEGIN
    DROP INDEX [IX_Invoices_UnitId_ExpensePeriodId] ON [Invoices];
END;
GO

IF NOT EXISTS (SELECT * FROM [__EFMigrationsHistory] WHERE [MigrationId] = N'20261214190704_InvoiceImmutability')
BEGIN
    EXEC(N'CREATE UNIQUE INDEX [IX_Invoices_InvoiceSeriesId_Numero] ON [Invoices] ([InvoiceSeriesId], [Numero]) WHERE [Numero] IS NOT NULL AND [Status] <> ''Reverted''');
END;
GO

IF NOT EXISTS (SELECT * FROM [__EFMigrationsHistory] WHERE [MigrationId] = N'20261214190704_InvoiceImmutability')
BEGIN
    EXEC(N'CREATE UNIQUE INDEX [IX_Invoices_UnitId_ExpensePeriodId] ON [Invoices] ([UnitId], [ExpensePeriodId]) WHERE [IsDeleted] = 0 AND [PaymentId] IS NULL AND [Kind] = ''Period'' AND [Status] NOT IN (''Voided'', ''Reverted'')');
END;
GO

IF NOT EXISTS (SELECT * FROM [__EFMigrationsHistory] WHERE [MigrationId] = N'20261214190704_InvoiceImmutability')
BEGIN
    EXEC(N'CREATE TRIGGER [TR_Invoices_NoDelete] ON [Invoices] INSTEAD OF DELETE AS BEGIN THROW 50000, N''Una factura no se puede eliminar: se anula con motivo.'', 1; END');
END;
GO

IF NOT EXISTS (SELECT * FROM [__EFMigrationsHistory] WHERE [MigrationId] = N'20261214190704_InvoiceImmutability')
BEGIN
    EXEC(N'CREATE TRIGGER [TR_Invoices_Protected] ON [Invoices] AFTER UPDATE AS BEGIN IF EXISTS (SELECT 1 FROM deleted d INNER JOIN inserted i ON i.[Id] = d.[Id] WHERE d.[IsDeleted] = 0 AND i.[IsDeleted] = 1) THROW 50000, N''Una factura no se puede eliminar: se anula con motivo.'', 1; IF EXISTS (SELECT 1 FROM deleted d INNER JOIN inserted i ON i.[Id] = d.[Id] WHERE (d.[Status] IN (N''Voided'', N''Reverted'') AND i.[Status] <> d.[Status]) OR (d.[Status] = N''Issued'' AND i.[Status] = N''Draft'')) THROW 50000, N''Una factura no se puede modificar de esa forma: solo cambia de estado (Borrador, Emitida, Anulada, Anulada por reversion).'', 1; IF EXISTS (SELECT 1 FROM deleted d INNER JOIN inserted i ON i.[Id] = d.[Id] WHERE d.[Status] <> N''Draft'' AND (ISNULL(i.[Numero], -1) <> ISNULL(d.[Numero], -1) OR ISNULL(i.[NumeroFormateado], N'''') <> ISNULL(d.[NumeroFormateado], N'''') OR ISNULL(i.[InvoiceSeriesId], ''00000000-0000-0000-0000-000000000000'') <> ISNULL(d.[InvoiceSeriesId], ''00000000-0000-0000-0000-000000000000'') OR i.[MontoTotal] <> d.[MontoTotal] OR i.[DetalleSnapshotJson] <> d.[DetalleSnapshotJson] OR ISNULL(i.[FechaEmisionUtc], ''19000101'') <> ISNULL(d.[FechaEmisionUtc], ''19000101'') OR i.[UnitId] <> d.[UnitId] OR i.[BuildingId] <> d.[BuildingId] OR i.[CompanyId] <> d.[CompanyId])) THROW 50000, N''Una factura no se puede modificar de esa forma: solo cambia de estado (Borrador, Emitida, Anulada, Anulada por reversion).'', 1; END');
END;
GO

IF NOT EXISTS (SELECT * FROM [__EFMigrationsHistory] WHERE [MigrationId] = N'20261214190704_InvoiceImmutability')
BEGIN
    EXEC(N'CREATE TRIGGER [TR_InvoiceCharges_NoDelete] ON [InvoiceCharges] INSTEAD OF DELETE AS BEGIN THROW 50000, N''Una factura no se puede eliminar: se anula con motivo.'', 1; END');
END;
GO

IF NOT EXISTS (SELECT * FROM [__EFMigrationsHistory] WHERE [MigrationId] = N'20261214190704_InvoiceImmutability')
BEGIN
    EXEC(N'CREATE TRIGGER [TR_InvoiceAuditLogs_NoDelete] ON [InvoiceAuditLogs] INSTEAD OF DELETE AS BEGIN THROW 50000, N''La bitacora de facturas es de solo insercion: no se modifica ni se borra.'', 1; END');
END;
GO

IF NOT EXISTS (SELECT * FROM [__EFMigrationsHistory] WHERE [MigrationId] = N'20261214190704_InvoiceImmutability')
BEGIN
    EXEC(N'CREATE TRIGGER [TR_InvoiceAuditLogs_NoUpdate] ON [InvoiceAuditLogs] AFTER UPDATE AS BEGIN THROW 50000, N''La bitacora de facturas es de solo insercion: no se modifica ni se borra.'', 1; END');
END;
GO

IF NOT EXISTS (SELECT * FROM [__EFMigrationsHistory] WHERE [MigrationId] = N'20261214190704_InvoiceImmutability')
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261214190704_InvoiceImmutability', N'8.0.8');
END;
GO

IF (SELECT COUNT(*) FROM sys.triggers WHERE name IN (N'TR_Invoices_NoDelete', N'TR_Invoices_Protected', N'TR_InvoiceCharges_NoDelete', N'TR_InvoiceAuditLogs_NoDelete', N'TR_InvoiceAuditLogs_NoUpdate')) <> 5
   OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Invoices_InvoiceSeriesId_Numero' AND object_id = OBJECT_ID(N'Invoices') AND filter_definition LIKE N'%Reverted%')
   OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Invoices_UnitId_ExpensePeriodId' AND object_id = OBJECT_ID(N'Invoices') AND filter_definition LIKE N'%Reverted%')
   OR NOT EXISTS (SELECT 1 FROM [__EFMigrationsHistory] WHERE [MigrationId] = N'20261214190704_InvoiceImmutability')
    RAISERROR(N'InvoiceImmutability: verificacion fallida, la migracion no quedo completa. Se revierte.', 16, 1);
GO

COMMIT;
GO

SELECT N'InvoiceImmutability OK' AS Resultado,
       (SELECT COUNT(*) FROM sys.triggers WHERE name LIKE N'TR_Invoice%') AS Triggers;
GO
