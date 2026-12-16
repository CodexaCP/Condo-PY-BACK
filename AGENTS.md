# Condo-PY-BACK (Expenses)

API REST en .NET 8 para administrar edificios y condominios: expensas, pagos, facturas, finanzas y contabilidad, marketplace de espacios, pagos online y publicidad. Marca visible: **Expenses** (`expenses.com.py`). Es el backend de dos clientes que viven en repos hermanos: `../Condo-PY-WEB` (Angular) y `../CondoPY-APP` (Ionic/Capacitor, Android). Un cambio de contrato (DTO, ruta, enums serializados como texto) puede romper esos clientes.

## Memoria del proyecto
@PROJECT_MEMORY.md

## Stack verificado
- C# / .NET 8 (`net8.0`, Nullable e ImplicitUsings activos), ASP.NET Core con controladores, EF Core 8 sobre **SQL Server**, JWT Bearer, BCrypt.
- Librerías activas: QuestPDF (PDF), ClosedXML (Excel), QRCoder (QR), FirebaseAdmin (push), Resend (correo, vía `IEmailSender`), Swashbuckle (Swagger solo en Development).
- Pruebas: xUnit sobre SQLite en memoria (más SQL Server real opcional).
- No hay archivo `.sln` ni CI en el repo: se trabaja por proyecto (`.csproj`).

## Arquitectura
Cuatro proyectos en capas; las dependencias van hacia adentro:
- `Condo.Domain`: entidades (`Entities/`), enums (`Enums/`), bases `BaseEntity` (Id, fechas UTC, `IsDeleted` = borrado lógico) y `CompanyScopedEntity` (`CompanyId`).
- `Condo.Application`: DTOs (`Models/`), abstracciones (`Abstractions/`: `ICondoDbContext`, `ITenantContext`, `IAccessScopeService`, `IEmailSender`, `IPushNotificationSender`), perfiles de país y moneda (`Localization/`), servicios puros (`Services/`).
- `Condo.Infrastructure`: `CondoDbContext`, migraciones EF (`Persistence/Migrations/`), `AccessScopeService`, `JwtTenantContext`, emisores de correo y push. Se registra con `AddCondoInfrastructure`.
- `Condo.Api`: controladores (`Controllers/`), lógica de negocio y procesos en segundo plano (`Services/`), documentos PDF/Excel (`Documents/`), `Program.cs` (registro de servicios a mano, sin escaneo automático). `wwwroot/` contiene el build del web y `uploads/` archivos subidos.
- Patrón dominante: controlador delgado con `ICondoDbContext` + `IAccessScopeService` + `ITenantContext` inyectados; la lógica compleja va en un servicio de `Condo.Api/Services` (p. ej. `OwnerPaymentSettlementService`, `JournalPostingService`, `FinanceLedgerService`). Antes de crear un servicio nuevo, buscar el existente del mismo dominio.
- Procesos en segundo plano (`AddHostedService` en `Program.cs`): recargos por mora, recordatorios de pago, vencimiento de planes, reservas vencidas, mantenimiento de marketplace y de cobros online, campañas de publicidad, aviso de APK nuevo.
- Pipeline: CORS → `GlobalExceptionMiddleware` (500 en JSON con código de referencia) → autenticación → rate limiter → autorización → `CompanyLocaleMiddleware` → `PlanRestrictionMiddleware` (plan vencido: solo lectura o bloqueo) → controladores.

## Multiempresa y permisos (zona sensible)
- Roles (`UserRole`): SuperAdmin, CompanyAdmin, CompanyOperator, BuildingManager, Resident, Porter, Owner.
- **No hay filtro global de EF por empresa ni por `IsDeleted`**: cada consulta debe filtrar a mano por `CompanyId`/edificio accesible (`IAccessScopeService.GetAccessibleBuildingIdsAsync`, `CanAccessBuildingAsync`, `CanManageCompanyAsync`) y por `!IsDeleted`. Olvidarlo filtra datos entre empresas o edificios.
- Sesión: `SessionRevalidation` revalida contra la base (caché de 1 min) que la cuenta siga activa y con los mismos permisos del token.
- Capacidades por país: `[RequiresCapability("EmitsInvoices" | "OnlinePayments" | "PurchaseTaxBook")]`. Módulos por edificio/plan: `FinanceModuleGate`, `MarketplaceModuleGate`.
- Las claves de comercios de pago se cifran con `ISecretProtector` (AES-GCM); la clave maestra viene de configuración fuera del repo (`Payments:MasterKey`). Nunca guardar ni loguear secretos en claro.

## Reglas de negocio que no se deben revertir
(Fuente: decisiones de Tony registradas en sus notas de proyecto y en `docs/`.)
- Pagos: el cliente elige solo unidades; el pago se aplica siempre del cargo/comprobante más antiguo al más nuevo. Un comprobante (todo lo pendiente de una unidad en un periodo, con mora) se paga completo: sin pagos parciales ni saldo a favor (`OwnerCreditFeature.Enabled = false` en `ComprobanteService.cs`). Lógica compartida en `OwnerCreditService` y `OwnerPaymentSettlementService`.
- Propietarios e inquilinos solo ven periodos publicados. Liquidación: el Operador carga y calcula; solo BuildingManager (o SuperAdmin) aprueba; CompanyAdmin publica, y solo si aprobó un BuildingManager.
- Los cargos nacen de la liquidación (periodo de gastos), no se crean sueltos.
- El Libro Diario es inmutable: triggers de base de datos (`JournalImmutability`) impiden UPDATE/DELETE; los errores se corrigen con contraasiento. No escribir código que modifique asientos.
- Cierre de periodo/ejercicio: gastos e ingresos fechados en un mes cerrado no se agregan, modifican ni eliminan (`FinancePeriodGuard`, `FiscalYearClosingService`).
- Comportamiento por país (PY/AR/VE) se define en `Condo.Application/Localization/CountryProfiles.cs`; no hardcodear moneda, IVA ni textos fiscales de Paraguay en lógica común.

## Comandos (desde la raíz del repo; verificados salvo indicación)
- Compilar: `dotnet build Condo.Api/Condo.Api.csproj` (compilar las pruebas, `dotnet build Condo.Tests/Condo.Tests.csproj`, compila los 4 proyectos y tarda ~1,5 min).
- Ejecutar API local: `dotnet run --project Condo.Api --launch-profile http` (http://localhost:5071; Development habilita Swagger). Requiere SQL Server (`ConnectionStrings:CondoDb`, por defecto `.\SQLEXPRESS`) y `Jwt:Key`; al arrancar aplica migraciones pendientes (`MigrateAsync`). *No ejecutado en esta tarea.*
- Todas las pruebas: `dotnet test Condo.Tests/Condo.Tests.csproj`.
- Una clase o prueba: `dotnet test Condo.Tests/Condo.Tests.csproj --filter "FullyQualifiedName~MarketplacePricingTests"` (verificado: 18 pasan).
- Pruebas con SQL Server real (opcionales; se omiten solas sin la variable): definir `CONDO_TEST_SQLSERVER` con un servidor, p. ej. `Server=(localdb)\MSSQLLocalDB;Trusted_Connection=True;TrustServerCertificate=True` (ver `docs/DESPLIEGUE_MARKETPLACE.md`). Lo que suma decimales en SQL necesita este modo; SQLite no lo reproduce.
- Migración EF nueva: `dotnet ef migrations add <Nombre> --project Condo.Infrastructure --startup-project Condo.Api`. *No verificado en esta tarea: hay que tener la herramienta `dotnet-ef` instalada.*
- No hay linter, formateador ni verificador de tipos configurados aparte del compilador.

## Convenciones
- Idioma del código de negocio, comentarios XML, mensajes al usuario y commits: **español** (los mensajes de error visibles al usuario usan voseo rioplatense: «avisá», «revisá»). Identificadores en inglés.
- Errores: validar en el controlador/servicio y responder con códigos HTTP y mensaje claro; no tragar excepciones. El error inesperado lo cubre `GlobalExceptionMiddleware`.
- Fechas en UTC; el JSON las serializa con `UtcDateTimeConverter` y los enums como texto (`JsonStringEnumConverter`). Cambiar un nombre de enum rompe a los clientes y los datos guardados como texto.
- DTOs en `Condo.Application/Models/` (archivo por dominio, p. ej. `BuildingExpenseDtos.cs`). Borrado lógico con `IsDeleted`; índices únicos con filtro `[IsDeleted] = 0`.
- Pruebas por dominio en `Condo.Tests/<Dominio>/`, usando `TestDb`, `FakeTenantContext` y `FakeAccessScope` de `Condo.Tests/Support/` (ver `Finance/FinanceEnv.cs` como ejemplo). Todo cambio de reglas de negocio lleva su prueba.

## Migraciones de base de datos
- Cada migración EF son dos archivos (`.cs`, `.Designer.cs`); las de octubre 2026 en adelante (desde `20261001163613_FinanceModuleBase`) llevan además un **`.sql` hermano** en `Condo.Infrastructure/Persistence/Migrations/`, y las nuevas deben llevarlo (ver `20261109141541_DocumentVerification.sql` como modelo: idempotente, transaccional, revisa `__EFMigrationsHistory`, verifica el resultado antes del `COMMIT`).
- En producción (VPS) el esquema se aplica **a mano con `sqlcmd` usando `-I -b`**, antes de desplegar el código; el `MigrationId` del INSERT en `__EFMigrationsHistory` debe coincidir exacto con el nombre de la migración. Sin `-I`, los índices filtrados fallan y el historial queda registrado sin que el cambio se aplique.
- No editar migraciones ya aplicadas ni `CondoDbContextModelSnapshot.cs` a mano; no modificar los `.sql` de migraciones existentes. Para cambios nuevos: migración nueva + su `.sql`.
- `Development:ResetDatabaseOnStartup` borra la base al arrancar en Development: no activarlo contra una base con datos que importen.

## Archivos que no se tocan o no se versionan
- `publish/`, `bin/`, `obj/` y `appsettings.Development.json`/`appsettings.Local.json` están en `.gitignore`.
- `Condo.Api/wwwroot/` (build compilado del web, versionado) y `Condo.Api/uploads/` (archivos de usuarios) no son código fuente: no editar a mano.
- `Condo.Api/appsettings.json` trae valores de configuración del repo; en el VPS se usa un `appsettings.json` propio que el despliegue no sobrescribe. No copiar sus secretos a documentos, logs ni respuestas; no añadir secretos nuevos al repo (usar variables de entorno, p. ej. `Payments__MasterKey`).
- `README.md` está vacío; la documentación funcional vive en `docs/` (especificaciones `ESPECIFICACION_*`, planes `PLAN_*`, guías de prueba `GUIA_PRUEBAS_*`). Leer la especificación del módulo antes de cambiarlo.

## Flujo de trabajo del agente
- Inspeccionar la implementación existente del dominio y seguir sus patrones antes de crear algo nuevo; evitar abstracciones innecesarias y cambios ajenos a la tarea.
- Revisar quién usa una entidad, DTO o ruta antes de cambiarla, incluidos los repos `../Condo-PY-WEB` y `../CondoPY-APP`.
- Verificar con `dotnet build` y las pruebas del área tocada antes de dar algo por terminado; informar las pruebas que no se pudieron correr (p. ej. las de SQL Server real) y no afirmar éxito sin evidencia.
- Si una decisión de negocio no está en el código ni en `docs/`, preguntar en vez de inventarla.
- Git: commits a nombre del usuario git configurado, **sin `Co-Authored-By`**, y sin `git push` salvo que se pida. Las ramas de trabajo son `feature/*`; `main` es la principal.
- Despliegue al VPS: no ejecutarlo ni asumir sus pasos; si hay migración, el `.sql` se entrega listo para pegar (bloque `cat > /tmp/<Nombre>.sql <<'EOF'` + comando `sqlcmd` sin contraseña real).

## Mantenimiento de `PROJECT_MEMORY.md`
- **Antes de una tarea:** leer la memoria (se importa arriba), comprobar que el pedido no choque con una decisión establecida e inspeccionar el código real: la memoria puede estar desactualizada. Si hay conflicto, avisar y preguntar a Tony; no reescribir decisiones en silencio.
- **Después de una tarea:** actualizar la memoria solo si dejó conocimiento duradero: decisión aprobada, cambio relevante de estado, problema importante resuelto o descubierto, restricción técnica nueva, corrección a lo ya sabido o lección que evita repetir un error. Si no, dejarla igual.
- **Al actualizar:** editar o reemplazar entradas en vez de agregar al final; quitar lo superado; verificar cada dato contra evidencia; no registrar propuestas sin aprobar como decisiones; no copiar secretos; mantener ~50-60 líneas; no convertirla en bitácora.

## Pendiente de confirmar
- No hay CI ni `.sln` en el repo: los comandos de arriba se derivan de los `.csproj`.
- Varios módulos (pagos online con Bancard, publicidad, marketplace) están en ramas de trabajo y su alcance real está en `docs/`, no en este archivo; el proveedor de pagos activo hoy es el simulador (`FakePaymentProvider`).
