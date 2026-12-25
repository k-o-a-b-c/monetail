using Xunit;
using static Monetail.Api.Tests.RecordApiTestData;

namespace Monetail.Api.Tests;

public sealed partial class TransferAutofillApiTests
{
    [Fact]
    public async Task UnmappedWriterAcceptsValidSourceFormatWithoutCheckingExistence()
    {
        await using var f = await RecordApiFixture.Create();
        var source = Guid.NewGuid();
        var before = f.Snapshot();
        foreach (var value in new[] { source.ToString("D"), source.ToString("N"), source.ToString("B"), $" {source:D} " })
            AssertTransferPair(await TransferAutofill(f, TransferAutofillQuery(from: value)), null, null);
        Assert.Equal(before, f.Snapshot());
        foreach (var route in new[] { "transfer-suggestions", "transfer-autofill" })
        {
            using var response = await f.Client.GetAsync($"/ledgers/{D(f.Ledger)}/{route}");
            Assert.Equal(404, (int)response.StatusCode);
            Assert.Empty(await response.Content.ReadAsStringAsync());
        }
    }

    [Theory]
    [InlineData("", "name")]
    [InlineData("name=", "name")]
    [InlineData("name=振替&name=重複", "name")]
    [InlineData("name=振替&fromPaymentMethodId=&fromPaymentMethodId=", "fromPaymentMethodId")]
    [InlineData("name=振替&q=振替", "q")]
    [InlineData("name=振替&limit=100", "limit")]
    public async Task TransferAutofillRejectsMissingDuplicateAndUnknownQueryFields(string query, string field)
    {
        await using var f = await RecordApiFixture.Create(); f.Role("Admin", f.Owner); var before = f.Snapshot(); var error = await TransferAutofill(f, query, 400);
        Assert.Equal(field, InvalidInputAssertions.ReadField(error)); Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData("2026-1-10")] [InlineData("2026-11-1")] [InlineData("2026-02-29")] [InlineData("0000-01-01")]
    [InlineData("2026-11-10T00:00:00")] [InlineData("2026-11-10Z")] [InlineData("2026-11-10+09:00")] [InlineData(" 2026-11-10 ")]
    public async Task TransferAutofillRequiresExactRealCalendarDate(string date)
    {
        await using var f = await RecordApiFixture.Create(); f.Role("Admin", f.Owner); var before = f.Snapshot(); Assert.Equal("transactionDate", InvalidInputAssertions.ReadField((await TransferAutofill(f, TransferAutofillQuery(date: date), 400)))); Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData(100, false, 200)] [InlineData(101, false, 200)] [InlineData(50, true, 200)] [InlineData(51, true, 200)]
    public async Task TransferAutofillCountsNameInUtf16CodeUnitsAndPreservesOriginalText(int count, bool emoji, int status)
    {
        await using var f = await RecordApiFixture.Create(); f.Role("Admin", f.Owner); var name = emoji ? string.Concat(Enumerable.Repeat("😀", count)) : new string('a', count); var stored = count is 100 or 50;
        if (stored)
            TransferCandidate(f, 1, name);
        var before = f.Snapshot();
        var result = await TransferAutofill(f, TransferAutofillQuery(name), status);
        AssertTransferPair(result, stored ? f.Payment : null, stored ? f.OtherPayment : null);
        Assert.Equal(before, f.Snapshot());
    }

    [Theory]
    [InlineData("")] [InlineData("bad")] [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task TransferAutofillRequiresNonzeroGuidForSpecifiedSource(string source)
    {
        await using var f = await RecordApiFixture.Create(); f.Role("Admin", f.Owner); var before = f.Snapshot(); Assert.Equal("fromPaymentMethodId", InvalidInputAssertions.ReadField((await TransferAutofill(f, TransferAutofillQuery(from: source), 400)))); Assert.Equal(before, f.Snapshot());
    }
}
