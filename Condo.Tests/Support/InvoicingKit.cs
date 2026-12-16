using Condo.Api.Services;
using Condo.Application.Abstractions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;

namespace Condo.Tests.Support;

/// <summary>Armado de los servicios de emision de facturas al publicar, para las pruebas.</summary>
public static class InvoicingKit
{
    public static InvoiceIssuanceService Issuance(ICondoDbContext db) =>
        new(db, NullLogger<InvoiceIssuanceService>.Instance);

    public static PeriodPublicationService Publication(ICondoDbContext db) =>
        new(db, Issuance(db), new PushDispatcher(db, new NoopPushSender(), NullLogger<PushDispatcher>.Instance),
            NullLogger<PeriodPublicationService>.Instance);

    public static CompanyLocaleService Locales(ICondoDbContext db) =>
        new(db, new MemoryCache(new MemoryCacheOptions()));
}
