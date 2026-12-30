using System.Net;
using Monetail.Domain.Ledgers;
using Monetail.Domain.Receipts;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Receipts;
using Xunit;

namespace Monetail.Windows.Presentation.Tests;

public sealed partial class RecordEditorLifecycleTests
{
    private static HttpResponseMessage Autofilled(Guid? method, string? location = "所在地") => Fixture.Json(new
    {
        paymentMethodId = method, shopLocation = location, taxInclusionMode = "Exclusive", taxRoundingMode = "HalfUp"
    });
    private static HttpResponseMessage Suggested(params string[] names) => Fixture.Json(new { suggestions = names, hasMore = false });

    [Fact]
    public async Task ReceiptHistoryUsesCommittedShopAndCurrentCategoryWithoutSortingOrChangingTheEditor()
    {
        using var f = new Fixture();
        var model = await ReceiptEditorViewModel.OpenAsync(f.Context, null, default);
        var calls = new List<Uri>();
        f.DelayHistory = r =>
        {
            calls.Add(r.RequestUri!);
            return Task.FromResult(r.RequestUri!.AbsolutePath.EndsWith("/autofill") ? Autofilled(f.From) : Suggested("二番", "一番"));
        };
        Assert.Empty(await model.SearchHistoryAsync(ReceiptSuggestionKind.ShopLocation, "", default));
        Assert.Empty(await model.SearchHistoryAsync(ReceiptSuggestionKind.ItemName, "", default));
        Assert.Empty(calls);
        var input = "  " + new string('語', 102);
        Assert.Equal(new[] { "二番", "一番" }, await model.SearchHistoryAsync(ReceiptSuggestionKind.ShopName, input, default));
        Assert.Contains("q=" + Uri.EscapeDataString(input), Assert.Single(calls).Query);
        Assert.Equal(new[] { "二番", "一番" }, await model.SearchHistoryAsync(ReceiptSuggestionKind.ShopName, input, default));
        Assert.Single(calls);
        Assert.False(model.Editor.NeedsLeaveConfirmation);
        await model.ConfirmShopAsync(" 店 ", true, default);
        Assert.Equal("店", model.Editor.Header.ShopName);
        Assert.Equal("所在地", model.Editor.Header.ShopLocation);
        Assert.Equal(f.From, model.Editor.Header.PaymentMethodId);
        Assert.Equal(TaxInclusionMode.Exclusive, model.Editor.Header.TaxInclusionMode);
        Assert.Equal(TaxRoundingMode.HalfUp, model.Editor.Header.TaxRoundingMode);
        Assert.Empty(await model.SearchHistoryAsync(ReceiptSuggestionKind.ItemName, "", default));
        model.Editor.AddCategory(f.Category);
        model.LoadDetailInput();
        var draft = model.DetailInput;
        await model.SearchHistoryAsync(ReceiptSuggestionKind.ItemName, "品", default);
        var query = Uri.UnescapeDataString(calls[^1].Query);
        Assert.Contains("shopName=店", query);
        Assert.Contains($"categoryId={f.Category:D}", query);
        Assert.Same(draft, model.DetailInput);
        Assert.Empty(model.Editor.SelectedGroup!.Details);
        Assert.Empty(f.Writes);
    }

    [Fact]
    public async Task ReceiptAutofillProtectsManualValuesAndRechecksDateAtApplicationWithoutAnotherGet()
    {
        using var f = new Fixture();
        var method = f.From;
        var end = new DateOnly(2026, 5, 4);
        f.ReceiptRead = path => path.EndsWith("/payment-methods") ? Fixture.Json(new PaymentMethodsInfo(
            [new(method, f.Person, "本人", null, end, Guid.NewGuid())], [new(f.Person, Guid.NewGuid())])) : null;
        var model = await ReceiptEditorViewModel.OpenAsync(f.Context, null, default);
        model.UpdateHeader("2026/05/04", "00:00:00", "", "", "", null, TaxInclusionMode.Inclusive, TaxRoundingMode.Floor, "", null, false);
        var gate = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        f.DelayHistory = _ => { calls++; return gate.Task; };
        var work = model.ConfirmShopAsync("店舗", true, default);
        await model.ConfirmShopAsync("店舗", true, default);
        model.ParentInput.SelectTaxRounding(TaxRoundingMode.Floor);
        model.MarkLocationManual();
        model.UpdateHeader("2026/05/05", "00:00:00", "店舗", "手入力", "", null, TaxInclusionMode.Inclusive, TaxRoundingMode.Floor, "", null, false);
        gate.SetResult(Autofilled(method));
        await work;
        Assert.Equal(1, calls);
        Assert.Equal("手入力", model.Editor.Header.ShopLocation);
        Assert.Equal(TaxRoundingMode.Floor, model.Editor.Header.TaxRoundingMode);
        Assert.Equal(TaxInclusionMode.Exclusive, model.Editor.Header.TaxInclusionMode);
        Assert.Null(model.Editor.Header.PaymentMethodId);
        await model.ConfirmShopAsync("店舗", true, default);
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReceiptAutofillRetriesOnlyFailedExplicitShopAndPreservesManualLocation(bool erase)
    {
        using var f = new Fixture();
        var model = await ReceiptEditorViewModel.OpenAsync(f.Context, null, default);
        var calls = 0;
        f.DelayHistory = _ => Task.FromResult(++calls == 1 ? new HttpResponseMessage(HttpStatusCode.TooManyRequests) : Autofilled(f.From));
        await model.ConfirmShopAsync("店", false, default);
        Assert.Contains("回数", model.AutofillError);
        model.MarkLocationManual();
        model.Editor.Header.ShopLocation = erase ? null : "手動所在地";
        model.SelectPayment(f.To);
        await model.ConfirmShopAsync("店", false, default);
        Assert.Equal(1, calls);
        await model.ConfirmShopAsync("店", true, default);
        Assert.Equal(2, calls);
        Assert.Null(model.AutofillError);
        Assert.Equal(erase ? null : "手動所在地", model.Editor.Header.ShopLocation);
        Assert.Equal(f.To, model.Editor.Header.PaymentMethodId);
        // 別店の確定は手動所在地をクリアするが、手動支払方法を保護する。
        model.ConfirmShopForSave("次店");
        Assert.Null(model.Editor.Header.ShopLocation);
        Assert.Equal(f.To, model.Editor.Header.PaymentMethodId);
        Assert.Equal(TaxInclusionMode.Inclusive, model.Editor.Header.TaxInclusionMode);
        Assert.Equal(2, calls);
    }

    [Theory]
    [InlineData("edit")]
    [InlineData("account")]
    [InlineData("close")]
    [InlineData("save")]
    public async Task PendingStoreAutofillNeverOverwritesNewerInputsAfterInvalidation(string reason)
    {
        using var f = new Fixture();
        var model = await ReceiptEditorViewModel.OpenAsync(f.Context, null, default);
        var gate = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        f.DelayHistory = _ => gate.Task;
        var work = model.ConfirmShopAsync("前店", true, default);
        if (reason == "edit")
            model.ShopTextEdited();
        if (reason == "account")
        {
            f.Context.Api.Masters.ConfirmPermissions(f.Context.Api.Masters.Capture(), f.Context.LedgerId, new(LedgerRole.Admin, f.OtherPerson), default);
            model.RefreshPermissions(f.Context.Api.CachedPayments(f.Context.LedgerId));
        }
        if (reason == "close")
            model.Discard();
        if (reason == "save")
            model.ConfirmShopForSave("次店");
        gate.SetResult(Autofilled(f.From, "古い値"));
        await work;
        Assert.Null(model.Editor.Header.ShopLocation);
        Assert.Null(model.Editor.Header.PaymentMethodId);
        Assert.Equal(TaxInclusionMode.Inclusive, model.Editor.Header.TaxInclusionMode);
        Assert.Empty(f.Writes);
    }

    [Fact]
    public async Task DismissedSuggestionCannotRepopulateDropdownOrCache()
    {
        using var f = new Fixture();
        var model = await ReceiptEditorViewModel.OpenAsync(f.Context, null, default);
        var gate = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        f.DelayHistory = _ => gate.Task;
        var original = model.SearchHistoryAsync(ReceiptSuggestionKind.ShopName, "", default);
        model.CloseSuggestions();
        gate.SetResult(Suggested("古い結果"));
        Assert.Empty(await original);
        f.DelayHistory = _ => Task.FromResult(Suggested("現行結果"));
        Assert.Equal(new[] { "現行結果" }, await model.SearchHistoryAsync(ReceiptSuggestionKind.ShopName, "", default));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReceiptHistoryDenialFinishesPermissionCheckEvenAfterFocusCancelsSuggestion(bool stillMember)
    {
        using var f = new Fixture();
        var model = await ReceiptEditorViewModel.OpenAsync(f.Context, null, default);
        f.ReceiptRead = path => path.EndsWith("/suggestions") ? ManagementTestContext.IndividualFailure(HttpStatusCode.NotFound) : null;
        f.PermissionStatus = stillMember ? HttpStatusCode.OK : HttpStatusCode.NotFound;
        using var focus = new CancellationTokenSource();
        var lost = 0;
        model.HistoryMembershipLost += () => { lost++; return Task.CompletedTask; };
        model.PropertyChanged += (_, a) =>
        {
            if (a.PropertyName == nameof(model.IsReadOnly) && model.IsReadOnly)
                focus.Cancel();
        };
        Assert.Empty(await model.SearchHistoryAsync(ReceiptSuggestionKind.ShopName, "", focus.Token));
        Assert.True(focus.IsCancellationRequested);
        Assert.Equal(1, f.PermissionReads);
        Assert.Equal(stillMember ? 0 : 1, lost);
        Assert.False(model.IsMissing);
        Assert.Equal(!stillMember, model.IsReadOnly);
        Assert.Empty(f.Writes);
    }

    [Fact]
    public async Task FailedHistoryPermissionCheckRetriesOnlyLedgerAndNeverSendsWriteOrRepeatsAutofill()
    {
        using var f = new Fixture();
        var model = await ReceiptEditorViewModel.OpenAsync(f.Context, null, default);
        f.ReceiptRead = path => path.EndsWith("/autofill") ? ManagementTestContext.IndividualFailure(HttpStatusCode.NotFound) : null;
        f.PermissionStatus = HttpStatusCode.ServiceUnavailable;
        var before = f.Reads.Count;
        await model.ConfirmShopAsync("保持する店", true, default);
        Assert.True(model.IsReadOnly);
        Assert.True(model.ShowRetryMasters);
        Assert.Equal("保持する店", model.Editor.Header.ShopName);
        Assert.False(model.IsMissing);
        f.PermissionStatus = HttpStatusCode.OK;
        Assert.True(await model.LoadRecoveryMastersAsync(default));
        Assert.False(model.IsReadOnly);
        Assert.Equal(2, f.PermissionReads);
        Assert.Equal(before + 1, f.Reads.Count);
        Assert.Empty(f.Writes);
    }

    [Fact]
    public async Task FailedShopAuthenticationPreservesEditorAndNoAutomaticRetry()
    {
        using var f = new Fixture();
        var model = await ReceiptEditorViewModel.OpenAsync(f.Context, null, default);
        model.AuthenticationRequired += model.SuspendForAuthentication;
        f.ReceiptRead = path => path.EndsWith("/autofill") ? new(HttpStatusCode.Unauthorized) : null;
        await model.ConfirmShopAsync("保持", true, default);
        Assert.True(model.AwaitingLogin);
        Assert.Equal("保持", model.Editor.Header.ShopName);
        Assert.Empty(f.Writes);
    }
}
