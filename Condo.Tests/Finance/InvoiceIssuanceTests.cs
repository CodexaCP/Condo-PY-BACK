using System.Diagnostics;
using Condo.Api.Controllers;
using Condo.Api.Services;
using Condo.Application.Models;
using Condo.Domain.Entities;
using Condo.Domain.Enums;
using Condo.Tests.Support;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit.Abstractions;

namespace Condo.Tests.Finance;

/// <summary>
/// Publicar la liquidacion emite la factura valida de cada unidad. Cada prueba fija una meta de cierre del plan: lotes escalonados,
/// reanudacion, doble emision, numeracion sin huecos, timbrado agotado, visibilidad del periodo, mora manual y despublicar.
/// </summary>
public class InvoiceIssuanceTests(ITestOutputHelper output) : IDisposable
{
    private readonly FinanceEnv _env = new();

    public void Dispose() => _env.Dispose();

    private InvoiceIssuanceService Issuance(Condo.Infrastructure.Persistence.CondoDbContext? db = null) => InvoicingKit.Issuance(db ?? _env.T.Db);
    private PeriodPublicationService Publication(Condo.Infrastructure.Persistence.CondoDbContext? db = null) => InvoicingKit.Publication(db ?? _env.T.Db);

    private InvoiceSeries AddSeries(long from = 1, long to = 1000, long current = 0, bool active = true, string timbrado = "12345678")
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var series = new InvoiceSeries
        {
            CompanyId = _env.Company.Id, BuildingId = _env.Building.Id, DocumentType = InvoiceSeriesDocumentType.Invoice,
            Ruc = "80000000-1", RazonSocial = "Administradora de prueba", Establecimiento = "001", PuntoExpedicion = "001",
            NumeroTimbrado = timbrado, RangoDesde = from, RangoHasta = to, CorrelativoActual = current,
            VigenciaDesde = today.AddDays(-30), VigenciaHasta = today.AddDays(300), Activo = active,
            DireccionEstablecimiento = "Calle 1", ActividadEconomica = "Administracion"
        };
        _env.T.Db.InvoiceSeries.Add(series);
        _env.T.Db.SaveChanges();
        return series;
    }

    // Un periodo en emision (recien publicado) con N unidades, cada una con su propietario y un cargo ordinario.
    private (ExpensePeriod Period, List<Unit> Units, List<ApplicationUser> Owners) ArrangeIssuing(int units, decimal amount = 100_000m)
    {
        var period = new ExpensePeriod
        {
            CompanyId = _env.Company.Id, BuildingId = _env.Building.Id, Year = 2026, Month = 11, Name = "Noviembre 2026",
            StartDate = new DateOnly(2026, 11, 1), EndDate = new DateOnly(2026, 11, 30), DueDate = new DateOnly(2026, 12, 10),
            Status = ExpensePeriodStatus.Issuing
        };
        _env.T.Db.ExpensePeriods.Add(period);
        _env.T.Db.ExpenseSettlements.Add(new ExpenseSettlement
        {
            CompanyId = _env.Company.Id, BuildingId = _env.Building.Id, ExpensePeriodId = period.Id,
            GeneratedByUserId = _env.Admin.Id, GeneratedAtUtc = DateTime.UtcNow,
            Status = ExpenseSettlementStatus.Approved, PublishedByUserId = _env.Admin.Id
        });

        var list = new List<Unit>();
        var owners = new List<ApplicationUser>();
        for (var i = 0; i < units; i++)
        {
            var unit = _env.T.AddUnit(_env.Building, $"U{i:D4}");
            var owner = _env.T.AddUser(_env.Company, UserRole.Owner);
            _env.T.AddOwner(unit, owner);
            _env.T.Db.ExpenseCharges.Add(new ExpenseCharge
            {
                CompanyId = _env.Company.Id, ExpensePeriodId = period.Id, UnitId = unit.Id, ChargeType = ExpenseChargeType.Ordinary,
                Concept = "Expensas", Amount = amount
            });
            list.Add(unit);
            owners.Add(owner);
        }

        _env.T.Db.SaveChanges();
        return (period, list, owners);
    }

    private List<Invoice> PeriodInvoices(Guid periodId, InvoiceKind kind = InvoiceKind.Period) =>
        _env.T.NewContext().Invoices.Where(x => x.ExpensePeriodId == periodId && x.Kind == kind).OrderBy(x => x.Numero).ToList();

    private ExpensePeriod Reload(Guid periodId) => _env.T.NewContext().ExpensePeriods.Single(x => x.Id == periodId);

    // ── Meta 1: edificio grande, lotes escalonados, progreso hasta N de N ────────

    [Fact]
    public async Task UnEdificioDeQuinientasVeintiUnidadesSeEmiteEnLotesYLlegaANdeN()
    {
        AddSeries(to: 5_000);
        var (period, _, _) = ArrangeIssuing(520);

        var progress = await Issuance().GetProgressAsync(period.Id, default);
        Assert.Equal(520, progress.Total);
        Assert.Equal(0, progress.Issued);

        var emitidas = new List<int>();
        var lastIssued = 0;
        var slowest = TimeSpan.Zero;
        var sw = Stopwatch.StartNew();
        for (var pass = 0; pass < 100 && Reload(period.Id).Status == ExpensePeriodStatus.Issuing; pass++)
        {
            var batchStart = sw.Elapsed;
            var n = await Publication().ProcessPeriodAsync(period.Id, PeriodPublicationService.DefaultBatchSize, default);
            slowest = TimeSpan.FromTicks(Math.Max(slowest.Ticks, (sw.Elapsed - batchStart).Ticks));
            emitidas.Add(n);

            var now = (await Issuance().GetProgressAsync(period.Id, default));
            Assert.True(now.Issued >= lastIssued, "El avance nunca retrocede.");   // el progreso avanza
            Assert.Equal(520, now.Total);                                           // y el total no cambia mientras se emite
            lastIssued = now.Issued;
        }

        output.WriteLine($"520 unidades en {emitidas.Count} lotes, {sw.Elapsed.TotalSeconds:F1} s en total, lote mas lento {slowest.TotalMilliseconds:F0} ms.");

        Assert.All(emitidas, n => Assert.True(n <= PeriodPublicationService.DefaultBatchSize));   // ningun lote junta todas las unidades
        Assert.Equal(520, emitidas.Sum());
        Assert.Equal(ExpensePeriodStatus.Published, Reload(period.Id).Status);

        var facturas = PeriodInvoices(period.Id);
        Assert.Equal(520, facturas.Count);
        Assert.All(facturas, f => Assert.Equal(InvoiceStatus.Issued, f.Status));
        Assert.Equal(Enumerable.Range(1, 520).Select(x => (long)x), facturas.Select(f => f.Numero!.Value));   // correlativas, sin huecos
        Assert.Equal(520, facturas.Select(f => f.UnitId).Distinct().Count());                                   // una por unidad
        Assert.Equal(520, _env.T.NewContext().InvoiceCharges.Count());
        Assert.NotNull(_env.T.NewContext().ExpenseSettlements.Single(x => x.ExpensePeriodId == period.Id).PublishedAtUtc);
    }

    // ── Meta 2: corte a mitad y reanudacion ──────────────────────────────────────

    [Fact]
    public async Task SiElProcesoSeCortaEnElLoteTresSeReanudaSinDuplicadosNiHuecos()
    {
        AddSeries();
        var (period, _, _) = ArrangeIssuing(90);

        for (var i = 0; i < 3; i++) await Publication().ProcessPeriodAsync(period.Id, 20, default);
        Assert.Equal(60, PeriodInvoices(period.Id).Count);
        Assert.Equal(ExpensePeriodStatus.Issuing, Reload(period.Id).Status);

        // "Reinicio": servicios nuevos sobre un contexto nuevo, como al arrancar el proceso otra vez.
        using var fresh = _env.T.NewContext();
        while (Reload(period.Id).Status == ExpensePeriodStatus.Issuing)
            await Publication(fresh).ProcessPeriodAsync(period.Id, 20, default);

        var facturas = PeriodInvoices(period.Id);
        Assert.Equal(90, facturas.Count);
        Assert.Equal(Enumerable.Range(1, 90).Select(x => (long)x), facturas.Select(f => f.Numero!.Value));
        Assert.Equal(90, facturas.Select(f => f.UnitId).Distinct().Count());
        Assert.Equal(ExpensePeriodStatus.Published, Reload(period.Id).Status);
    }

    // ── Meta 3: doble emision ────────────────────────────────────────────────────

    [Fact]
    public async Task EmitirDosVecesElMismoPeriodoDejaExactamenteUnaFacturaPorUnidad()
    {
        AddSeries();
        var (period, units, _) = ArrangeIssuing(10);

        await Publication().ProcessPeriodAsync(period.Id, 50, default);
        // Un segundo intento sobre el mismo periodo (doble clic, reintento) no encuentra nada que emitir.
        var again = await Issuance().IssueBatchAsync(Reload(period.Id), 50, _env.Admin.Id, default);

        Assert.Equal(0, again);
        Assert.Equal(10, PeriodInvoices(period.Id).Count);
        Assert.Equal(units.Count, PeriodInvoices(period.Id).Select(f => f.UnitId).Distinct().Count());
    }

    [Fact]
    public async Task ElIndiceUnicoCortaUnaDobleEmisionSimultaneaAunSiLaComprobacionPrevia()
    {
        AddSeries();
        var (period, units, _) = ArrangeIssuing(1);

        // Otro proceso ya inserto la factura de esta unidad y periodo, pero todavia sin ligar sus cargos (la ventana de la carrera).
        _env.T.Db.Invoices.Add(new Invoice
        {
            CompanyId = _env.Company.Id, BuildingId = _env.Building.Id, UnitId = units[0].Id, ExpensePeriodId = period.Id,
            Kind = InvoiceKind.Period, Status = InvoiceStatus.Issued, Numero = 999, NumeroFormateado = "001-001-0000999",
            MontoTotal = 100_000m, CreatedByUserId = _env.Admin.Id
        });
        _env.T.Db.SaveChanges();

        var emitted = await Issuance().IssueBatchAsync(period, 10, _env.Admin.Id, default);

        Assert.Equal(0, emitted);
        Assert.Single(PeriodInvoices(period.Id));
        // La transaccion hizo rollback: el numero no se consumio.
        Assert.Equal(0, _env.T.NewContext().InvoiceSeries.Single().CorrelativoActual);
    }

    // ── Meta 4: numeracion fiscal sin huecos ante un fallo ───────────────────────

    [Fact]
    public async Task UnFalloAlGuardarDevuelveElNumeroYLaSiguienteUnidadNoDejaHueco()
    {
        var series = AddSeries();
        var (period, units, _) = ArrangeIssuing(3);

        // La primera unidad choca contra el indice unico: falla despues de haber tomado un numero.
        _env.T.Db.Invoices.Add(new Invoice
        {
            CompanyId = _env.Company.Id, BuildingId = _env.Building.Id, UnitId = units.OrderBy(u => u.Id).First().Id, ExpensePeriodId = period.Id,
            Kind = InvoiceKind.Period, Status = InvoiceStatus.Draft, MontoTotal = 1m, CreatedByUserId = _env.Admin.Id
        });
        _env.T.Db.SaveChanges();

        var emitted = await Issuance().IssueBatchAsync(period, 10, _env.Admin.Id, default);

        Assert.Equal(2, emitted);
        var numeros = PeriodInvoices(period.Id).Where(f => f.Status == InvoiceStatus.Issued).Select(f => f.Numero!.Value).OrderBy(x => x).ToList();
        Assert.Equal(new long[] { 1, 2 }, numeros);   // sin saltos: el numero de la factura fallida volvio atras
        Assert.Equal(2, _env.T.NewContext().InvoiceSeries.Single(x => x.Id == series.Id).CorrelativoActual);
    }

    // ── Meta 5: timbrado agotado ─────────────────────────────────────────────────

    [Fact]
    public async Task SinTimbradoOConCupoInsuficienteNoSePublicaNiSeCambiaNada()
    {
        var (period, _, _) = ArrangeIssuing(10);

        var sinTimbrado = await Issuance().CheckAsync(period, default);
        Assert.False(sinTimbrado.CanIssue);
        Assert.Contains("timbrado", sinTimbrado.Error);

        AddSeries(to: 6);   // cupo para 6 y hacen falta 10
        var corto = await Issuance().CheckAsync(period, default);
        Assert.False(corto.CanIssue);
        Assert.Contains("6 números disponibles y hacen falta 10", corto.Error);
        Assert.Empty(PeriodInvoices(period.Id));
    }

    [Fact]
    public async Task SiElTimbradoSeAgotaAMitadSePausaAvisaYSeReanudaAlCargarOtro()
    {
        var series = AddSeries(to: 1_000);
        var (period, _, _) = ArrangeIssuing(30);

        await Publication().ProcessPeriodAsync(period.Id, 10, default);   // 10 emitidas
        // El timbrado se agota (otro uso del mismo timbrado consumio el resto del cupo).
        var tracked = _env.T.Db.InvoiceSeries.Single(x => x.Id == series.Id);
        tracked.RangoHasta = tracked.CorrelativoActual;
        _env.T.Db.SaveChanges();

        var paused = await Publication().ProcessPeriodAsync(period.Id, 10, default);

        Assert.Equal(0, paused);
        Assert.Equal(ExpensePeriodStatus.Issuing, Reload(period.Id).Status);   // pausada, no publicada
        Assert.Equal(10, PeriodInvoices(period.Id).Count);
        var aviso = Assert.Single(_env.T.NewContext().Notifications.Where(n => n.Type == NotificationType.InvoiceIssuanceStalled).ToList());
        Assert.Equal(_env.Admin.Id, aviso.RecipientId);

        // Sigue pausada y no repite el aviso en cada pasada.
        await Publication().ProcessPeriodAsync(period.Id, 10, default);
        Assert.Single(_env.T.NewContext().Notifications.Where(n => n.Type == NotificationType.InvoiceIssuanceStalled).ToList());

        // La administracion carga un timbrado nuevo: sigue donde quedo, sin perder ni repetir.
        AddSeries(from: 1, to: 1_000, timbrado: "87654321");
        while (Reload(period.Id).Status == ExpensePeriodStatus.Issuing)
            await Publication().ProcessPeriodAsync(period.Id, 10, default);

        var facturas = PeriodInvoices(period.Id);
        Assert.Equal(30, facturas.Count);
        Assert.Equal(30, facturas.Select(f => f.UnitId).Distinct().Count());
        Assert.Equal(ExpensePeriodStatus.Published, Reload(period.Id).Status);
    }

    // ── Meta 6: el propietario no ve un periodo a medias ─────────────────────────

    [Fact]
    public async Task DuranteLaEmisionNiSeVeNiSeAvisaYAlTerminarCadaPropietarioRecibeSuFactura()
    {
        AddSeries();
        var (period, units, owners) = ArrangeIssuing(25);

        await Publication().ProcessPeriodAsync(period.Id, 20, default);   // quedan 5 sin factura

        Assert.Equal(ExpensePeriodStatus.Issuing, Reload(period.Id).Status);
        Assert.Empty(_env.T.NewContext().Notifications.Where(n => n.Type == NotificationType.InvoiceIssued).ToList());
        // Lo que el propietario puede pagar solo existe en periodos publicados: en emision no hay nada pagable.
        var credits = new OwnerCreditService(_env.T.NewContext());
        var pendientes = await new ComprobanteService(_env.T.NewContext(), credits)
            .LoadAsync(units.Select(u => u.Id).ToList(), _env.Company.Id, false, default);
        Assert.Empty(pendientes);

        await Publication().ProcessPeriodAsync(period.Id, 20, default);

        Assert.Equal(ExpensePeriodStatus.Published, Reload(period.Id).Status);
        var avisos = _env.T.NewContext().Notifications.Where(n => n.Type == NotificationType.InvoiceIssued).ToList();
        Assert.Equal(25, avisos.Count);
        Assert.Equal(owners.Select(o => o.Id).OrderBy(x => x), avisos.Select(a => a.RecipientId).OrderBy(x => x));
        Assert.All(avisos, a => Assert.Equal("Invoice", a.EntityType));
        // Ya publicado, el propietario si tiene su deuda pagable.
        var pagables = await new ComprobanteService(_env.T.NewContext(), credits)
            .LoadAsync(units.Select(u => u.Id).ToList(), _env.Company.Id, false, default);
        Assert.Equal(25, pagables.Count);
    }

    // ── Meta 8: la mora se factura aparte y a mano; mientras tanto se puede pagar ─

    [Fact]
    public async Task LaMoraSeFacturaAparteYAManoYSeguiaSiendoPagableSinFactura()
    {
        AddSeries();
        var (period, units, _) = ArrangeIssuing(1);
        await Publication().ProcessPeriodAsync(period.Id, 10, default);   // factura del periodo y publicado

        _env.T.Db.ExpenseCharges.Add(new ExpenseCharge
        {
            CompanyId = _env.Company.Id, ExpensePeriodId = period.Id, UnitId = units[0].Id, ChargeType = ExpenseChargeType.Ordinary,
            Concept = "Mora", Amount = 5_000m, IsLateFee = true
        });
        _env.T.Db.SaveChanges();

        // La mora no se emitio sola: el periodo tiene una sola factura y la mora figura como deuda pagable del comprobante.
        Assert.Single(PeriodInvoices(period.Id));
        var credits = new OwnerCreditService(_env.T.NewContext());
        var pendiente = Assert.Single(await new ComprobanteService(_env.T.NewContext(), credits)
            .LoadAsync([units[0].Id], _env.Company.Id, false, default));
        Assert.Equal(105_000m, pendiente.Total);   // expensa + mora, del mas antiguo al mas nuevo

        var (result, invoiceId) = await Issuance().IssueLateFeeAsync(Reload(period.Id), units[0].Id, _env.Admin.Id, default);

        Assert.Equal(InvoiceIssuanceService.IssueResult.Issued, result);
        var mora = Assert.Single(PeriodInvoices(period.Id, InvoiceKind.LateFee));
        Assert.Equal(invoiceId, mora.Id);
        Assert.Equal(5_000m, mora.MontoTotal);
        Assert.Equal(100_000m, Assert.Single(PeriodInvoices(period.Id)).MontoTotal);   // la del periodo no cambia

        var (otra, _) = await Issuance().IssueLateFeeAsync(Reload(period.Id), units[0].Id, _env.Admin.Id, default);
        Assert.Equal(InvoiceIssuanceService.IssueResult.NothingToInvoice, otra);
    }

    // ── Meta 7/9/10: publicar (controlador), despublicar y paises sin facturas ────

    private ExpensePeriodsController Periods() => new(
        _env.T.Db, _env.Access, _env.Tenant, new Condo.Infrastructure.Services.ExpenseSettlementDistributionService(_env.T.Db),
        new StubWebHostEnvironment(Path.GetTempPath()), new DocumentVerificationService(_env.T.Db, new ConfigurationBuilder().Build()),
        new OwnerCreditService(_env.T.Db), new PushDispatcher(_env.T.Db, new NoopPushSender(), NullLogger<PushDispatcher>.Instance),
        InvoicingKit.Locales(_env.T.Db), InvoicingKit.Issuance(_env.T.Db), InvoicingKit.Publication(_env.T.Db),
        NullLogger<ExpensePeriodsController>.Instance);

    // El resumen de la respuesta suma decimales y SQLite no lo soporta: eso falla DESPUES de publicar, que es lo que se prueba aca.
    // Devuelve el resultado, o null si el resumen no se pudo armar con SQLite.
    private async Task<IActionResult?> PublishAsync(Guid id)
    {
        try { return (await Periods().Publish(id, default)).Result; }
        catch (NotSupportedException) { return null; }
    }

    private async Task<IActionResult?> UnpublishAsync(Guid id, string reason)
    {
        try { return (await Periods().UnpublishSettlement(id, new RejectSettlementRequest { RejectionReason = reason }, default)).Result; }
        catch (NotSupportedException) { return null; }
    }

    // Una liquidacion aprobada lista para publicar, en estado Cerrado.
    private (ExpensePeriod Period, List<Unit> Units) ArrangeApproved(int units)
    {
        var manager = _env.T.AddUser(_env.Company, UserRole.BuildingManager);
        var (period, list, _) = ArrangeIssuing(units);
        period.Status = ExpensePeriodStatus.Closed;
        _env.Building.SettlementApprovalMode = SettlementApprovalMode.ManagerAdmin;
        var settlement = _env.T.Db.ExpenseSettlements.Single(x => x.ExpensePeriodId == period.Id);
        settlement.ApprovedByUserId = manager.Id;
        settlement.PublishedByUserId = null;
        _env.T.Db.SaveChanges();
        _env.Tenant.Role = "CompanyAdmin";
        _env.Tenant.UserId = _env.Admin.Id;
        _env.Tenant.CompanyId = _env.Company.Id;
        _env.Access.Buildings.Add(_env.Building.Id);
        return (period, list);
    }

    [Fact]
    public async Task PublicarSinTimbradoRespondeConflictoYNoCambiaElPeriodo()
    {
        var (period, _) = ArrangeApproved(5);

        var result = await PublishAsync(period.Id);

        var conflict = Assert.IsType<ConflictObjectResult>(result);
        Assert.Contains("timbrado", conflict.Value!.ToString());
        Assert.Equal(ExpensePeriodStatus.Closed, Reload(period.Id).Status);
        Assert.Empty(PeriodInvoices(period.Id));
    }

    [Fact]
    public async Task PublicarEmiteElPrimerLoteYUnEdificioChicoTerminaPublicado()
    {
        AddSeries();
        var (period, _) = ArrangeApproved(5);

        var result = await PublishAsync(period.Id);

        Assert.True(result is null or OkObjectResult);
        Assert.Equal(ExpensePeriodStatus.Published, Reload(period.Id).Status);
        Assert.Equal(5, PeriodInvoices(period.Id).Count);
    }

    [Fact]
    public async Task PublicarUnEdificioGrandeQuedaEmitiendoConProgresoYLoTerminaElProcesoDeFondo()
    {
        AddSeries(to: 5_000);
        var (period, _) = ArrangeApproved(45);

        var result = await PublishAsync(period.Id);
        Assert.True(result is null or OkObjectResult);
        Assert.Equal(ExpensePeriodStatus.Issuing, Reload(period.Id).Status);

        var progress = FinanceEnv.Ok(await Periods().GetIssuanceProgress(period.Id, default));
        Assert.Equal(45, progress.Total);
        Assert.Equal(PeriodPublicationService.DefaultBatchSize, progress.Issued);
        Assert.False(progress.Completed);

        // El proceso de fondo (el mismo servicio) termina el resto en lotes.
        var worked = await Publication().ProcessAllAsync(PeriodPublicationService.DefaultBatchSize, default);
        worked += await Publication().ProcessAllAsync(PeriodPublicationService.DefaultBatchSize, default);

        Assert.Equal(25, worked);
        Assert.Equal(ExpensePeriodStatus.Published, Reload(period.Id).Status);
        Assert.True(FinanceEnv.Ok(await Periods().GetIssuanceProgress(period.Id, default)).Completed);
    }

    [Fact]
    public async Task DespublicarPasaLasFacturasAAnuladasPorReversionYLiberaSusNumeros()
    {
        var series = AddSeries();
        var (period, _) = ArrangeApproved(6);
        await PublishAsync(period.Id);
        Assert.Equal(6, PeriodInvoices(period.Id).Count(f => f.Status == InvoiceStatus.Issued));
        Assert.Equal(6, _env.T.NewContext().InvoiceSeries.Single(x => x.Id == series.Id).CorrelativoActual);

        _env.Tenant.Role = "SuperAdmin";
        var result = await UnpublishAsync(period.Id, "Error de carga");

        Assert.True(result is null or OkObjectResult);
        var facturas = PeriodInvoices(period.Id);
        Assert.Equal(6, facturas.Count);   // la fila se conserva: una factura nunca se borra
        Assert.All(facturas, f =>
        {
            Assert.Equal(InvoiceStatus.Reverted, f.Status);   // no es una anulacion contable
            Assert.Contains("Error de carga", f.MotivoAnulacion);
            Assert.False(f.IsDeleted);
        });
        Assert.Equal(6, _env.T.NewContext().InvoiceAuditLogs.Count(x => x.Action == InvoiceAuditAction.Reverted));
        Assert.Equal(0, _env.T.NewContext().InvoiceAuditLogs.Count(x => x.Action == InvoiceAuditAction.Voided));
        Assert.Equal(ExpensePeriodStatus.Draft, Reload(period.Id).Status);

        // Los numeros se devolvieron al timbrado: el correlativo vuelve a 0 y el numero 1 se puede emitir de nuevo.
        using var db = _env.T.NewContext();
        Assert.Equal(0, db.InvoiceSeries.Single(x => x.Id == series.Id).CorrelativoActual);
        var otra = new Invoice
        {
            CompanyId = _env.Company.Id, BuildingId = _env.Building.Id, UnitId = facturas[0].UnitId, ExpensePeriodId = period.Id,
            InvoiceSeriesId = series.Id, Status = InvoiceStatus.Issued, Numero = 1, NumeroFormateado = "001-001-0000001",
            MontoTotal = 10m, FechaEmisionUtc = DateTime.UtcNow
        };
        db.Invoices.Add(otra);
        db.SaveChanges();   // no choca con la revertida que tenia el numero 1
    }

    [Fact]
    public async Task DespublicarNoRetrocedeElCorrelativoSiOtraFacturaSeEmitioDespues()
    {
        var series = AddSeries();
        var (period, _) = ArrangeApproved(3);
        await PublishAsync(period.Id);
        _env.T.Db.InvoiceSeries.Where(x => x.Id == series.Id).ExecuteUpdate(s => s.SetProperty(x => x.CorrelativoActual, 4L));

        _env.Tenant.Role = "SuperAdmin";
        await UnpublishAsync(period.Id, "Error de carga");

        Assert.All(PeriodInvoices(period.Id), f => Assert.Equal(InvoiceStatus.Reverted, f.Status));
        Assert.Equal(4, _env.T.NewContext().InvoiceSeries.Single(x => x.Id == series.Id).CorrelativoActual);
    }

    private CreditNote AddNoteOnPeriodInvoice(Guid periodId, CreditNoteStatus status, string? fiscalNumero = null)
    {
        var invoice = PeriodInvoices(periodId).First();
        var note = new CreditNote
        {
            CompanyId = _env.Company.Id, BuildingId = invoice.BuildingId, UnitId = invoice.UnitId, InvoiceId = invoice.Id,
            Motivo = "Ajuste", Amount = 10m, Status = status, CreatedByUserId = _env.Admin.Id, FiscalNumero = fiscalNumero
        };
        _env.T.Db.CreditNotes.Add(note);
        _env.T.Db.SaveChanges();
        return note;
    }

    [Fact]
    public async Task DespublicarConUnaNotaDeCreditoAprobadaSeBloqueaYNoCambiaNada()
    {
        AddSeries();
        var (period, _) = ArrangeApproved(3);
        await PublishAsync(period.Id);
        AddNoteOnPeriodInvoice(period.Id, CreditNoteStatus.Approved, "002-001-0000009");

        _env.Tenant.Role = "SuperAdmin";
        var result = await UnpublishAsync(period.Id, "Error de carga");

        var bad = Assert.IsType<BadRequestObjectResult>(result);
        Assert.Contains("002-001-0000009", bad.Value!.ToString());
        Assert.All(PeriodInvoices(period.Id), f => Assert.Equal(InvoiceStatus.Issued, f.Status));
        Assert.Equal(ExpensePeriodStatus.Published, Reload(period.Id).Status);
    }

    [Fact]
    public async Task DespublicarRechazaLasNotasDeCreditoEnBorrador()
    {
        AddSeries();
        var (period, _) = ArrangeApproved(3);
        await PublishAsync(period.Id);
        var draft = AddNoteOnPeriodInvoice(period.Id, CreditNoteStatus.Draft);

        _env.Tenant.Role = "SuperAdmin";
        var result = await UnpublishAsync(period.Id, "Error de carga");

        Assert.True(result is null or OkObjectResult);
        using var db = _env.T.NewContext();
        var note = db.CreditNotes.Single(x => x.Id == draft.Id);
        Assert.Equal(CreditNoteStatus.Rejected, note.Status);
        Assert.Contains("despublicado", note.RejectionReason);
        Assert.True(db.CreditNoteAuditLogs.Any(x => x.CreditNoteId == draft.Id && x.Action == CreditNoteAuditAction.Rejected));
    }

    // ── Una factura nunca se elimina y solo cambia de estado por el ciclo permitido ──

    private Invoice SavedInvoice(InvoiceStatus status)
    {
        var unit = _env.T.AddUnit(_env.Building, $"X{Guid.NewGuid().ToString()[..4]}");
        var invoice = new Invoice
        {
            CompanyId = _env.Company.Id, BuildingId = _env.Building.Id, UnitId = unit.Id, Status = status,
            Numero = status == InvoiceStatus.Draft ? null : 1, MontoTotal = 10m
        };
        _env.T.Db.Invoices.Add(invoice);
        _env.T.Db.SaveChanges();
        return invoice;
    }

    [Fact]
    public void UnaFacturaNoSePuedeEliminarNiMarcarComoBorrada()
    {
        var invoice = SavedInvoice(InvoiceStatus.Issued);

        _env.T.Db.Invoices.Remove(invoice);
        Assert.Throws<InvalidOperationException>(() => _env.T.Db.SaveChanges());

        using var db = _env.T.NewContext();
        var tracked = db.Invoices.Single(x => x.Id == invoice.Id);
        tracked.IsDeleted = true;
        Assert.Throws<InvalidOperationException>(() => db.SaveChanges());
    }

    [Fact]
    public void LosCargosYLaBitacoraDeUnaFacturaNoSeBorran()
    {
        var invoice = SavedInvoice(InvoiceStatus.Issued);
        var audit = new InvoiceAuditLog { CompanyId = _env.Company.Id, InvoiceId = invoice.Id, Action = InvoiceAuditAction.Issued, TimestampUtc = DateTime.UtcNow };
        _env.T.Db.InvoiceAuditLogs.Add(audit);
        _env.T.Db.SaveChanges();

        _env.T.Db.InvoiceAuditLogs.Remove(audit);
        Assert.Throws<InvalidOperationException>(() => _env.T.Db.SaveChanges());
    }

    [Theory]
    [InlineData(InvoiceStatus.Draft, InvoiceStatus.Issued, true)]
    [InlineData(InvoiceStatus.Draft, InvoiceStatus.Reverted, true)]
    [InlineData(InvoiceStatus.Issued, InvoiceStatus.Voided, true)]
    [InlineData(InvoiceStatus.Issued, InvoiceStatus.Reverted, true)]
    [InlineData(InvoiceStatus.Draft, InvoiceStatus.Voided, false)]
    [InlineData(InvoiceStatus.Issued, InvoiceStatus.Draft, false)]
    [InlineData(InvoiceStatus.Voided, InvoiceStatus.Issued, false)]
    [InlineData(InvoiceStatus.Voided, InvoiceStatus.Reverted, false)]
    [InlineData(InvoiceStatus.Reverted, InvoiceStatus.Issued, false)]
    [InlineData(InvoiceStatus.Reverted, InvoiceStatus.Voided, false)]
    public void ElEstadoDeLaFacturaSoloCambiaPorElCicloPermitido(InvoiceStatus from, InvoiceStatus to, bool allowed)
    {
        var invoice = SavedInvoice(from);
        using var db = _env.T.NewContext();
        db.Invoices.Single(x => x.Id == invoice.Id).Status = to;

        if (allowed) db.SaveChanges();
        else Assert.Throws<InvalidOperationException>(() => db.SaveChanges());
    }

    [Fact]
    public async Task EnUnPaisSinFacturasSePublicaComoSiempreSinEmitirNada()
    {
        _env.Company.CountryCode = "AR";
        _env.T.Db.SaveChanges();
        var (period, _) = ArrangeApproved(4);

        var result = await PublishAsync(period.Id);

        Assert.True(result is null or OkObjectResult);
        Assert.Equal(ExpensePeriodStatus.Published, Reload(period.Id).Status);
        Assert.Empty(PeriodInvoices(period.Id));
    }

    // ── Meta 11: el contrato anterior sigue deserializando ───────────────────────

    [Fact]
    public void LaFacturaSinPagoSerializaConLosMismosCamposQueLosClientesYaLeen()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(
            new InvoiceDto { Id = Guid.NewGuid(), PaymentId = null, Numero = 1, NumeroFormateado = "001-001-0000001" },
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));

        // Un cliente anterior lee estos campos: siguen con el mismo nombre; paymentId viaja como null en las facturas nuevas.
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        foreach (var field in new[] { "id", "paymentId", "numero", "numeroFormateado", "status", "montoTotal", "detalle", "unitCode", "buildingName" })
            Assert.True(doc.RootElement.TryGetProperty(field, out _), $"Falta el campo {field}.");
        Assert.Equal(System.Text.Json.JsonValueKind.Null, doc.RootElement.GetProperty("paymentId").ValueKind);
        Assert.Equal("Issuing", System.Text.Json.JsonSerializer.Serialize(ExpensePeriodStatus.Issuing,
            new System.Text.Json.JsonSerializerOptions { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } }).Trim('"'));
    }
}
