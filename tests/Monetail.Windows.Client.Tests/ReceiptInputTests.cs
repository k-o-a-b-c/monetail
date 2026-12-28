using Monetail.Domain.Receipts;
using Monetail.Windows.Authentication;
using System.Net;
using System.Text;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;
using Xunit;

namespace Monetail.Windows.Client.Tests;

public sealed partial class ReceiptsClientTests
{
    [Theory]
    [InlineData("month")] [InlineData("monthRange")] [InlineData("monthCase")] [InlineData("monthMissing")]
    [InlineData("owner")] [InlineData("payment")] [InlineData("ledger")] [InlineData("receipt")]
    [InlineData("kind")] [InlineData("shopMissing")] [InlineData("categoryMissing")] [InlineData("scope")] [InlineData("extraCategory")]
    [InlineData("emptyShop")] [InlineData("nullShop")]
    public async Task InvalidReadInputsNeverSendHttp(string kind)
    {
        using var f = new Fixture(_ => throw new InvalidOperationException());
        await Assert.ThrowsAsync<ReceiptInputException>(async () => {
            switch (kind) {
                case "month": await f.Api.ListReceiptsAsync(Ledger, new("2026-1")); break;
                case "monthRange": await f.Api.ListReceiptsAsync(Ledger, new("2026-13")); break;
                case "monthCase": await f.Api.ListReceiptsAsync(Ledger, new("ALL")); break;
                case "monthMissing": await f.Api.ListReceiptsAsync(Ledger, new(null!)); break;
                case "owner": await f.Api.ListReceiptsAsync(Ledger, new("all", ownerPersonId: Guid.Empty)); break;
                case "payment": await f.Api.ListReceiptsAsync(Ledger, new("all", paymentMethodId: Guid.Empty)); break;
                case "ledger": await f.Api.ListReceiptsAsync(Guid.Empty, new("all")); break;
                case "receipt": await f.Api.GetReceiptAsync(Ledger, Guid.Empty); break;
                case "kind": await f.Api.GetReceiptSuggestionsAsync(Ledger, new((ReceiptSuggestionKind)99)); break;
                case "shopMissing": await f.Api.GetReceiptSuggestionsAsync(Ledger, new(ReceiptSuggestionKind.ShopLocation)); break;
                case "categoryMissing": await f.Api.GetReceiptSuggestionsAsync(Ledger, new(ReceiptSuggestionKind.ItemName, "店舗")); break;
                case "scope": await f.Api.GetReceiptSuggestionsAsync(Ledger, new(ReceiptSuggestionKind.ShopName, "店舗")); break;
                case "extraCategory": await f.Api.GetReceiptSuggestionsAsync(Ledger, new(ReceiptSuggestionKind.ShopLocation, "店舗", Guid.NewGuid())); break;
                case "emptyShop": await f.Api.GetReceiptAutofillAsync(Ledger, new("")); break;
                default: await f.Api.GetReceiptAutofillAsync(Ledger, new(null!)); break;
            }
        });
        Assert.Empty(f.Requests); Assert.NotNull(f.Store.Current);
    }

    [Fact]
    public async Task QueriesRetainRawTextWithoutLengthLimitsOrAutofillDate()
    {
        var text = string.Concat(Enumerable.Repeat("😀", 51));
        using var f = new Fixture(request => {
            var query = Query(request);
            if (request.RequestUri!.AbsolutePath.EndsWith("/receipts", StringComparison.Ordinal)) {
                Assert.Equal("", query["cursor"]); Assert.Equal("", query["q"]); return Json(Page([]));
            }
            if (request.RequestUri.AbsolutePath.EndsWith("/receipts/suggestions", StringComparison.Ordinal)) {
                Assert.Equal(text, query["q"]); Assert.Equal(" すーぱー ", query["shopName"]);
                return Json(new { suggestions = Array.Empty<string>(), hasMore = false });
            }
            Assert.Equal(text, query["shopName"]); Assert.Single(query);
            return Json(new { shopLocation = (string?)null, paymentMethodId = (Guid?)null, taxInclusionMode = (string?)null, taxRoundingMode = (string?)null });
        });
        await f.Api.ListReceiptsAsync(Ledger, new("all", q: "", cursor: ""));
        await f.Api.GetReceiptSuggestionsAsync(Ledger, new(ReceiptSuggestionKind.ShopLocation, " すーぱー ", q: text));
        await f.Api.GetReceiptAutofillAsync(Ledger, new(text)); Assert.Equal(3, f.Requests.Count);
    }

    [Fact]
    public async Task ListSearchDoesNotInheritSuggestionLengthLimit()
    {
        var text = new string('あ', 1001);
        using var f = new Fixture(request => { Assert.Equal(text, Query(request)["q"]); return Json(Page([])); });
        await f.Api.ListReceiptsAsync(Ledger, new("0001-01", q: text)); Assert.Single(f.Requests);
    }

    [Fact]
    public async Task HundredLongestUtf16SuggestionsFitExistingBoundAndKeepOrder()
    {
        var values = Enumerable.Range(0, 100).Select(i => i.ToString("000") + new string('店', 97)).Reverse().ToArray();
        using var f = new Fixture(_ => Json(new { suggestions = values, hasMore = true }));
        var result = await f.Api.GetReceiptSuggestionsAsync(Ledger, new(ReceiptSuggestionKind.ShopName)); Assert.True(result.HasMore); Assert.Equal(values, result.Suggestions);
    }

    [Theory]
    [InlineData("{")] [InlineData("[]")] [InlineData("null")] [InlineData("{\"receipts\":[],\"nextCursor\":null}{}")]
    public async Task MalformedOrNonObjectJsonIsRejectedWithoutRetry(string text)
    {
        using var f = new Fixture(_ => new(HttpStatusCode.OK) { Content = new StringContent(text, Encoding.UTF8, "application/json") });
        await Assert.ThrowsAsync<ApiConnectionException>(() => f.Api.ListReceiptsAsync(Ledger, new("all"))); Assert.Single(f.Requests); Assert.NotNull(f.Store.Current);
    }

    [Theory]
    [InlineData(false, TaxInclusionMode.Inclusive, TaxRoundingMode.Floor)]
    [InlineData(true, TaxInclusionMode.Exclusive, TaxRoundingMode.HalfUp)]
    public async Task AutofillReadsNullableAndPresentPaymentWithoutChoosingAnother(bool payment, TaxInclusionMode mode, TaxRoundingMode rounding)
    {
        using var f = new Fixture(_ => Json(new { shopLocation = " 店舗所在地 ", paymentMethodId = payment ? (Guid?)Payment : null, taxInclusionMode = mode.ToString(), taxRoundingMode = rounding.ToString() }));
        var result = await f.Api.GetReceiptAutofillAsync(Ledger, new("店舗"));
        Assert.Equal(" 店舗所在地 ", result.ShopLocation);
        Assert.Equal(payment ? (Guid?)Payment : null, result.PaymentMethodId); Assert.Equal(mode, result.TaxInclusionMode); Assert.Equal(rounding, result.TaxRoundingMode);
    }

    [Theory]
    [InlineData(int.MinValue)] [InlineData(int.MaxValue)]
    public async Task SignedJsonIntegersAndExactDecimalExtremesAreNotRecalculated(int total)
    {
        var payload = System.Text.Json.JsonSerializer.SerializeToNode(Detail())!;
        var line = payload["groups"]![0]!["details"]![0]!; line["unitPrice"] = int.MinValue; line["discountAmount"] = int.MinValue;
        line["quantity"] = int.MaxValue; line["taxRate"] = "79228162514264337593543950335";
        using var f = new Fixture(request => request.RequestUri!.AbsolutePath.EndsWith("/receipts", StringComparison.Ordinal) ? Json(Page([Summary() with { TotalAmount = total }])) : Json(payload));
        Assert.Equal(total, (await f.Api.ListReceiptsAsync(Ledger, new("all"))).Receipts[0].TotalAmount);
        var result = (await f.Api.GetReceiptAsync(Ledger, Receipt)).Groups[0].Details[0]; Assert.Equal(decimal.MaxValue, result.TaxRate);
        Assert.Equal(int.MinValue, result.UnitPrice); Assert.Equal(int.MinValue, result.DiscountAmount); Assert.Equal(int.MaxValue, result.Quantity);
    }

    [Fact]
    public async Task BodyReadFailureMapsToConnectionFailureWithoutRetry()
    {
        using var f = new Fixture(_ => new(HttpStatusCode.OK) { Content = new StreamContent(new ChunkStream(Encoding.UTF8.GetBytes("{\"receipts\":"), failAfter: 1)) });
        await Assert.ThrowsAsync<ApiConnectionException>(() => f.Api.ListReceiptsAsync(Ledger, new("all"))); Assert.Single(f.Requests); Assert.NotNull(f.Store.Current);
    }

    [Fact]
    public async Task TimeoutIsDistinctFromExplicitCallerCancellation()
    {
        using var f = new Fixture(_ => throw new TaskCanceledException());
        await Assert.ThrowsAsync<ApiConnectionException>(() => f.Api.ListReceiptsAsync(Ledger, new("all"))); Assert.Single(f.Requests); Assert.NotNull(f.Store.Current);
    }
}
