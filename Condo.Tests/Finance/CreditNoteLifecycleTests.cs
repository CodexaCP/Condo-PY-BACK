using Condo.Api.Controllers;
using Condo.Api.Services;
using Condo.Application.Models;
using Condo.Domain.Entities;
using Condo.Domain.Enums;
using Condo.Tests.Support;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Condo.Tests.Finance;

// Notas de credito: no se eliminan, siguen su ciclo, bloquean anular la factura mientras estan aprobadas y avisan a toda la unidad.
public class CreditNoteLifecycleTests
{
    private sealed class FakeEnv : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = "test";
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string WebRootPath { get; set; } = Path.GetTempPath();
        public string EnvironmentName { get; set; } = "Test";
        public string ContentRootPath { get; set; } = Path.GetTempPath();
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class Scenario : IDisposable
    {
        public TestDb T { get; } = new();
        public InvoicesController Invoices { get; }
        public CreditNotesController Notes { get; }
        public Invoice Invoice { get; }
        public Unit Unit { get; }
        public Company Company { get; }
        public ExpenseCharge Charge { get; }
        public ApplicationUser Staff { get; }

        public Scenario(InvoiceStatus status = InvoiceStatus.Issued)
        {
            Company = T.AddCompany();
            Staff = T.AddUser(Company, UserRole.CompanyAdmin);
            var building = T.AddBuilding(Company);
            Unit = T.AddUnit(building);

            var period = new ExpensePeriod
            {
                CompanyId = Company.Id, BuildingId = building.Id, Year = 2026, Month = 11, Name = "Noviembre 2026",
                StartDate = new DateOnly(2026, 11, 1), EndDate = new DateOnly(2026, 11, 30), DueDate = new DateOnly(2026, 12, 10),
                Status = ExpensePeriodStatus.Published
            };
            T.Db.ExpensePeriods.Add(period);
            Charge = new ExpenseCharge
            {
                CompanyId = Company.Id, ExpensePeriodId = period.Id, UnitId = Unit.Id, ChargeType = ExpenseChargeType.Ordinary,
                Concept = "Expensas", Amount = 100m
            };
            T.Db.ExpenseCharges.Add(Charge);
            T.Db.SaveChanges();

            Invoice = new Invoice
            {
                CompanyId = Company.Id, BuildingId = building.Id, UnitId = Unit.Id, ExpensePeriodId = period.Id,
                Status = status, Numero = 7, NumeroFormateado = "001-001-0000007", MontoTotal = 100m,
                FechaEmisionUtc = DateTime.UtcNow, DetalleSnapshotJson = "[]"
            };
            Invoice.Charges.Add(new InvoiceCharge { CompanyId = Company.Id, ExpenseChargeId = Charge.Id, Amount = 100m });
            T.Db.Invoices.Add(Invoice);
            T.Db.SaveChanges();

            var tenant = new FakeTenantContext { CompanyId = Company.Id, Role = "CompanyAdmin", UserId = Staff.Id };
            var scope = new FakeAccessScope(tenant);
            scope.Buildings.Add(building.Id);
            var push = new PushDispatcher(T.Db, new NoopPushSender(), NullLogger<PushDispatcher>.Instance);
            Invoices = new InvoicesController(T.Db, scope, tenant, new FakeEnv(), InvoicingKit.Issuance(T.Db), push);
            Notes = new CreditNotesController(T.Db, scope, tenant, new OwnerCreditService(T.Db), push);
        }

        public CreditNote AddNote(CreditNoteStatus status, string? fiscalNumero = null)
        {
            var note = new CreditNote
            {
                CompanyId = Company.Id, BuildingId = Invoice.BuildingId, UnitId = Unit.Id, InvoiceId = Invoice.Id,
                Motivo = "Ajuste de prueba", Amount = 40m, Status = status, CreatedByUserId = Staff.Id,
                FiscalNumero = fiscalNumero
            };
            note.Lines.Add(new CreditNoteLine { CompanyId = Company.Id, ExpenseChargeId = Charge.Id, Amount = 40m });
            T.Db.CreditNotes.Add(note);
            T.Db.SaveChanges();
            return note;
        }

        public void Dispose() => T.Dispose();
    }

    // ── Anular la factura con notas de credito ───────────────────────────────────

    [Fact]
    public async Task No_se_anula_una_factura_con_una_nota_de_credito_aprobada()
    {
        using var s = new Scenario();
        s.T.AddOwner(s.Unit, s.T.AddUser(s.Company, UserRole.Owner));
        s.AddNote(CreditNoteStatus.Approved, "002-001-0000003");

        var result = await s.Invoices.Void(s.Invoice.Id, new VoidInvoiceRequest { Motivo = "Error" }, CancellationToken.None);

        var conflict = Assert.IsType<ConflictObjectResult>(result.Result);
        Assert.Contains("002-001-0000003", conflict.Value!.ToString());
        using var check = s.T.NewContext();
        Assert.Equal(InvoiceStatus.Issued, (await check.Invoices.AsNoTracking().FirstAsync(x => x.Id == s.Invoice.Id)).Status);
        Assert.Equal(1, await check.Invoices.CountAsync());   // sin sucesora
        Assert.False(await check.Notifications.AnyAsync(x => x.Type == NotificationType.InvoiceVoided));
    }

    [Fact]
    public async Task Las_notas_de_credito_en_borrador_pasan_a_rechazadas_al_anular_la_factura()
    {
        using var s = new Scenario();
        var draft = s.AddNote(CreditNoteStatus.Draft);

        var result = await s.Invoices.Void(s.Invoice.Id, new VoidInvoiceRequest { Motivo = "Error de datos" }, CancellationToken.None);

        Assert.IsType<OkObjectResult>(result.Result);
        using var check = s.T.NewContext();
        var note = await check.CreditNotes.AsNoTracking().FirstAsync(x => x.Id == draft.Id);
        Assert.Equal(CreditNoteStatus.Rejected, note.Status);
        Assert.Contains("Error de datos", note.RejectionReason);
        Assert.True(await check.CreditNoteAuditLogs.AnyAsync(x => x.CreditNoteId == draft.Id && x.Action == CreditNoteAuditAction.Rejected));
        Assert.False(note.IsDeleted);
    }

    [Fact]
    public async Task No_se_aprueba_una_nota_de_una_factura_que_ya_no_esta_emitida()
    {
        using var s = new Scenario(InvoiceStatus.Voided);
        var draft = s.AddNote(CreditNoteStatus.Draft);

        var result = await s.Notes.Approve(draft.Id, new ApproveCreditNoteRequest { InvoiceSeriesId = Guid.NewGuid() }, CancellationToken.None);

        Assert.IsType<ConflictObjectResult>(result.Result);
        using var check = s.T.NewContext();
        Assert.Equal(CreditNoteStatus.Draft, (await check.CreditNotes.AsNoTracking().FirstAsync(x => x.Id == draft.Id)).Status);
    }

    // ── Anular la nota de credito: contra-reverso y aviso a la unidad ────────────

    [Fact]
    public async Task Anular_una_nota_de_credito_avisa_a_propietarios_y_residentes_vigentes_sin_repetir()
    {
        using var s = new Scenario();
        var owner = s.T.AddUser(s.Company, UserRole.Owner);
        var ownerAlsoResident = s.T.AddUser(s.Company, UserRole.Owner);
        var tenantUser = s.T.AddUser(s.Company, UserRole.Resident);
        var formerResident = s.T.AddUser(s.Company, UserRole.Resident);
        s.T.AddOwner(s.Unit, owner);
        s.T.AddOwner(s.Unit, ownerAlsoResident, primary: false);
        s.T.AddResident(s.Unit, ownerAlsoResident);
        s.T.AddResident(s.Unit, tenantUser);
        s.T.AddResident(s.Unit, formerResident, endDate: new DateOnly(2026, 1, 1));
        var note = s.AddNote(CreditNoteStatus.Approved, "002-001-0000003");

        var result = await s.Notes.Void(note.Id, new VoidCreditNoteRequest { Motivo = "Se emitió por error" }, CancellationToken.None);

        Assert.IsType<OkObjectResult>(result.Result);
        using var check = s.T.NewContext();
        Assert.Equal(CreditNoteStatus.Voided, (await check.CreditNotes.AsNoTracking().FirstAsync(x => x.Id == note.Id)).Status);
        var notices = await check.Notifications.AsNoTracking().Where(x => x.Type == NotificationType.CreditNoteVoided).ToListAsync();
        Assert.Equal(3, notices.Count);
        Assert.Equivalent(new[] { owner.Id, ownerAlsoResident.Id, tenantUser.Id }, notices.Select(x => x.RecipientId));
        Assert.All(notices, n =>
        {
            Assert.Equal("Invoice", n.EntityType);
            Assert.Equal(s.Invoice.Id, n.EntityId);
            Assert.Contains("002-001-0000003", n.Body);
            Assert.Contains("Se emitió por error", n.Body);
        });
    }

    [Fact]
    public async Task Solo_se_anula_una_nota_aprobada()
    {
        using var s = new Scenario();
        var draft = s.AddNote(CreditNoteStatus.Draft);

        var result = await s.Notes.Void(draft.Id, new VoidCreditNoteRequest { Motivo = "Error" }, CancellationToken.None);

        Assert.IsType<ConflictObjectResult>(result.Result);
    }

    // ── Adjuntos ─────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(CreditNoteStatus.Draft, true)]
    [InlineData(CreditNoteStatus.Approved, false)]
    [InlineData(CreditNoteStatus.Rejected, false)]
    [InlineData(CreditNoteStatus.Voided, false)]
    public async Task Los_adjuntos_solo_se_quitan_con_la_nota_en_borrador(CreditNoteStatus status, bool allowed)
    {
        using var s = new Scenario();
        var note = s.AddNote(status);
        var attachment = new CreditNoteAttachment
        {
            CompanyId = s.Company.Id, CreditNoteId = note.Id, Url = "/uploads/x.pdf", FileName = "x.pdf", UploadedByUserId = s.Staff.Id
        };
        s.T.Db.CreditNoteAttachments.Add(attachment);
        s.T.Db.SaveChanges();

        var result = await s.Notes.DeleteAttachment(note.Id, attachment.Id, CancellationToken.None);

        if (allowed) Assert.IsType<NoContentResult>(result);
        else Assert.IsType<ConflictObjectResult>(result);
    }

    // ── La nota nunca se elimina y sigue su ciclo ────────────────────────────────

    [Fact]
    public void Una_nota_de_credito_sus_lineas_y_su_bitacora_no_se_borran()
    {
        using var s = new Scenario();
        var note = s.AddNote(CreditNoteStatus.Approved, "002-001-0000003");
        var audit = new CreditNoteAuditLog { CompanyId = s.Company.Id, CreditNoteId = note.Id, Action = CreditNoteAuditAction.Approved, UserId = s.Staff.Id };
        s.T.Db.CreditNoteAuditLogs.Add(audit);
        s.T.Db.SaveChanges();

        using (var db = s.T.NewContext())
        {
            db.CreditNotes.Remove(db.CreditNotes.Single(x => x.Id == note.Id));
            Assert.Throws<InvalidOperationException>(() => db.SaveChanges());
        }
        using (var db = s.T.NewContext())
        {
            db.CreditNotes.Single(x => x.Id == note.Id).IsDeleted = true;
            Assert.Throws<InvalidOperationException>(() => db.SaveChanges());
        }
        using (var db = s.T.NewContext())
        {
            db.CreditNoteLines.Remove(db.CreditNoteLines.First(x => x.CreditNoteId == note.Id));
            Assert.Throws<InvalidOperationException>(() => db.SaveChanges());
        }
        using (var db = s.T.NewContext())
        {
            db.CreditNoteAuditLogs.Remove(db.CreditNoteAuditLogs.First(x => x.Id == audit.Id));
            Assert.Throws<InvalidOperationException>(() => db.SaveChanges());
        }
    }

    [Theory]
    [InlineData(CreditNoteStatus.Draft, CreditNoteStatus.Approved, true)]
    [InlineData(CreditNoteStatus.Draft, CreditNoteStatus.Rejected, true)]
    [InlineData(CreditNoteStatus.Approved, CreditNoteStatus.Voided, true)]
    [InlineData(CreditNoteStatus.Draft, CreditNoteStatus.Voided, false)]
    [InlineData(CreditNoteStatus.Approved, CreditNoteStatus.Draft, false)]
    [InlineData(CreditNoteStatus.Approved, CreditNoteStatus.Rejected, false)]
    [InlineData(CreditNoteStatus.Rejected, CreditNoteStatus.Approved, false)]
    [InlineData(CreditNoteStatus.Rejected, CreditNoteStatus.Draft, false)]
    [InlineData(CreditNoteStatus.Voided, CreditNoteStatus.Approved, false)]
    [InlineData(CreditNoteStatus.Voided, CreditNoteStatus.Draft, false)]
    public void El_estado_de_la_nota_solo_cambia_por_el_ciclo_permitido(CreditNoteStatus from, CreditNoteStatus to, bool allowed)
    {
        using var s = new Scenario();
        var note = s.AddNote(from);
        using var db = s.T.NewContext();
        db.CreditNotes.Single(x => x.Id == note.Id).Status = to;

        if (allowed) db.SaveChanges();
        else Assert.Throws<InvalidOperationException>(() => db.SaveChanges());
    }
}
