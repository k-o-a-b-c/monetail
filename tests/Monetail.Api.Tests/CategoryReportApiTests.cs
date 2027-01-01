using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Xunit;
using static Monetail.Api.Tests.AuthDatabaseFixture;
using static Monetail.Api.Tests.RecordApiTestData;

namespace Monetail.Api.Tests;

public sealed class CategoryReportApiTests
{
    private static string Path(RecordApiFixture f) => $"/ledgers/{f.Ledger}/reports/categories";

    private static async Task<JsonObject> Read(RecordApiFixture f, string query = "year=2026", HttpClient? client = null)
    {
        using var response = await (client ?? f.Client).GetAsync(Path(f) + "?" + query);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{response.StatusCode}: {body}");
        var report = JsonNode.Parse(body)!.AsObject();
        Keys(report, "categories", "total");
        Keys(report["total"]!.AsObject(), "months", "annual");
        Assert.Equal(12, report["total"]!["months"]!.AsArray().Count);
        foreach (var row in report["categories"]!.AsArray())
        {
            Keys(row!.AsObject(), "categoryId", "months", "annual");
            Assert.Equal(12, row["months"]!.AsArray().Count);
        }
        return report;
    }

    private static string Annual(JsonObject report) => report["total"]!["annual"]!.GetValue<string>();

    [Fact]
    public async Task RestoresEachDetailOnceAndKeepsUnknownPeopleInTheFilter()
    {
        await using var f = await RecordApiFixture.Create();
        var receipt = f.Input();
        receipt["isProvisional"] = true;
        var lines = receipt["groups"]![0]!["details"]!.AsArray();
        lines[0]!["unitPrice"] = 19;
        var unassigned = lines[0]!.DeepClone();
        unassigned["personIds"] = new JsonArray();
        unassigned["displayOrder"] = 1;
        lines.Add(unassigned);
        await f.CreateReceipt(receipt);
        SeedTransferList(f, 1);
        var all = await Read(f);
        Assert.Equal("41", Annual(all));
        Assert.Equal("41", all["categories"]![0]!["months"]![10]!.GetValue<string>());
        Assert.Equal("0", all["categories"]![1]!["annual"]!.GetValue<string>());
        Assert.Equal("20", Annual(await Read(f, "year=2026&exactMatch=true")));
        Assert.Equal("20", Annual(await Read(f, $"year=2026&ownerPersonId={f.Owner}&personIds={f.Other}")));
        Assert.Equal("0", Annual(await Read(f, $"year=2026&ownerPersonId={f.Other}")));
        Assert.Equal("20", Annual(await Read(f, $"year=2026&personIds={f.Owner},{f.Other}&exactMatch=TRUE")));
        var unknown = Guid.NewGuid();
        Assert.Equal("0", Annual(await Read(f, $"year=2026&personIds={unknown}")));
        Assert.Equal("20", Annual(await Read(f, $"year=2026&personIds={f.Owner},{unknown}")));
        Assert.Equal("0", Annual(await Read(f, $"year=2026&personIds={f.Owner},{f.Other},{unknown}&exactMatch=true")));
    }

    [Fact]
    public async Task OnePersonRoundsTheTotalSeparatelyFromCategoryRows()
    {
        await using var f = await RecordApiFixture.Create();
        var receipt = f.Input();
        receipt["taxInclusionMode"] = "Inclusive";
        var groups = receipt["groups"]!.AsArray();
        groups[0]!["details"]![0]!["unitPrice"] = 1;
        var second = groups[0]!.DeepClone();
        second["categoryId"] = f.OtherCategory;
        groups.Add(second);
        await f.CreateReceipt(receipt);
        var report = await Read(f, $"year=2026&personIds={f.Other}&onePerson=true");
        Assert.Equal("1", Annual(report));
        Assert.Equal("1", report["total"]!["months"]![10]!.GetValue<string>());
        Assert.All(report["categories"]!.AsArray(), row => Assert.Equal("1", row!["annual"]!.GetValue<string>()));
    }

    [Fact]
    public async Task IncludesOneDayCategoriesInMasterOrderAndReturnsZeroWithoutRows()
    {
        await using var f = await RecordApiFixture.Create();
        f.App.Database.Execute($"UPDATE ledger_categories SET valid_from='2026-12-31', valid_to='2026-12-31', display_order=5 WHERE id='{DbUuid(f.Category)}'");
        f.App.Database.Execute($"UPDATE ledger_categories SET valid_from='2026-01-01', valid_to='2026-01-01', display_order=1 WHERE id='{DbUuid(f.OtherCategory)}'");
        var report = await Read(f);
        Assert.Equal(new[] { D(f.OtherCategory), D(f.Category) },
            report["categories"]!.AsArray().Select(row => row!["categoryId"]!.GetValue<string>()));
        foreach (var year in new[] { "0001", "9999" })
        {
            var empty = await Read(f, $"year={year}");
            Assert.Empty(empty["categories"]!.AsArray());
            Assert.All(empty["total"]!["months"]!.AsArray(), amount => Assert.Equal("0", amount!.GetValue<string>()));
            Assert.Equal("0", Annual(empty));
        }
    }

    [Fact]
    public async Task ChecksMembershipFirstAndRestrictsOnlyPersonIdsToDFormat()
    {
        await using var f = await RecordApiFixture.Create();
        using var anonymous = f.App.Client();
        using var rejected = await anonymous.GetAsync(Path(f));
        Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
        var owner = Guid.Parse(f.Owner);
        foreach (var role in new[] { "Admin", "Editor", "Viewer" })
        {
            f.Role(role);
            Assert.Equal("0", Annual(await Read(f, $"year=2026&ownerPersonId={owner:N}&personIds={DbUuid(owner)}")));
        }
        foreach (var (suffix, field) in new[]
        {
            ("personIds=", "personIds"), ($"personIds={owner:N}", "personIds"),
            ($"personIds={Guid.Empty}", "personIds"), ($"personIds={owner},", "personIds"),
            ($"personIds={owner},{DbUuid(owner)}", "personIds"), ($"personIds={owner}&PersonIds={f.Other}", "personIds"),
            ("exactMatch=1", "exactMatch"), ("exactMatch=true&exactMatch=false", "exactMatch"),
            ("onePerson=", "onePerson"), ("onePerson=true", "onePerson"),
            ($"personIds={owner}&exactMatch=true&onePerson=true", "onePerson"),
            ($"personIds={owner},{f.Other}&onePerson=true", "onePerson"), ("q=shop", "q")
        })
        {
            using var invalid = await f.Client.GetAsync(Path(f) + "?year=2026&" + suffix);
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            Assert.Equal(field, InvalidInputAssertions.ReadField(await invalid.Content.ReadFromJsonAsync<JsonObject>()), ignoreCase: true);
        }
        f.App.Database.Execute("DELETE FROM ledger_members");
        using var denied = await f.Client.GetAsync(Path(f) + "?year=invalid");
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
    }

    [Fact]
    public async Task CategorySetAndAmountsShareMembershipSnapshot()
    {
        await using var f = await RecordApiFixture.Create();
        var id = await f.CreateReceipt(f.Input());
        var mutation = new CommitBeforeRecordRead("JOIN \"ledger_receipt_groups\"", f.App.Database,
            $"UPDATE ledger_receipts SET transaction_at='2027-01-01 01:00:00' WHERE id='{DbUuid(id)}'");
        using var factory = HistoryHost(f, mutation);
        using var reader = f.App.Client(factory);
        await f.App.LoginAsync(reader);
        Assert.Equal("110", Annual(await Read(f, client: reader)));
        Assert.True(mutation.Committed);
        Assert.Equal("0", Annual(await Read(f, client: reader)));
    }
}
