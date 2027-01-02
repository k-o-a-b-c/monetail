using System.Globalization;
using System.Net;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Monetail.Windows.Presentation.Inspections;
using Monetail.WinUI.Views.Balances;
using Monetail.WinUI.Views.Inspections;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    private async Task CheckDataInspection()
    {
        TraceInvocation("data-inspection: start");
        using var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true };
        var master = new ReceiptRecoveryServer(fixture);
        var masters = master.Payments;
        var today = masters.Today;
        var failReceiptDetail = false;
        var receiptDetailFailures = 0;
        var receiptHandler = fixture.ReceiptsHandler!;
        fixture.ReceiptsHandler = (request, token) =>
        {
            if (failReceiptDetail && !request.RequestUri!.AbsolutePath.EndsWith("/receipts", StringComparison.Ordinal))
            {
                receiptDetailFailures++;
                return Task.FromResult(NotFoundProblem());
            }
            return receiptHandler(request, token);
        };
        var reads = new List<(bool Receipt, string? Cursor)>();
        var failNext = true;
        fixture.InspectionsHandler = (request, _) =>
        {
            var uri = request.RequestUri!;
            var receipt = uri.AbsolutePath.EndsWith("/receipts", StringComparison.Ordinal);
            var cursor = TransferQueryValues(uri).GetValueOrDefault("cursor");
            reads.Add((receipt, cursor));
            if (receipt && cursor is not null && failNext)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            if (receipt)
            {
                var rows = Enumerable.Range(cursor is null ? 0 : 100, cursor is null ? 100 : 1).Select(i => new
                {
                    receiptId = i == 0 ? master.Id : Guid.Parse((i + 1).ToString("x32")),
                    transactionAt = DateTime.Today.AddMinutes(-i).ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
                    shopName = "点検店", shopLocation = "所在地", paymentMethodId = masters.ActiveId, totalAmount = 100,
                    memo = "点検メモ", isProvisional = true, ownerPersonId = masters.Mine, ownerName = "父",
                    paymentMethodName = "本日有効", hasUnassignedDetail = i == 0
                }).ToArray();
                return Task.FromResult(PaymentServer.Json(new { rows, nextCursor = cursor is null ? "next" : null }));
            }
            return Task.FromResult(PaymentServer.Json(new
            {
                rows = new[] { new { date = today, paymentMethodId = masters.ActiveId, ownerPersonId = masters.Mine,
                    ownerName = "父", paymentMethodName = "本日有効",
                    balance = long.MaxValue.ToString(CultureInfo.InvariantCulture), estimatedBalance = long.MinValue.ToString(CultureInfo.InvariantCulture) } },
                nextCursor = (string?)null
            }));
        };
        var failBalanceDetail = false;
        var balanceDetailReads = 0;
        fixture.BalancesHandler = (request, _) =>
        {
            if (TransferQueryValues(request.RequestUri!).ContainsKey("date") && request.RequestUri!.AbsolutePath.EndsWith("/balances", StringComparison.Ordinal))
            {
                balanceDetailReads++;
                if (failBalanceDetail)
                    return Task.FromResult(NotFoundProblem());
            }
            return Task.FromResult(
            request.RequestUri!.AbsolutePath.EndsWith("/estimates", StringComparison.Ordinal)
                ? PaymentServer.Json(new { date = today, estimates = new[] {
                    new { paymentMethodId = masters.ActiveId, status = "calculated", amount = (string?)"0" },
                    new { paymentMethodId = masters.OtherActiveId, status = "no_data", amount = (string?)null } } })
                : PaymentServer.Json(new { balances = new[] { BalanceSmokeRow(today, masters.ActiveId) }, nextCursor = (string?)null }));
        };
        var root = await OpenSyntheticWindow(fixture);
        await StartSyntheticAsync();
        var home = Find<RadioButton>(root, "ReceiptAllPeriods");
        home.IsChecked = true;
        await Wait(() => window!.ReceiptHomeReady && window.TransferHomeReady);
        TraceInvocation("data-inspection: opening");
        await InvokeAsync(() => Find<Button>(root, "DataInspectionButton"));
        TraceInvocation("data-inspection: open invoked");
        InspectionPage? Page() => (root.FindName("WorkspaceHost") as Frame)?.Content as InspectionPage;
        ListView List() => Find<ListView>(root, Page()?.ViewModel?.Kind == InspectionKind.Balances ? "BalanceInspectionList" : "InspectionList");
        await Wait(() => Page()?.ViewModel is { IsLoading: false } && List().Items.Count == 100 && List().ContainerFromIndex(0) is ListViewItem);
        TraceInvocation("data-inspection: first page visible");
        Check(reads.SequenceEqual(new[] { (true, (string?)null) }) &&
            List().Items[0] is ReceiptInspectionItem { Reasons: "仮登録・対象人物0人" } &&
            List().Items[1] is ReceiptInspectionItem { Reasons: "仮登録" } &&
            Find<Button>(root, "InspectionMore").Visibility == Visibility.Visible,
            "記録画面から全期間のレシート点検100件を取得し、重複理由を1行に表示。末尾は明示追加方式");
        await InvokeAsync(() => Find<Button>(root, "InspectionMore"));
        await Wait(() => Page()?.ViewModel is { CanRetry: true, IsLoading: false });
        TraceInvocation("data-inspection: continuation failed");
        failNext = false;
        await InvokeAsync(() => Find<Button>(root, "InspectionRetry"));
        await Wait(() => List().Items.Count == 101 && Page()?.ViewModel is { IsLoading: false });
        Check(reads.Count == 3 && reads[1] == (true, "next") && reads[2] == reads[1], "追加取得の失敗は先頭行を保持して同じカーソルだけ再試行");
        List().ScrollIntoView(List().Items[0]);
        await Wait(() => List().ContainerFromIndex(0) is ListViewItem { IsLoaded: true });
        List().SelectedIndex = 0;
        await ActivateReceiptInputWindowAsync();
        await FocusTransferControl((ListViewItem)List().ContainerFromIndex(0));
        failReceiptDetail = true;
        fixture.LedgerPermissionFailure = HttpStatusCode.ServiceUnavailable;
        var receiptPermissionReads = fixture.Requests.Count(p => p == fixture.LedgerDetailsPath);
        await PressReceiptKey(0x0D);
        await Wait(() => Page()?.ViewModel is not null && List().Items.Count == 0 &&
            Find<InfoBar>(root, "InspectionOpenError").IsOpen &&
            Find<Button>(root, "InspectionOpenRetry").Visibility == Visibility.Visible);
        Check(receiptDetailFailures == 1 && fixture.Requests.Count(p => p == fixture.LedgerDetailsPath) == receiptPermissionReads + 1,
            "レシート詳細404の参加再確認失敗では古い一覧を消去して対象取得の再試行を残す");
        TraceInvocation("data-inspection: receipt detail failed");
        failReceiptDetail = false;
        fixture.LedgerPermissionFailure = null;
        await InvokeAsync(() => Find<Button>(root, "InspectionOpenRetry"));
        await Wait(() => ReceiptEditing?.ReceiptId == master.Id && Find<Button>(root, "ReceiptBack").IsLoaded);
        Check(fixture.Requests.Count(p => p == fixture.LedgerDetailsPath) == receiptPermissionReads + 2,
            "レシートの明示再試行で参加確認と詳細取得を行い直す");
        await InvokeAsync(() => Find<Button>(root, "ReceiptBack"));
        await Wait(() => Page()?.ViewModel is { Kind: InspectionKind.Receipts, IsLoading: false } && List().Items.Count == 100);
        Check(master.Details == 1 && reads.Count == 4 && reads[^1] == (true, (string?)null), "レシートの既存編集から戻ると点検を先頭から再取得");
        TraceInvocation("data-inspection: receipt detail returned");
        var selector = Find<SelectorBar>(root, "InspectionSelector");
        selector.SelectedItem = selector.Items[1];
        await Wait(() => Page()?.ViewModel is { Kind: InspectionKind.Balances, IsLoading: false } && List().Items.Count == 1 && List().ContainerFromIndex(0) is ListViewItem);
        Check(List().Items[0] is BalanceInspectionItem item && item.DifferenceText ==
            ((Int128)long.MaxValue - long.MinValue).ToString("+#,0;-#,0;0", CultureInfo.CurrentCulture) &&
            Find<Button>(root, "InspectionMore").Visibility == Visibility.Collapsed,
            "残高差異への切替とInt64を超える正確な差額表示");
        // 参加再確認の失敗で保護対象の行が消去されても、編集対象の再試行は可能。
        failBalanceDetail = true;
        fixture.LedgerPermissionFailure = HttpStatusCode.ServiceUnavailable;
        var permissionReads = fixture.Requests.Count(p => p == fixture.LedgerDetailsPath);
        List().SelectedIndex = 0;
        await DoubleClickRecordRow(root, "BalanceInspectionList");
        await Wait(() => Page()?.ViewModel is not null && List().Items.Count == 0 &&
            Find<InfoBar>(root, "InspectionOpenError").IsOpen &&
            Find<Button>(root, "InspectionOpenRetry").Visibility == Visibility.Visible);
        Check(balanceDetailReads == 1 && fixture.Requests.Count(p => p == fixture.LedgerDetailsPath) == permissionReads + 1,
            "残高詳細404に伴う参加再確認失敗では旧一覧を消去して対象取得の再試行を残す");
        TraceInvocation("data-inspection: balance detail failed");
        failBalanceDetail = false;
        fixture.LedgerPermissionFailure = null;
        await InvokeAsync(() => Find<Button>(root, "InspectionOpenRetry"));
        await Wait(() => (root.FindName("WorkspaceHost") as Frame)?.Content is BalanceEditorPage { ViewModel.OriginalDate: not null });
        Check(balanceDetailReads == 2 && fixture.Requests.Count(p => p == fixture.LedgerDetailsPath) == permissionReads + 2,
            "明示再試行は参加確認と対象取得を行い直し、旧行の金額を採用しない");
        await InvokeAsync(() => Find<Button>(root, "BalanceBack"));
        await Wait(() => Page()?.ViewModel is { Kind: InspectionKind.Balances, IsLoading: false } && List().Items.Count == 1);
        Check(reads[^1] == (false, (string?)null) && reads.Count == 6, "残高差異行から既存登録日編集を開き、戻ると残高差異を再取得");
        TraceInvocation("data-inspection: balance detail returned");
        await InvokeAsync(() => Find<Button>(root, "InspectionBack"));
        await Wait(() => window!.ReceiptHomeReady);
        Check(Find<RadioButton>(root, "ReceiptAllPeriods").IsChecked == true && reads.Count == 6,
            "点検から戻っても記録一覧の検索期間を変更しない");
        await InvokeAsync(() => Find<Button>(root, "DataInspectionButton"));
        await Wait(() => Page()?.ViewModel is { Kind: InspectionKind.Receipts, IsLoading: false } && List().Items.Count == 100);
        var oldPage = Page()!;
        fixture.RejectSession = true;
        var expiredSelector = Find<SelectorBar>(root, "InspectionSelector");
        expiredSelector.SelectedItem = expiredSelector.Items[1];
        await Wait(() => Visible(root, "LoginPage") && oldPage.ViewModel is null);
        Check(oldPage.ViewModel is null, "点検の認証失効で古い行を退避せずページを解放");
        var beforeLogin = reads.Count;
        fixture.RejectSession = false;
        fixture.CompleteLogin = true;
        await InvokeAsync(() => Find<Button>(root, "LoginButton"));
        await Wait(() => Page()?.ViewModel is { Kind: InspectionKind.Balances, IsLoading: false } &&
            List().Items.Count == 1 && List().Items[0] is BalanceInspectionItem);
        Check(!ReferenceEquals(Page(), oldPage) && reads.Skip(beforeLogin).SequenceEqual(new[] { (false, (string?)null) }) &&
            Find<SelectorBar>(root, "InspectionSelector").SelectedItem == Find<SelectorBar>(root, "InspectionSelector").Items[1],
            "同じ本人の再ログイン後はレシートへ戻らず、元の残高差異だけを先頭からGETして表示する");
    }
}
