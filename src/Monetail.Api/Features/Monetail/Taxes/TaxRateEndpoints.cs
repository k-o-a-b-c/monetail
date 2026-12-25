using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Monetail.Api.Features.Monetail.Ledgers;
using Monetail.Api.Http;
using Monetail.Api.Persistence;

namespace Monetail.Api.Features.Monetail.Taxes;

internal static class TaxRateEndpoints
{
    private sealed record TaxRateInfo(string TaxCategoryCode, DateOnly ValidFrom, DateOnly? ValidTo, string? Rate);
    private sealed record TaxRatesResponse(TaxRateInfo[] Rates);

    internal static void MapTaxRates(this WebApplication app)
    {
        app.MapGet("/tax-rates", async (HttpRequest request, ApiDbContext context, CancellationToken token) =>
        {
            LedgerPayload.RequireEmptyQuery(request.Query);
            var rates = await context.Set<TaxRateHistory>().AsNoTracking()
                .Select(row => new TaxRateInfo(row.TaxCategoryCode, row.ValidFrom, row.ValidTo, FormatRate(row.Rate)))
                .ToArrayAsync(token);
            return Results.Ok(new TaxRatesResponse(rates));
        }).RequireAuthorization().RequireBusinessBodyProtection()
            .RequireRateLimiting(LedgerRateLimits.ReadPolicy).AddEndpointFilter<LedgerApiFilter>();
    }

    private static string? FormatRate(decimal? rate) =>
        rate?.ToString(CultureInfo.InvariantCulture);
}
