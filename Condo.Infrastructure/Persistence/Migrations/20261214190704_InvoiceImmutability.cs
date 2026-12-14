using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Condo.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InvoiceImmutability : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Invoices_InvoiceSeriesId_Numero",
                table: "Invoices");

            migrationBuilder.DropIndex(
                name: "IX_Invoices_UnitId_ExpensePeriodId",
                table: "Invoices");

            migrationBuilder.CreateIndex(
                name: "IX_Invoices_InvoiceSeriesId_Numero",
                table: "Invoices",
                columns: new[] { "InvoiceSeriesId", "Numero" },
                unique: true,
                filter: "[Numero] IS NOT NULL AND [Status] <> 'Reverted'");

            migrationBuilder.CreateIndex(
                name: "IX_Invoices_UnitId_ExpensePeriodId",
                table: "Invoices",
                columns: new[] { "UnitId", "ExpensePeriodId" },
                unique: true,
                filter: "[IsDeleted] = 0 AND [PaymentId] IS NULL AND [Kind] = 'Period' AND [Status] NOT IN ('Voided', 'Reverted')");

            // Una factura nunca se elimina ni vuelve atras de estado: triggers de proteccion (ver InvoiceProtection).
            migrationBuilder.Sql(InvoiceProtection.CreateInvoiceDeleteSql());
            migrationBuilder.Sql(InvoiceProtection.CreateInvoiceUpdateSql());
            migrationBuilder.Sql(InvoiceProtection.CreateChargeDeleteSql());
            migrationBuilder.Sql(InvoiceProtection.CreateAuditDeleteSql());
            migrationBuilder.Sql(InvoiceProtection.CreateAuditUpdateSql());
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(InvoiceProtection.DropSql(InvoiceProtection.AuditUpdateTrigger));
            migrationBuilder.Sql(InvoiceProtection.DropSql(InvoiceProtection.AuditDeleteTrigger));
            migrationBuilder.Sql(InvoiceProtection.DropSql(InvoiceProtection.ChargeDeleteTrigger));
            migrationBuilder.Sql(InvoiceProtection.DropSql(InvoiceProtection.InvoiceUpdateTrigger));
            migrationBuilder.Sql(InvoiceProtection.DropSql(InvoiceProtection.InvoiceDeleteTrigger));

            migrationBuilder.DropIndex(
                name: "IX_Invoices_InvoiceSeriesId_Numero",
                table: "Invoices");

            migrationBuilder.DropIndex(
                name: "IX_Invoices_UnitId_ExpensePeriodId",
                table: "Invoices");

            migrationBuilder.CreateIndex(
                name: "IX_Invoices_InvoiceSeriesId_Numero",
                table: "Invoices",
                columns: new[] { "InvoiceSeriesId", "Numero" },
                unique: true,
                filter: "[Numero] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Invoices_UnitId_ExpensePeriodId",
                table: "Invoices",
                columns: new[] { "UnitId", "ExpensePeriodId" },
                unique: true,
                filter: "[IsDeleted] = 0 AND [PaymentId] IS NULL AND [Kind] = 'Period' AND [Status] <> 'Voided'");
        }
    }
}
