using System.Globalization;
using System.Net;
using Monetail.Windows.Presentation.Inspections;
using Xunit;

namespace Monetail.Windows.Presentation.Tests;

public sealed class InspectionViewModelTests
{
    private static readonly Guid Owner = Guid.NewGuid(), Method = Guid.NewGuid();

    private static object Receipt(bool provisional = true, bool noPeople = true) => new
    {
        receiptId = Guid.NewGuid(), transactionAt = "2026-12-31T23:59:59", shopName = "店", shopLocation = "所在地",
        paymentMethodId = Method, totalAmount = -10, memo = "メモ", isProvisional = provisional,
        ownerPersonId = Owner, ownerName = "所有者", paymentMethodName = "現金", hasUnassignedDetail = noPeople
    };
    private static object Balance(string actual = "0", string estimate = "25") => new
    {
        date = "2026-12-31", paymentMethodId = Method, ownerPersonId = Owner, ownerName = "所有者",
        paymentMethodName = "現金", balance = actual, estimatedBalance = estimate
    };

    [Fact]
    public async Task OnlyCurrentKindIsLoadedAndRefreshDropsPreviouslyFixedRows()
    {
        var receipts = new[] { Receipt(true, true), Receipt(false, true), Receipt(true, false) };
        var count = 0;
        using var f = new ManagementTestContext(req =>
        {
            count++;
            var data = req.RequestUri!.AbsolutePath.EndsWith("/receipts") ? receipts :
                [Balance("-9223372036854775808", "9223372036854775807")];
            return ManagementTestContext.Json(new { rows = data, nextCursor = (string?)null });
        }, "Viewer", Owner);
        using var model = new InspectionViewModel(f.Context.LedgerId, f.Context.Api);
        await model.RefreshAsync();
        Assert.Equal(new[] { "仮登録・対象人物0人", "対象人物0人", "仮登録" },
            model.Rows.Cast<ReceiptInspectionItem>().Select(r => r.Reasons));
        Assert.All(model.Rows, r => Assert.Equal("現金", r.PaymentName));
        await model.SelectKindAsync(InspectionKind.Balances);
        var row = Assert.IsType<BalanceInspectionItem>(Assert.Single(model.Rows));
        Assert.Equal(((Int128)long.MinValue - long.MaxValue).ToString("N0", CultureInfo.CurrentCulture), row.DifferenceText);
        receipts = [];
        await model.SelectKindAsync(InspectionKind.Receipts);
        Assert.True(model.IsEmpty);
        await model.RefreshAsync();
        Assert.True(model.IsEmpty);
        Assert.Equal(4, count);
        Assert.Equal(0, f.PermissionReads);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task RetryFromFirstOnlyWhenOriginalRowsDiscarded(HttpStatusCode status)
    {
        var pages = new List<string>();
        var rows = Enumerable.Range(0, 100).Select(_ => Receipt()).ToArray();
        using var f = new ManagementTestContext(req =>
        {
            pages.Add(req.RequestUri!.Query);
            if (pages.Count == 2)
                return status == HttpStatusCode.ServiceUnavailable ? ManagementTestContext.StoreUnavailable() :
                    ManagementTestContext.IndividualFailure(status);
            return ManagementTestContext.Json(new { rows, nextCursor = "next" });
        });
        var api = f.Context.Api;
        using var model = new InspectionViewModel(f.Context.LedgerId, api);
        api.MastersChanged += (_, _, _) => model.MastersChanged();
        await model.RefreshAsync();
        Assert.Equal(100, model.Rows.Count);
        Assert.Equal("（所有者）現金", model.Rows[0].PaymentName);
        Assert.True(model.CanContinue);
        await model.ObserveViewportAsync(99, true, true);
        Assert.Single(pages);
        await model.ContinueAsync();
        Assert.True(model.CanRetry);
        var discard = status != HttpStatusCode.ServiceUnavailable;
        Assert.Equal(discard ? 0 : 100, model.Rows.Count);
        // 模擬サーバーは再試行にも同じカーソルを返す。継続なら応答異常、一からなら成功。
        await model.RetryAsync();
        Assert.Equal(new[] { "", "?cursor=next", discard ? "" : "?cursor=next" }, pages);
        Assert.Equal(discard ? 1 : 0, f.PermissionReads);
    }
}
