using System.Data.Common;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Monetail.Api.Persistence;
using Xunit;
using static Monetail.Api.Tests.AuthDatabaseFixture;

namespace Monetail.Api.Tests;

// 共通の家計簿/認証/隔離SQLite fixtureを再利用する。
public sealed partial class CategoryApiTests
{
    private const string TaxPath = "/tax-rates";
    private static void TaxRow(Fixture f, string code, string start, string? end, string? rate)
    {
        var to = end is null ? "NULL" : $"'{end}'"; var value = rate is null ? "NULL" : $"'{rate}'";
        f.App.Database.Execute($"INSERT INTO tax_rate_history (id,tax_category_code,valid_from,valid_to,rate,revision) VALUES ('{DbUuid(Guid.NewGuid())}','{code}','{start}',{to},{value},'{DbUuid(Guid.NewGuid())}')");
    }
    [Fact]
    public async Task TaxRatesEmptyDatabaseDoesNotSeedHistory()
    {
        await using var f = await Fixture.Create(); var before = f.Snapshot();
        var result = await Send(f.Client, "GET", TaxPath);
        Assert.Equal(new[] { "rates" }, result.EnumerateObject().Select(p => p.Name)); Assert.Empty(result.GetProperty("rates").EnumerateArray());
        Assert.Equal(before, f.Snapshot());
    }
    [Theory]
    [InlineData("Admin")] [InlineData("Editor")] [InlineData("Viewer")]
    public async Task TaxRatesAllPeriodsAndCodesPreserveNullZeroAndDecimals(string role)
    {
        await using var f = await Fixture.Create(); f.Role(role);
        TaxRow(f, "Standard", "0001-01-01", "1989-03-31", null);
        TaxRow(f, "Standard", "1989-04-01", "1997-03-31", "3.00");
        TaxRow(f, "Standard", "2099-04-01", null, "0.00");
        TaxRow(f, "ReducedFood", "2019-10-01", null, "0.1250000000000000000000000001");
        TaxRow(f, "ReducedNewspaper", "2019-10-01", null, "0.1250000000000000000000000001");
        TaxRow(f, "Exempt", "0001-01-01", null, null);
        var before = f.Snapshot(); var result = await Send(f.Client, "GET", TaxPath);
        var rows = result.GetProperty("rates").EnumerateArray().ToArray(); Assert.Equal(6, rows.Length);
        Assert.All(rows, row => Assert.Equal(new[] { "rate", "taxCategoryCode", "validFrom", "validTo" }, row.EnumerateObject().Select(p => p.Name).Order()));
        Assert.Equal(JsonValueKind.Null, rows.Single(r => r.GetProperty("taxCategoryCode").GetString() == "Exempt").GetProperty("rate").ValueKind);
        var standard = rows.Where(r => r.GetProperty("taxCategoryCode").GetString() == "Standard").OrderBy(r => r.GetProperty("validFrom").GetString()).ToArray();
        Assert.Equal("0001-01-01", standard[0].GetProperty("validFrom").GetString()); Assert.Equal(JsonValueKind.Null, standard[0].GetProperty("rate").ValueKind);
        Assert.Equal("1989-03-31", standard[0].GetProperty("validTo").GetString()); Assert.Equal(JsonValueKind.String, standard[1].GetProperty("rate").ValueKind); Assert.Equal(3m, decimal.Parse(standard[1].GetProperty("rate").GetString()!, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(0m, decimal.Parse(standard[2].GetProperty("rate").GetString()!, System.Globalization.CultureInfo.InvariantCulture));
        foreach (var code in new[] { "ReducedFood", "ReducedNewspaper" })
            Assert.Equal("0.1250000000000000000000000001", rows.Single(r => r.GetProperty("taxCategoryCode").GetString() == code).GetProperty("rate").GetString());
        Assert.Equal(before, f.Snapshot());
    }
    [Fact]
    public async Task TaxRatesDoNotRequireMembershipAndTheLedgerRouteIsNotMapped()
    {
        await using var f = await Fixture.Create();
        TaxRow(f, "Standard", "2000-01-01", null, "10");
        var expected = await Send(f.Client, "GET", TaxPath);
        f.App.Database.Execute($"DELETE FROM ledger_members WHERE ledger_id='{DbUuid(f.Ledger)}'");
        Assert.Equal(expected.GetRawText(), (await Send(f.Client, "GET", TaxPath)).GetRawText());

        using var old = await f.Client.GetAsync($"/ledgers/{f.Ledger}/tax-rates");
        Assert.Equal(HttpStatusCode.NotFound, old.StatusCode);
        Assert.Empty(await old.Content.ReadAsByteArrayAsync());

        using var anonymous = f.App.Client();
        using var response = await anonymous.GetAsync(TaxPath + "?unknown=1");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
    }

    [Theory]
    [InlineData("?unused=x")]
    [InlineData("?unused=x&unused=y")]
    public async Task TaxRatesRejectsUndefinedQueries(string query)
    {
        await using var f = await Fixture.Create();
        var invalid = await Send(f.Client, "GET", TaxPath + query, status: 400);
        Assert.Equal("unused", InvalidInputAssertions.ReadField(invalid));
    }

    [Theory]
    [InlineData("http://monetail.example.test/tax-rates")]
    [InlineData("https://other.example.test/tax-rates")]
    public async Task TaxRatesUsesProtectedOrigin(string uri)
    {
        await using var f = await Fixture.Create();
        using var response = await f.Client.GetAsync(uri);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task TaxRatesKeepsExistingReadAndWriteOriginBoundary()
    {
        await using var f = await Fixture.Create();
        f.Client.DefaultRequestHeaders.Remove("Origin"); f.Client.DefaultRequestHeaders.Add("Origin", "https://other.example.test");
        await Send(f.Client, "GET", TaxPath);
        await Send(f.Client, "POST", f.Root, CreateInput(), 403, boundaryForbidden: true);
    }
    [Fact]
    public async Task TaxRatesUsesSharedReadLimit()
    {
        await using var f = await Fixture.Create();
        for (var i = 0; i < 120; i++) await Send(f.Client, "GET", TaxPath);
        await Send(f.Client, "GET", $"/ledgers/{f.Ledger}/people", status: 429);
    }
    [Fact]
    public async Task TaxRatesRejectsAccountDisabledBeforeRequest()
    {
        await using var f = await Fixture.Create();
        f.App.Database.Execute($"UPDATE AspNetUsers SET is_enabled=0 WHERE Id='{f.App.UserId}'");
        using var response = await f.Client.GetAsync(TaxPath);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TaxRatesAuthenticatesAtReceiptAndSafelyReportsReadFailure(bool failStore)
    {
        await using var f = await Fixture.Create();
        TaxRow(f, "Standard", "2000-01-01", null, "10");
        var mutation = new TaxReadMutation(f.App.Time, failStore);
        await using var factory = f.App.Factory.WithWebHostBuilder(b => b.ConfigureServices(services =>
            services.AddDbContext<ApiDbContext>((_, options) => options.AddInterceptors(mutation))));
        using var client = f.App.Client(factory);
        client.DefaultRequestHeaders.Add("Cookie", f.App.SessionCookie);
        var before = f.Snapshot();
        mutation.Armed = true;
        var result = await Send(client, "GET", TaxPath, status: failStore ? 500 : 200);
        Assert.False(mutation.Armed);
        if (failStore)
        {
            StoreProblemAssertions.AssertInternalError(result);
            Assert.False(result.TryGetProperty("rates", out _));
        }
        else
        {
            // 認証受付後の失効は今回の読取を中断せず、次の要求の受付で拒否する。
            Assert.Single(result.GetProperty("rates").EnumerateArray());
            using var next = await client.GetAsync(TaxPath);
            Assert.Equal(HttpStatusCode.Unauthorized, next.StatusCode);
        }
        Assert.Equal(before, f.Snapshot());
    }

    private sealed class TaxReadMutation(LoginTestApp.LoginTime clock, bool failStore) : DbCommandInterceptor
    {
        public bool Armed;
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken token = default)
        {
            if (Armed && command.CommandText.Contains("FROM \"tax_rate_history\"", StringComparison.Ordinal))
            {
                Armed = false;
                if (failStore) throw new InvalidOperationException("synthetic");
                clock.Advance(TimeSpan.FromDays(15));
            }
            return ValueTask.FromResult(result);
        }
    }
}
