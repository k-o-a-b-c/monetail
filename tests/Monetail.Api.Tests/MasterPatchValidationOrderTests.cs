using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Monetail.Api.Persistence;
using Xunit;
using static Monetail.Api.Tests.AuthDatabaseFixture;

namespace Monetail.Api.Tests;

public sealed partial class MasterPeriodApiTests
{
    [Theory]
    [InlineData("people", "ledger_people", "personId")]
    [InlineData("categories", "ledger_categories", "categoryId")]
    [InlineData("payment-methods", "ledger_payment_methods", "paymentMethodId")]
    public async Task IndividualPatchSeparatesInputOnlyErrorsFromMergedPeriodErrors(
        string collection, string table, string idField)
    {
        await using var f = await RecordApiFixture.Create();
        var id = collection switch { "people" => f.Owner, "categories" => f.Category, _ => f.Payment };
        var root = $"/ledgers/{f.Ledger}/{collection}";
        var target = $"{root}/{id}";
        var missing = $"{root}/{Guid.NewGuid():D}";
        var stale = Guid.NewGuid();
        f.App.Database.Execute($"UPDATE {table} SET valid_to='2026-02-06' WHERE id='{DbUuid(id)}'");
        var revision = (string)f.App.Database.Scalar($"SELECT revision FROM {table} WHERE id='{DbUuid(id)}'")!;

        await RejectPatch(f, missing, new { revision = Guid.Empty }, HttpStatusCode.BadRequest, "revision");
        await RejectPatch(f, missing, new { revision = stale, validFrom = "2026-02-30" }, HttpStatusCode.BadRequest, "validFrom");
        var blank = new { revision = stale, name = " " };
        var reversed = new { revision = stale, validFrom = "2026-02-07", validTo = "2026-02-06" };
        foreach (var (body, field) in new (object, string)[] { (blank, "name"), (reversed, "validTo") })
        {
            if (collection == "payment-methods")
                await RejectPatch(f, missing, body, HttpStatusCode.NotFound);
            else
                await RejectPatch(f, missing, body, HttpStatusCode.BadRequest, field);
            await RejectPatch(f, target, body, HttpStatusCode.BadRequest, field);
        }
        if (collection == "categories")
        {
            await RejectPatch(f, missing, new { revision = stale, incomeExpense = "Other" }, HttpStatusCode.BadRequest, "incomeExpense");
            await RejectPatch(f, target, new { revision = stale, taxCategoryCode = "Other" }, HttpStatusCode.BadRequest, "taxCategoryCode");
        }

        var staleBody = new { revision = stale, validFrom = "2026-02-07" };
        await RejectPatch(f, missing, staleBody, HttpStatusCode.NotFound);
        var conflict = await RejectPatch(f, target, staleBody, HttpStatusCode.Conflict);
        var latest = conflict.GetProperty("latest");
        Assert.Equal(Guid.Parse(id), latest.GetProperty(idField).GetGuid());
        Assert.Equal(Guid.Parse(revision), latest.GetProperty("revision").GetGuid());
        await RejectPatch(f, target, new { revision, validFrom = "2026-02-07" }, HttpStatusCode.BadRequest, "validTo");

        // 省略された終了日は現在値を引き継ぐが、明示した null は終了日を解除する。
        using var cleared = await f.Client.PatchAsJsonAsync(target, new { revision, validFrom = "2026-02-07", validTo = (string?)null });
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        Assert.Equal(1L, f.App.Database.Scalar($"SELECT COUNT(*) FROM {table} WHERE id='{DbUuid(id)}' AND valid_from='2026-02-07' AND valid_to IS NULL AND revision<>'{revision}'"));
    }

    [Theory]
    [InlineData("people")]
    [InlineData("payment-methods")]
    public async Task IndividualPatchChecksWireTypesBeforePersonOrOwnerAccessAndValuesAfterIt(string collection)
    {
        await using var f = await RecordApiFixture.Create();
        f.Role("Editor", f.Owner);
        var target = $"/ledgers/{f.Ledger}/{collection}/" + (collection == "people" ? f.Other : f.OtherPayment);
        var stale = Guid.NewGuid();
        await RejectPatch(f, target, new { revision = Guid.Empty }, HttpStatusCode.BadRequest, "revision");
        await RejectPatch(f, target, new { revision = stale, name = 7 }, HttpStatusCode.BadRequest, "name");
        await RejectPatch(f, target, new { revision = stale, validTo = "2026-02-30" }, HttpStatusCode.BadRequest, "validTo");
        await RejectPatch(f, target, new { revision = stale, name = " " }, HttpStatusCode.Forbidden);
        await RejectPatch(f, target, new { revision = stale, validFrom = "2026-02-07", validTo = "2026-02-06" }, HttpStatusCode.Forbidden);
        if (collection == "people")
        {
            var own = $"/ledgers/{f.Ledger}/people/{f.Owner}";
            f.App.Database.Execute($"UPDATE ledger_people SET valid_from='2026-02-06' WHERE id='{DbUuid(f.Owner)}'");
            await RejectPatch(f, own, new { revision = stale, validFrom = "2026-02-06" }, HttpStatusCode.Forbidden);
            await RejectPatch(f, own, new { revision = stale, validTo = (string?)null }, HttpStatusCode.Forbidden);
        }
    }

    [Theory]
    [InlineData("people", "ledger_people")]
    [InlineData("categories", "ledger_categories")]
    [InlineData("payment-methods", "ledger_payment_methods")]
    public async Task IndividualPatchRechecksReferencedPeriodEvenWithoutAValueChange(string collection, string table)
    {
        await using var f = await RecordApiFixture.Create();
        await f.CreateReceipt(f.Input());
        var id = collection switch { "people" => f.Owner, "categories" => f.Category, _ => f.Payment };
        var target = $"/ledgers/{f.Ledger}/{collection}/{id}";
        f.App.Database.Execute($"UPDATE {table} SET valid_to='2026-11-09' WHERE id='{DbUuid(id)}'");
        var revision = (string)f.App.Database.Scalar($"SELECT revision FROM {table} WHERE id='{DbUuid(id)}'")!;
        var before = f.Snapshot();
        foreach (var body in new object[] { new { revision }, new { revision, validTo = "2026-11-09" } })
        {
            using var conflict = await f.Client.PatchAsJsonAsync(target, body);
            await MasterConflictAssertions.AssertResponseAsync(conflict, "period_conflict", "validTo");
            Assert.Equal(before, f.Snapshot());
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PersonConflictRechecksDateOrSelfPermissionBeforeReturningLatest(bool editingDate)
    {
        await using var f = await RecordApiFixture.Create();
        f.Role(editingDate ? "Admin" : "Editor", f.Owner);
        var accessChange = new ChangePersonPermissionOnRead(editingDate);
        await using var host = f.App.NewFactory().WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.AddDbContext<ApiDbContext>(options => options.AddInterceptors(accessChange))));
        using var client = f.App.Client(host);
        await f.App.LoginAsync(client, count: 1);
        await LoginTestApp.CsrfAsync(client);
        var before = f.Snapshot();
        accessChange.Armed = true;
        object body = editingDate ? new { revision = Guid.NewGuid(), validTo = (string?)null }
            : new { revision = Guid.NewGuid(), name = "本人のみ" };
        using var rejected = await client.PatchAsJsonAsync($"/ledgers/{f.Ledger}/people/{f.Owner}", body);
        Assert.False(accessChange.Armed);
        await ForbiddenAssertions.AssertResponseAsync(rejected);
        Assert.Equal(before, f.Snapshot());
    }

    // 初回の権限確認後、競合用の人物行を読むときに同じトランザクション内で権限を変える。
    private sealed class ChangePersonPermissionOnRead(bool editingDate) : DbCommandInterceptor
    {
        internal bool Armed { get; set; }
        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (Armed && command.Transaction is not null && command.CommandText.Contains("FROM \"ledger_people\"", StringComparison.Ordinal))
            {
                Armed = false;
                using var mutation = command.Connection!.CreateCommand();
                mutation.Transaction = command.Transaction;
                mutation.CommandText = editingDate ? "UPDATE ledger_members SET role='Editor'" : "UPDATE ledger_members SET person_id=NULL";
                await mutation.ExecuteNonQueryAsync(cancellationToken);
            }
            return result;
        }
    }

    private static async Task<JsonElement> RejectPatch(RecordApiFixture f, string path, object input,
        HttpStatusCode expected, string? field = null)
    {
        var before = f.Snapshot();
        using var response = await f.Client.PatchAsJsonAsync(path, input);
        Assert.Equal(expected, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        switch (expected)
        {
            case HttpStatusCode.BadRequest:
                Assert.Equal(field, InvalidInputAssertions.ReadField(body));
                break;
            case HttpStatusCode.Forbidden:
                ForbiddenAssertions.AssertBody(body);
                break;
            case HttpStatusCode.NotFound:
                NotFoundAssertions.AssertBody(body);
                break;
            case HttpStatusCode.Conflict:
                RecordRevisionAssertions.Check(body);
                break;
        }
        Assert.Equal(before, f.Snapshot());
        return body;
    }
}
