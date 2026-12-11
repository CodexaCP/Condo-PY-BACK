-- ============================================================
-- Migracion EF: 20261211182625_InvoiceFromSettlement
-- La factura valida se emite al publicar la liquidacion (ya no nace de un pago): Invoices.PaymentId pasa a aceptar NULL, se agregan
-- ExpensePeriodId y Kind, la tabla InvoiceCharges (cargos que cubre cada factura) y un indice unico filtrado (unidad + periodo) contra
-- la doble emision. Las facturas existentes completan ExpensePeriodId desde su pago y quedan con Kind = Period; no cambia ningun otro dato.
-- Va DESPUES de 20261112161401_FinanceSettingsRowVersion.
--
-- Correr en el VPS ANTES de desplegar el codigo, con -I y -b (abortar al primer error):
--   /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -P '...' -C -d CondoPY -I -b -i /tmp/InvoiceFromSettlement.sql
--
-- Es idempotente (revisa __EFMigrationsHistory) y verifica al final que la tabla, las columnas y el indice unico existan de verdad;
-- si algo falta, aborta antes del COMMIT y no queda nada a medias.
-- ============================================================
BEGIN TRANSACTION;
GO

IF NOT EXISTS (SELECT * FROM [__EFMigrationsHistory] WHERE [MigrationId] = N'20261211182625_InvoiceFromSettlement')
BEGIN
    DROP INDEX [IX_Invoices_UnitId] ON [Invoices];
END;
GO

IF NOT EXISTS (SELECT * FROM [__EFMigrationsHistory] WHERE [MigrationId] = N'20261211182625_InvoiceFromSettlement')
BEGIN
    DECLARE @var0 sysname;
    SELECT @var0 = [d].[name]
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[Invoices]') AND [c].[name] = N'PaymentId');
    IF @var0 IS NOT NULL EXEC(N'ALTER TABLE [Invoices] DROP CONSTRAINT [' + @var0 + '];');
    ALTER TABLE [Invoices] ALTER COLUMN [PaymentId] uniqueidentifier NULL;
END;
GO

IF NOT EXISTS (SELECT * FROM [__EFMigrationsHistory] WHERE [MigrationId] = N'20261211182625_InvoiceFromSettlement')
BEGIN
    ALTER TABLE [Invoices] ADD [ExpensePeriodId] uniqueidentifier NULL;
END;
GO

IF NOT EXISTS (SELECT * FROM [__EFMigrationsHistory] WHERE [MigrationId] = N'20261211182625_InvoiceFromSettlement')
BEGIN
    ALTER TABLE [Invoices] ADD [Kind] nvarchar(20) NOT NULL DEFAULT N'Period';
END;
GO

IF NOT EXISTS (SELECT * FROM [__EFMigrationsHistory] WHERE [MigrationId] = N'20261211182625_InvoiceFromSettlement')
BEGIN
    UPDATE i SET i.ExpensePeriodId = p.ExpensePeriodId
    FROM Invoices i INNER JOIN Payments p ON p.Id = i.PaymentId
    WHERE i.ExpensePeriodId IS NULL;
END;
GO

IF NOT EXISTS (SELECT * FROM [__EFMigrationsHistory] WHERE [MigrationId] = N'20261211182625_InvoiceFromSettlement')
BEGIN
    CREATE TABLE [InvoiceCharges] (
        [Id] uniqueidentifier NOT NULL,
        [InvoiceId] uniqueidentifier NOT NULL,
        [ExpenseChargeId] uniqueidentifier NOT NULL,
        [Amount] decimal(18,2) NOT NULL,
        [CreatedAtUtc] datetime2 NOT NULL,
        [UpdatedAtUtc] datetime2 NOT NULL,
        [IsDeleted] bit NOT NULL,
        [CompanyId] uniqueidentifier NOT NULL,
        CONSTRAINT [PK_InvoiceCharges] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_InvoiceCharges_ExpenseCharges_ExpenseChargeId] FOREIGN KEY ([ExpenseChargeId]) REFERENCES [ExpenseCharges] ([Id]) ON DELETE NO ACTION,
        CONSTRAINT [FK_InvoiceCharges_Invoices_InvoiceId] FOREIGN KEY ([InvoiceId]) REFERENCES [Invoices] ([Id]) ON DELETE NO ACTION
    );
END;
GO

IF NOT EXISTS (SELECT * FROM [__EFMigrationsHistory] WHERE [MigrationId] = N'20261211182625_InvoiceFromSettlement')
BEGIN
    CREATE INDEX [IX_Invoices_ExpensePeriodId] ON [Invoices] ([ExpensePeriodId]);
    EXEC(N'CREATE UNIQUE INDEX [IX_Invoices_UnitId_ExpensePeriodId] ON [Invoices] ([UnitId], [ExpensePeriodId]) WHERE [IsDeleted] = 0 AND [PaymentId] IS NULL AND [Kind] = ''Period'' AND [Status] <> ''Voided''');
    CREATE INDEX [IX_InvoiceCharges_ExpenseChargeId] ON [InvoiceCharges] ([ExpenseChargeId]);
    CREATE INDEX [IX_InvoiceCharges_InvoiceId] ON [InvoiceCharges] ([InvoiceId]);
END;
GO

IF NOT EXISTS (SELECT * FROM [__EFMigrationsHistory] WHERE [MigrationId] = N'20261211182625_InvoiceFromSettlement')
BEGIN
    ALTER TABLE [Invoices] ADD CONSTRAINT [FK_Invoices_ExpensePeriods_ExpensePeriodId] FOREIGN KEY ([ExpensePeriodId]) REFERENCES [ExpensePeriods] ([Id]) ON DELETE NO ACTION;
END;
GO

IF NOT EXISTS (SELECT * FROM [__EFMigrationsHistory] WHERE [MigrationId] = N'20261211182625_InvoiceFromSettlement')
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261211182625_InvoiceFromSettlement', N'8.0.8');
END;
GO

IF OBJECT_ID(N'InvoiceCharges', N'U') IS NULL
   OR COL_LENGTH(N'Invoices', N'ExpensePeriodId') IS NULL
   OR COL_LENGTH(N'Invoices', N'Kind') IS NULL
   OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE [name] = N'IX_Invoices_UnitId_ExpensePeriodId' AND [object_id] = OBJECT_ID(N'Invoices') AND is_unique = 1)
   OR EXISTS (SELECT 1 FROM Invoices i INNER JOIN Payments p ON p.Id = i.PaymentId WHERE i.ExpensePeriodId IS NULL)
   OR NOT EXISTS (SELECT 1 FROM [__EFMigrationsHistory] WHERE [MigrationId] = N'20261211182625_InvoiceFromSettlement')
    RAISERROR(N'InvoiceFromSettlement: verificacion fallida, la migracion no quedo completa. Se revierte.', 16, 1);
GO

COMMIT;
GO

SELECT N'InvoiceFromSettlement OK' AS Resultado, (SELECT COUNT(*) FROM [Invoices] WHERE [ExpensePeriodId] IS NOT NULL) AS FacturasConPeriodo;
GO
