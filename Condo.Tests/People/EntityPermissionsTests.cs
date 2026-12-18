using Condo.Api.Controllers;
using Condo.Api.Services;
using Condo.Application.Models;
using Condo.Tests.Finance;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Condo.Tests.People;

// Edificios, condominios y unidades solo los crea, modifica y elimina el equipo de Expenses (SuperAdmin):
// ni el administrador de la empresa puede.
public class EntityPermissionsTests
{
    public static TheoryData<string> CompanyRoles => new() { "CompanyAdmin", "CompanyOperator", "BuildingManager" };

    private static BuildingsController Buildings(FinanceEnv env) =>
        new(env.T.Db, env.Access, env.Tenant,
            new PushDispatcher(env.T.Db, new Support.NoopPushSender(), Microsoft.Extensions.Logging.Abstractions.NullLogger<PushDispatcher>.Instance),
            new Support.StubWebHostEnvironment(Path.GetTempPath()));

    [Theory]
    [MemberData(nameof(CompanyRoles))]
    public async Task NingunRolDeLaEmpresaEscribeEdificiosCondominiosNiUnidades(string role)
    {
        using var env = new FinanceEnv();
        var unit = env.T.AddUnit(env.Building, "A-1");
        // Aun con el edificio asignado: el permiso no depende del alcance sino del rol.
        env.Access.Buildings.Add(env.Building.Id);
        env.LoginAs(role);

        var buildings = Buildings(env);
        Assert.IsType<ForbidResult>((await buildings.Create(new BuildingUpsertRequest(), default)).Result);
        Assert.IsType<ForbidResult>((await buildings.Update(env.Building.Id, new BuildingUpsertRequest(), default)).Result);
        Assert.IsType<ForbidResult>(await buildings.Delete(env.Building.Id, default));

        var condominiums = new CondominiumsController(env.T.Db, env.Access);
        Assert.IsType<ForbidResult>((await condominiums.Create(new CondominiumUpsertRequest(), default)).Result);

        var units = new UnitsController(env.T.Db, env.Access);
        Assert.IsType<ForbidResult>((await units.Create(new UnitUpsertRequest(), default)).Result);
        Assert.IsType<ForbidResult>((await units.Update(unit.Id, new UnitUpsertRequest(), default)).Result);
        Assert.IsType<ForbidResult>(await units.Delete(unit.Id, default));
    }

    [Fact]
    public async Task ElSuperAdminSiPuedeModificarUnaUnidad()
    {
        using var env = new FinanceEnv();
        var unit = env.T.AddUnit(env.Building, "A-1");

        var result = await new UnitsController(env.T.Db, env.Access).Update(unit.Id,
            new UnitUpsertRequest { BuildingId = env.Building.Id, Code = "A-2", Floor = "1", Coefficient = 1m, IsActive = true }, default);

        Assert.IsType<OkObjectResult>(result.Result);
    }
}
