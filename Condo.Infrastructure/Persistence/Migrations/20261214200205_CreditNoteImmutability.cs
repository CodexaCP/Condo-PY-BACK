using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Condo.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CreditNoteImmutability : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Una nota de credito nunca se elimina ni vuelve atras de estado: triggers de proteccion (ver CreditNoteProtection).
            migrationBuilder.Sql(CreditNoteProtection.CreateNoteDeleteSql());
            migrationBuilder.Sql(CreditNoteProtection.CreateNoteUpdateSql());
            migrationBuilder.Sql(CreditNoteProtection.CreateLineDeleteSql());
            migrationBuilder.Sql(CreditNoteProtection.CreateAttachmentDeleteSql());
            migrationBuilder.Sql(CreditNoteProtection.CreateAuditDeleteSql());
            migrationBuilder.Sql(CreditNoteProtection.CreateAuditUpdateSql());
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(CreditNoteProtection.DropSql(CreditNoteProtection.AuditUpdateTrigger));
            migrationBuilder.Sql(CreditNoteProtection.DropSql(CreditNoteProtection.AuditDeleteTrigger));
            migrationBuilder.Sql(CreditNoteProtection.DropSql(CreditNoteProtection.AttachmentDeleteTrigger));
            migrationBuilder.Sql(CreditNoteProtection.DropSql(CreditNoteProtection.LineDeleteTrigger));
            migrationBuilder.Sql(CreditNoteProtection.DropSql(CreditNoteProtection.NoteUpdateTrigger));
            migrationBuilder.Sql(CreditNoteProtection.DropSql(CreditNoteProtection.NoteDeleteTrigger));
        }
    }
}
