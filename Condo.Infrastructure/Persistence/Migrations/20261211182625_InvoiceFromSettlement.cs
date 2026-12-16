using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Condo.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InvoiceFromSettlement : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Invoices_UnitId",
                table: "Invoices");

            migrationBuilder.AlterColumn<Guid>(
                name: "PaymentId",
                table: "Invoices",
                type: "uniqueidentifier",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uniqueidentifier");

            migrationBuilder.AddColumn<Guid>(
                name: "ExpensePeriodId",
                table: "Invoices",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Kind",
                table: "Invoices",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Period");

            // Las facturas anteriores nacen de un pago: su periodo es el del pago. Solo completa la columna nueva; no cambia nada mas.
            migrationBuilder.Sql(@"
                UPDATE i SET i.ExpensePeriodId = p.ExpensePeriodId
                FROM Invoices i INNER JOIN Payments p ON p.Id = i.PaymentId
                WHERE i.ExpensePeriodId IS NULL;");

            migrationBuilder.CreateTable(
                name: "InvoiceCharges",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    InvoiceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ExpenseChargeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    IsDeleted = table.Column<bool>(type: "bit", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InvoiceCharges", x => x.Id);
                    table.ForeignKey(
                        name: "FK_InvoiceCharges_ExpenseCharges_ExpenseChargeId",
                        column: x => x.ExpenseChargeId,
                        principalTable: "ExpenseCharges",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InvoiceCharges_Invoices_InvoiceId",
                        column: x => x.InvoiceId,
                        principalTable: "Invoices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Invoices_ExpensePeriodId",
                table: "Invoices",
                column: "ExpensePeriodId");

            migrationBuilder.CreateIndex(
                name: "IX_Invoices_UnitId_ExpensePeriodId",
                table: "Invoices",
                columns: new[] { "UnitId", "ExpensePeriodId" },
                unique: true,
                filter: "[IsDeleted] = 0 AND [PaymentId] IS NULL AND [Kind] = 'Period' AND [Status] <> 'Voided'");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceCharges_ExpenseChargeId",
                table: "InvoiceCharges",
                column: "ExpenseChargeId");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceCharges_InvoiceId",
                table: "InvoiceCharges",
                column: "InvoiceId");

            migrationBuilder.AddForeignKey(
                name: "FK_Invoices_ExpensePeriods_ExpensePeriodId",
                table: "Invoices",
                column: "ExpensePeriodId",
                principalTable: "ExpensePeriods",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Invoices_ExpensePeriods_ExpensePeriodId",
                table: "Invoices");

            migrationBuilder.DropTable(
                name: "InvoiceCharges");

            migrationBuilder.DropIndex(
                name: "IX_Invoices_ExpensePeriodId",
                table: "Invoices");

            migrationBuilder.DropIndex(
                name: "IX_Invoices_UnitId_ExpensePeriodId",
                table: "Invoices");

            migrationBuilder.DropColumn(
                name: "ExpensePeriodId",
                table: "Invoices");

            migrationBuilder.DropColumn(
                name: "Kind",
                table: "Invoices");

            migrationBuilder.AlterColumn<Guid>(
                name: "PaymentId",
                table: "Invoices",
                type: "uniqueidentifier",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uniqueidentifier",
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Invoices_UnitId",
                table: "Invoices",
                column: "UnitId");
        }
    }
}
