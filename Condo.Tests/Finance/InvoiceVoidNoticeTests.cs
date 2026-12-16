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

// Anular una factura emitida: queda la sucesora en borrador y se avisa (con el motivo) a propietarios y residentes vigentes de la unidad.
public class InvoiceVoidNoticeTests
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
        public InvoicesController Controller { get; }
        public Invoice Invoice { get; }
        public Unit Unit { get; }
        public Company Company { get; }
        public ExpenseCharge Charge { get; }

        public Scenario(InvoiceStatus status = InvoiceStatus.Issued)
        {
            Company = T.AddCompany();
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

            var tenant = new FakeTenantContext { CompanyId = Company.Id, Role = "CompanyAdmin" };
            var scope = new FakeAccessScope(tenant);
            scope.Buildings.Add(building.Id);
            Controller = new InvoicesController(
                T.Db, scope, tenant, new FakeEnv(), InvoicingKit.Issuance(T.Db),
                new PushDispatcher(T.Db, new NoopPushSender(), NullLogger<PushDispatcher>.Instance));
        }

        public void Dispose() => T.Dispose();
    }

    [Fact]
    public async Task Anular_deja_la_sucesora_en_borrador_con_los_mismos_cargos()
    {
        using var s = new Scenario();

        var result = await s.Controller.Void(s.Invoice.Id, new VoidInvoiceRequest { Motivo = "Datos del cliente mal cargados" }, CancellationToken.None);

        Assert.IsType<OkObjectResult>(result.Result);
        using var check = s.T.NewContext();
        var voided = await check.Invoices.AsNoTracking().FirstAsync(x => x.Id == s.Invoice.Id);
        Assert.Equal(InvoiceStatus.Voided, voided.Status);
        Assert.NotNull(voided.ReemplazadaPorInvoiceId);

        var successor = await check.Invoices.AsNoTracking().Include(x => x.Charges).FirstAsync(x => x.Id == voided.ReemplazadaPorInvoiceId);
        Assert.Equal(InvoiceStatus.Draft, successor.Status);
        Assert.Equal(s.Charge.Id, Assert.Single(successor.Charges).ExpenseChargeId);
        Assert.True(await check.InvoiceAuditLogs.AnyAsync(x => x.InvoiceId == s.Invoice.Id && x.Action == InvoiceAuditAction.Voided));
    }

    [Fact]
    public async Task Se_avisa_una_vez_a_cada_propietario_y_residente_vigente_con_el_motivo()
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

        await s.Controller.Void(s.Invoice.Id, new VoidInvoiceRequest { Motivo = "Monto incorrecto" }, CancellationToken.None);

        using var check = s.T.NewContext();
        var notices = await check.Notifications.AsNoTracking().Where(x => x.Type == NotificationType.InvoiceVoided).ToListAsync();
        Assert.Equal(3, notices.Count);
        Assert.Equivalent(new[] { owner.Id, ownerAlsoResident.Id, tenantUser.Id }, notices.Select(x => x.RecipientId));
        Assert.All(notices, n =>
        {
            Assert.Equal("Invoice", n.EntityType);
            Assert.Equal(s.Invoice.Id, n.EntityId);
            Assert.Contains("001-001-0000007", n.Body);
            Assert.Contains("Monto incorrecto", n.Body);
        });
    }

    [Fact]
    public async Task Una_unidad_sin_destinatarios_se_anula_igual_sin_avisos()
    {
        using var s = new Scenario();

        var result = await s.Controller.Void(s.Invoice.Id, new VoidInvoiceRequest { Motivo = "Error" }, CancellationToken.None);

        Assert.IsType<OkObjectResult>(result.Result);
        using var check = s.T.NewContext();
        Assert.Equal(InvoiceStatus.Voided, (await check.Invoices.AsNoTracking().FirstAsync(x => x.Id == s.Invoice.Id)).Status);
        Assert.False(await check.Notifications.AnyAsync(x => x.Type == NotificationType.InvoiceVoided));
    }

    [Theory]
    [InlineData(InvoiceStatus.Draft)]
    [InlineData(InvoiceStatus.Voided)]
    public async Task Solo_se_anula_una_factura_emitida_y_no_deja_sucesora_ni_avisos(InvoiceStatus status)
    {
        using var s = new Scenario(status);
        s.T.AddOwner(s.Unit, s.T.AddUser(s.Company, UserRole.Owner));

        var result = await s.Controller.Void(s.Invoice.Id, new VoidInvoiceRequest { Motivo = "Error" }, CancellationToken.None);

        Assert.IsType<ConflictObjectResult>(result.Result);
        using var check = s.T.NewContext();
        Assert.Equal(1, await check.Invoices.CountAsync());
        Assert.False(await check.Notifications.AnyAsync(x => x.Type == NotificationType.InvoiceVoided));
    }

    [Fact]
    public async Task El_motivo_es_obligatorio()
    {
        using var s = new Scenario();

        var result = await s.Controller.Void(s.Invoice.Id, new VoidInvoiceRequest { Motivo = "  " }, CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result.Result);
    }

    [Fact]
    public void El_borrador_ya_no_se_crea_a_mano()
    {
        using var s = new Scenario();

        var result = s.Controller.CreateDraft(new CreateInvoiceDraftRequest { PaymentId = Guid.NewGuid() });

        Assert.IsType<ConflictObjectResult>(result.Result);
    }
}
