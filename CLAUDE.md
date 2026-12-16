# Condo-PY-BACK (API de Expenses)

.NET 8, ASP.NET Core con controladores, EF Core 8 sobre SQL Server, JWT. Pruebas xUnit sobre SQLite en memoria.
No hay `.sln`, CI, linter ni formateador: se trabaja por `.csproj`.

Antes de una tarea leé `PROJECT_MEMORY.md` (decisiones y estado). Detalle ampliado: `AGENTS.md`.

## Comandos (desde este repo)

- Compilar: `dotnet build Condo.Api/Condo.Api.csproj`
- Correr: `dotnet run --project Condo.Api --launch-profile http` (puerto 5071; requiere SQL Server y `Jwt:Key`; **aplica migraciones al arrancar**)
- Probar: `dotnet test Condo.Tests/Condo.Tests.csproj` (una clase: `--filter "FullyQualifiedName~Nombre"`)
- Pruebas con SQL Server real: variable `CONDO_TEST_SQLSERVER`; sin ella se omiten solas.
- Migración: `dotnet ef migrations add <Nombre> --project Condo.Infrastructure --startup-project Condo.Api` (sin verificar)

## Capas

`Condo.Domain` (entidades, enums) ← `Condo.Application` (DTOs, abstracciones, `Localization/`) ← `Condo.Infrastructure` (DbContext, migraciones) ← `Condo.Api`.

- Controlador delgado; la lógica compleja va en `Condo.Api/Services`. Buscá el servicio del dominio antes de crear otro.
- Los servicios se registran a mano en `Condo.Api/Program.cs`.

## Reglas de negocio que no se revierten

- Pagos: de la factura más antigua a la más nueva; se paga completo, sin parciales ni saldo a favor.
- Cargos solo desde la liquidación del periodo.
- Liquidación: Operador carga, BuildingManager (o SuperAdmin) aprueba, CompanyAdmin publica; publicar emite las facturas por unidad en lotes (`InvoiceIssuanceService`, `PeriodPublicationWorker`, estado `Issuing`). Propietarios solo ven lo publicado.
- Libro Diario inmutable (triggers): se corrige con contraasiento.
- Meses cerrados: no se agregan ni modifican gastos o ingresos (`FinancePeriodGuard`).
- Facturas: nunca se eliminan (ni SuperAdmin; guarda en `CondoDbContext` + triggers `InvoiceProtection`). Ciclo en `InvoiceStatusRules`: Borrador → Emitida → Anulada (motivo; número consumido) o Anulada por reversión (`Reverted`: despublicar sin pagos; número reutilizable). Notas de crédito igual (`CreditNoteStatusRules`, `CreditNoteProtection`); con una NC aprobada no se anula la factura ni se despublica.

## Convenciones

- Mensajes de error al usuario en español con voseo.
- Todo cambio de reglas de negocio lleva su prueba en `Condo.Tests/<Dominio>/` (helpers en `Condo.Tests/Support/`).
- No editar a mano `Condo.Api/wwwroot/`, `Condo.Api/uploads/`, `publish/`.
- Ramas `feature/*`; principal `main`.
