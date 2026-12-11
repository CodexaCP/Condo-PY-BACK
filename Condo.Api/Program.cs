using System.Text.Json.Serialization;
using System.Text;
using System.Reflection;
using Condo.Api.Services;
using QuestPDF.Infrastructure;
using Condo.Application.Services;
using Condo.Infrastructure;
using Condo.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

QuestPDF.Settings.License = LicenseType.Community;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers()
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
        options.JsonSerializerOptions.Converters.Add(new Condo.Api.Serialization.UtcDateTimeConverter());
        options.JsonSerializerOptions.Converters.Add(new Condo.Api.Serialization.UtcNullableDateTimeConverter());
    });
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddCondoInfrastructure(builder.Configuration);
builder.Services.AddMemoryCache();
builder.Services.AddScoped<IJwtTokenService, JwtTokenService>();
builder.Services.AddScoped<IUnitOverdueService, UnitOverdueService>();
builder.Services.AddScoped<ILibroMovimientosService, LibroMovimientosService>();
builder.Services.AddScoped<IEstadoResultadosService, EstadoResultadosService>();
builder.Services.AddScoped<IBuildingComparisonService, BuildingComparisonService>();
builder.Services.AddScoped<IOwnerResidencySyncService, OwnerResidencySyncService>();
builder.Services.AddScoped<Condo.Api.Services.OwnerCreditService>();
builder.Services.AddScoped<Condo.Api.Services.DocumentVerificationService>();
builder.Services.AddScoped<Condo.Api.Services.VoteService>();
// Cifrado de las claves de los comercios de pago. La clave maestra va FUERA de la base y del repositorio: variable de entorno del servicio
// (Payments__MasterKey, 32 bytes en base64). Sin ella el modulo de pagos avisa y no guarda ninguna clave privada.
builder.Services.AddSingleton<Condo.Api.Services.ISecretProtector>(_ =>
{
    var previous = builder.Configuration.GetSection("Payments:PreviousKeys").GetChildren()
        .Where(x => !string.IsNullOrWhiteSpace(x.Value))
        .ToDictionary(x => x.Key, x => x.Value!);
    return new Condo.Api.Services.AesGcmSecretProtector(
        builder.Configuration["Payments:MasterKey"], builder.Configuration["Payments:MasterKeyId"], previous);
});
builder.Services.AddScoped<Condo.Api.Services.CompanyLocaleService>();
builder.Services.AddScoped<Condo.Api.Services.ComprobanteService>();
builder.Services.AddScoped<Condo.Api.Services.InvoiceIssuanceService>();
builder.Services.AddScoped<Condo.Api.Services.PeriodPublicationService>();
builder.Services.AddScoped<Condo.Api.Services.OwnerPaymentSettlementService>();
// Pagos online: interruptores del servidor, adaptadores de proveedores (por ahora solo el simulador) y el orquestador de cobros.
builder.Services.AddSingleton<Condo.Api.Services.OnlinePaymentSettings>();
builder.Services.AddSingleton<Condo.Application.Services.IPaymentProvider, Condo.Api.Services.FakePaymentProvider>();
builder.Services.AddSingleton<Condo.Application.Services.PaymentProviderRegistry>();
builder.Services.AddScoped<Condo.Api.Services.OnlinePaymentService>();
builder.Services.AddScoped<Condo.Api.Services.PushDispatcher>();
builder.Services.AddScoped<Condo.Api.Services.FinanceModuleGate>();
builder.Services.AddScoped<Condo.Api.Services.BuildingConfigOverviewService>();
builder.Services.AddScoped<Condo.Api.Services.FinancePayablesService>();
builder.Services.AddScoped<Condo.Api.Services.SupplierAccountsService>();
builder.Services.AddScoped<Condo.Api.Services.FinanceVatService>();
builder.Services.AddScoped<Condo.Api.Services.BankReconciliationService>();
builder.Services.AddScoped<Condo.Api.Services.AccountingEntriesService>();
builder.Services.AddScoped<Condo.Api.Services.AccountingBooksService>();
builder.Services.AddScoped<Condo.Api.Services.JournalPostingService>();
builder.Services.AddScoped<Condo.Api.Services.JournalBooksService>();
builder.Services.AddScoped<Condo.Api.Services.FiscalYearClosingService>();
builder.Services.AddScoped<Condo.Api.Services.FinanceTransferService>();
builder.Services.AddScoped<Condo.Api.Services.AssemblyReportService>();
builder.Services.AddScoped<Condo.Api.Services.MarketplaceModuleGate>();
builder.Services.AddScoped<Condo.Api.Services.MarketplaceScope>();
builder.Services.AddScoped<Condo.Api.Services.MarketplaceAudit>();
builder.Services.AddScoped<Condo.Api.Services.MarketplaceListingService>();
builder.Services.AddScoped<Condo.Api.Services.MarketplaceReservationService>();
builder.Services.AddScoped<Condo.Api.Services.MarketplacePaymentService>();
builder.Services.AddScoped<Condo.Api.Services.MarketplaceCreditService>();
builder.Services.AddScoped<Condo.Api.Services.MarketplaceAccountService>();
builder.Services.AddScoped<Condo.Api.Services.MarketplaceRefundService>();
builder.Services.AddScoped<Condo.Api.Services.MarketplaceCancellationService>();
builder.Services.AddScoped<Condo.Api.Services.MarketplaceClaimService>();
builder.Services.AddScoped<Condo.Api.Services.MarketplaceStartNoticeService>();
builder.Services.AddScoped<Condo.Api.Services.MarketplaceHandoverService>();
builder.Services.AddScoped<Condo.Api.Services.MarketplaceDocumentService>();
builder.Services.Configure<Condo.Api.Services.MarketplaceOptions>(builder.Configuration.GetSection("Marketplace"));
builder.Services.AddScoped<Condo.Api.Services.FinanceLedgerService>();
builder.Services.AddScoped<Condo.Api.Services.FinanceBudgetService>();
builder.Services.AddScoped<Condo.Api.Services.MovementRubroResolver>();
builder.Services.AddScoped<Condo.Api.Services.FinanceReportService>();
builder.Services.AddScoped<Condo.Api.Services.FinancePlanCopier>();
builder.Services.AddScoped<Condo.Api.Services.FinancePlanService>();
builder.Services.AddHostedService<LateFeeAccrualService>();
builder.Services.AddHostedService<PaymentReminderService>();
builder.Services.AddHostedService<PlanExpiryService>();
builder.Services.AddHostedService<OverdueAmenityReservationEnforcementService>();
builder.Services.AddHostedService<MarketplaceMaintenanceService>();
builder.Services.AddHostedService<PaymentIntentMaintenanceService>();
builder.Services.AddHostedService<PeriodPublicationWorker>();
builder.Services.AddHostedService<AdCampaignMaintenanceService>();
// APK nuevo publicado en el sitio: lo detecta y avisa por push a los celulares con la app instalada.
builder.Services.AddSingleton<ApkInfoService>();
builder.Services.AddSingleton<ApkUpdateAnnouncer>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<ApkUpdateAnnouncer>());
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateIssuerSigningKey = true,
            ValidateLifetime = true,
            ValidIssuer = builder.Configuration["Jwt:Issuer"],
            ValidAudience = builder.Configuration["Jwt:Audience"],
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(builder.Configuration["Jwt:Key"]!)),
            ClockSkew = TimeSpan.FromMinutes(1)
        };
        options.Events = new Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerEvents
        {
            // Revalida contra la base (cache 1 min) que la cuenta siga activa y con los mismos permisos del token.
            OnTokenValidated = SessionRevalidation.OnTokenValidatedAsync,
            OnMessageReceived = context =>
            {
                if (context.Request.Query.TryGetValue("access_token", out var token) && !string.IsNullOrEmpty(token))
                {
                    context.Token = token;
                }
                return Task.CompletedTask;
            }
        };
    });
builder.Services.AddAuthorization();
// Limite de tasa de las escrituras del marketplace (por usuario y tipo de accion).
builder.Services.AddRateLimiter(Condo.Api.Services.MarketplaceRateLimiting.Configure);
builder.Services.AddCors(options =>
{
    options.AddPolicy("frontend", policy =>
        policy.AllowAnyHeader().AllowAnyMethod().AllowAnyOrigin().WithExposedHeaders("X-Total-Count"));
});

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseCors("frontend");
// Despues de CORS (para conservar sus cabeceras) y antes de todo lo demas: cualquier error no controlado sale como JSON con un
// codigo de referencia en vez de cortar la conexion.
app.UseMiddleware<GlobalExceptionMiddleware>();
// app.UseHttpsRedirection();
app.UseStaticFiles();
app.UseAuthentication();
// Despues de autenticar: el limite se cuenta por usuario.
app.UseRateLimiter();
app.UseAuthorization();
// Despues de autorizar: la moneda de la empresa del usuario queda fijada para los documentos y avisos de la peticion.
app.UseMiddleware<CompanyLocaleMiddleware>();
app.UseMiddleware<PlanRestrictionMiddleware>();
app.MapControllers();

using (var scope = app.Services.CreateScope())
{
    var dbContext = scope.ServiceProvider.GetRequiredService<CondoDbContext>();
    var resetDatabaseOnStartup = builder.Configuration.GetValue("Development:ResetDatabaseOnStartup", false);

    if (app.Environment.IsDevelopment() && resetDatabaseOnStartup)
    {
        await dbContext.Database.EnsureDeletedAsync();
    }

    await ApplyDatabaseMigrationsAsync(dbContext);
}

app.Run();

async Task ApplyDatabaseMigrationsAsync(CondoDbContext dbContext)
{
    var allMigrations = dbContext.Database.GetMigrations().ToList();
    if (allMigrations.Count == 0)
    {
        return;
    }

    var pendingMigrations = dbContext.Database.GetPendingMigrations().ToList();
    if (pendingMigrations.Count == 0)
    {
        return;
    }

    var hasUserTables = await HasUserTablesAsync(dbContext);
    var hasMigrationHistory = await HasMigrationHistoryAsync(dbContext);

    if (hasUserTables && !hasMigrationHistory)
    {
        await CreateMigrationHistoryBaselineAsync(dbContext, allMigrations);
    }

    await dbContext.Database.MigrateAsync();
}

async Task<bool> HasUserTablesAsync(CondoDbContext dbContext)
{
    var connection = dbContext.Database.GetDbConnection();
    var shouldClose = connection.State != System.Data.ConnectionState.Open;
    if (shouldClose)
    {
        await connection.OpenAsync();
    }

    await using var command = connection.CreateCommand();
    command.CommandText = """
        SELECT CASE
            WHEN EXISTS (
                SELECT 1
                FROM sys.tables
                WHERE is_ms_shipped = 0
                  AND name <> '__EFMigrationsHistory')
            THEN 1
            ELSE 0
        END
        """;

    var result = await command.ExecuteScalarAsync();
    if (shouldClose)
    {
        await connection.CloseAsync();
    }

    return Convert.ToInt32(result) == 1;
}

async Task<bool> HasMigrationHistoryAsync(CondoDbContext dbContext)
{
    var connection = dbContext.Database.GetDbConnection();
    var shouldClose = connection.State != System.Data.ConnectionState.Open;
    if (shouldClose)
    {
        await connection.OpenAsync();
    }

    await using var command = connection.CreateCommand();
    command.CommandText = """
        SELECT CASE
            WHEN OBJECT_ID(N'[__EFMigrationsHistory]', N'U') IS NOT NULL
            THEN 1
            ELSE 0
        END
        """;

    var result = await command.ExecuteScalarAsync();
    if (shouldClose)
    {
        await connection.CloseAsync();
    }

    return Convert.ToInt32(result) == 1;
}

async Task CreateMigrationHistoryBaselineAsync(CondoDbContext dbContext, IReadOnlyCollection<string> migrationIds)
{
    if (migrationIds.Count == 0)
    {
        return;
    }

    var productVersion = typeof(DbContext).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
        .InformationalVersion
        .Split('+')[0] ?? "8.0.0";

    await dbContext.Database.ExecuteSqlRawAsync("""
        IF OBJECT_ID(N'[__EFMigrationsHistory]', N'U') IS NULL
        BEGIN
            CREATE TABLE [__EFMigrationsHistory] (
                [MigrationId] nvarchar(150) NOT NULL,
                [ProductVersion] nvarchar(32) NOT NULL,
                CONSTRAINT [PK___EFMigrationsHistory] PRIMARY KEY ([MigrationId])
            );
        END
        """);

    foreach (var migrationId in migrationIds)
    {
        await dbContext.Database.ExecuteSqlInterpolatedAsync($"""
            IF NOT EXISTS (
                SELECT 1
                FROM [__EFMigrationsHistory]
                WHERE [MigrationId] = {migrationId})
            BEGIN
                INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
                VALUES ({migrationId}, {productVersion});
            END
            """);
    }
}
