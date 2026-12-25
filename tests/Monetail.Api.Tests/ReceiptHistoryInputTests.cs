using System.Net;
using Xunit;
using static Monetail.Api.Tests.RecordApiTestData;

namespace Monetail.Api.Tests;

public sealed partial class ReceiptSuggestionsApiTests
{
    [Theory]
    [InlineData("suggestions", "", "kind")] [InlineData("suggestions", "kind=unknown", "kind")]
    [InlineData("suggestions", "kind=shopName&limit=10", "limit")] [InlineData("suggestions", "kind=shopName&q=a&q=b", "q")]
    [InlineData("suggestions", "kind=shopLocation", "shopName")] [InlineData("suggestions", "kind=shopLocation&shopName=", "shopName")]
    [InlineData("suggestions", "kind=itemName&shopName=ABC", "categoryId")] [InlineData("suggestions", "kind=itemName&shopName=ABC&categoryId=bad", "categoryId")]
    [InlineData("suggestions", "kind=shopName&categoryId=bad", "categoryId")]
    [InlineData("autofill", "", "shopName")]
    [InlineData("autofill", "shopName=", "shopName")]
    [InlineData("autofill", "shopName=ABC&transactionDate=2026-11-10", "transactionDate")]
    [InlineData("autofill", "shopName=ABC&personId=bad", "personId")]
    [InlineData("autofill", "shopName=A&SHOPNAME=B", "SHOPNAME")]
    public async Task HistoryRejectsInvalidAndUnsupportedQueriesWithCommonField(string operation, string query, string field)
    {
        await using var f = await RecordApiFixture.Create(); var error = await HistoryGet(f, operation, query, 400);
        Assert.Equal(field, InvalidInputAssertions.ReadField(error));
    }

    [Theory]
    [InlineData("q", 100)] [InlineData("q", 101)] [InlineData("shopName", 100)] [InlineData("shopName", 101)]
    public async Task HistoryInputAllowsMoreThanOneHundredUtf16Units(string field, int length)
    {
        await using var f = await RecordApiFixture.Create(); var value = string.Concat(Enumerable.Repeat("😀", length / 2)) + (length % 2 == 0 ? "" : "a");
        var query = field == "q" ? "kind=shopName&q=" + Uri.EscapeDataString(value) : "kind=shopLocation&shopName=" + Uri.EscapeDataString(value);
        var result = await HistoryGet(f, "suggestions", query);
        Assert.Empty(Names(result));
        if (field == "shopName") await HistoryGet(f, "autofill", "shopName=" + Uri.EscapeDataString(value));
    }

    [Fact]
    public async Task OldHistoryRoutesAreNotMapped()
    {
        await using var f = await RecordApiFixture.Create();
        foreach (var name in new[] { "receipt-suggestions", "receipt-autofill" })
        {
            using var response = await f.Client.GetAsync($"/ledgers/{D(f.Ledger)}/{name}");
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Empty(await response.Content.ReadAsStringAsync());
        }
    }

    [Fact]
    public async Task HistoryDoesNotCountExpandedSearchNormalizationOrAddUrlByteLimits()
    {
        await using var f = await RecordApiFixture.Create(); var text = new string('㍿', 100);
        await HistoryGet(f, "suggestions", "kind=shopName&q=" + Uri.EscapeDataString(text));
        await HistoryGet(f, "autofill", "shopName=" + Uri.EscapeDataString(text));
    }
}
