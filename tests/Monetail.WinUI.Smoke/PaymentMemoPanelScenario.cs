using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Monetail.Windows.Presentation.PaymentMemos;
using Monetail.WinUI.Views.PaymentMemos;
using Monetail.WinUI.Views.Workspace;
using Windows.System;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    private async Task CheckPaymentMemoPanel()
    {
        using var fixture = new SyntheticConnection(saved: true, defaultPanelLayout: true) { HasPreviousLedger = true };
        var masters = new PaymentServer();
        fixture.UsePaymentPermissions(masters);
        fixture.PaymentsHandler = masters.HandleAsync;
        fixture.PeopleHandler = (_, _) => Task.FromResult(PaymentServer.Json(masters.People()));
        fixture.CategoriesHandler = new CategoryServer().HandleAsync;
        var reads = 0;
        var writes = new List<string>();
        var estimateReads = 0;
        var balanceWrites = 0;
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string? saved = null;
        fixture.PaymentMemosHandler = async (request, token) =>
        {
            if (request.Method == HttpMethod.Get) ++reads;
            else
            {
                var body = await WriteRequestCapture.ReadReplayBodyAsync(request, token);
                writes.Add(body);
                using var json = JsonDocument.Parse(body);
                var change = json.RootElement.GetProperty("paymentMemos").EnumerateArray().Single();
                if (change.GetProperty("paymentMethodId").GetGuid() != masters.ActiveId ||
                    change.GetProperty("checkDate").GetDateTime().Date != DateTime.Today)
                    throw new InvalidOperationException("今日を適用した行だけを送信する必要があります。");
                saved = change.GetProperty("memo").GetString();
                await released.Task.WaitAsync(token);
            }
            return PaymentServer.Json(new { paymentMemos = saved is null ? Array.Empty<object>() :
                new object[] { new { paymentMethodId = masters.ActiveId, checkDate = masters.Today, memo = saved, revision = Guid.NewGuid() } } });
        };
        fixture.BalancesHandler = (request, _) =>
        {
            if (request.Method == HttpMethod.Patch)
            {
                ++balanceWrites;
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NoContent));
            }
            if (!request.RequestUri!.AbsolutePath.EndsWith("/estimates", StringComparison.Ordinal))
                return Task.FromResult(PaymentServer.Json(new { balances = balanceWrites == 0 ? Array.Empty<object>() :
                    new[] { BalanceSmokeRow(masters.Today, masters.ActiveId) }, nextCursor = (string?)null }));
            ++estimateReads;
            return Task.FromResult(PaymentServer.Json(new { date = masters.Today, estimates = new[] {
                new { paymentMethodId = masters.ActiveId, status = "calculated", amount = "0" },
                new { paymentMethodId = masters.OtherActiveId, status = "calculated", amount = "1234" }
            } }));
        };
        var root = await OpenSyntheticWindow(fixture);
        await StartSyntheticAsync();
        var panel = (PaymentMemoPanel)root.FindName("MemoPanel");
        T Part<T>(string name) where T : FrameworkElement => (T)panel.FindName(name);
        var list = Part<ListView>("MemoRows");
        await Wait(() => panel.ViewModel is { Rows.Count: 2, EstimatesLoading: false } &&
            list.ContainerFromIndex(1) is not null && (list.Items[0] as PaymentMemoPanelRow)?.EstimateText == "0");
        var vm = panel.ViewModel!;
        T First<T>(string field) where T : Control =>
            All(list.ContainerFromIndex(0)).OfType<T>().Single(c => AutomationProperties.GetAutomationId(c) == field);
        var boundary = Part<Control>("MemoBoundary");
        var today = First<Button>("MemoToday");
        var memo = First<TextBox>("PaymentMemoText");
        var save = Part<Button>("MemoSave");
        Check(panel.Visibility == Visibility.Visible && list.ItemsPanelRoot is ItemsStackPanel &&
            list.Header is Grid { ColumnDefinitions.Count: 5 } && vm.Rows[0].PaymentMethodId == masters.ActiveId &&
            vm.Rows[1].EstimateText == "1,234" && vm.Rows[0].IsUnchecked && !save.IsEnabled && reads == 1 && estimateReads == 1,
            "設定のないWindowでは記録ホーム右に5列の標準パネルを展開し、本人を先頭にメモと本日推算を各1回取得");
        await ActivateReceiptInputWindowAsync();
        await FocusTransferControl(boundary);
        var width = panel.ActualWidth;
        var layout = new HomeLayoutSettings(fixture.LayoutDirectory);
        await PressReceiptKey(0x25);
        await Wait(() => Math.Abs(panel.ActualWidth - width - 8) <= 1 && Math.Abs(layout.MemoWidth - panel.ActualWidth) <= 1);
        Check(boundary.IsTabStop && !BoundaryRange(boundary).IsReadOnly, "標準RangeValueと左矢印で右領域を8 DIP広げ、実幅を保存");

        var row = list.ContainerFromIndex(0);
        bool ShowsIcon(string name) => All(row).OfType<FontIcon>().Any(icon =>
            icon.Visibility == Visibility.Visible && AutomationProperties.GetName(icon) == name);
        Check(ShowsIcon("本日未確認") && !ShowsIcon("未保存の変更"),
            "未編集の行でも確認日が空なら背景色だけでなく、未保存とは別の名前付きアイコンで示す");

        // 全5列を収められない幅で、右端の実入力までパネル内だけを横スクロールできる。
        var scroll = All(list).OfType<ScrollViewer>().First();
        var filters = Find<ScrollViewer>(root, "RecordFilterScroller");
        var filterOffset = filters.HorizontalOffset;
        double MemoLeft() => memo.TransformToVisual(scroll).TransformPoint(default).X;
        await Wait(() => scroll.ScrollableWidth > 0 && memo.ActualWidth > 0);
        scroll.ChangeView(0, null, null, true);
        await Wait(() => scroll.HorizontalOffset == 0 && MemoLeft() + memo.ActualWidth > scroll.ViewportWidth);
        scroll.ChangeView(scroll.ScrollableWidth, null, null, true);
        await Wait(() => scroll.HorizontalOffset > 0 && MemoLeft() >= -1 &&
            MemoLeft() + memo.ActualWidth <= scroll.ViewportWidth + 1);
        Check(filters.HorizontalOffset == filterOffset && memo.IsEnabled && memo.IsTabStop &&
            AutomationProperties.GetName(memo) == $"{vm.Rows[0].PaymentName}：メモ",
            "パネル内の横スクロールで5列目のメモを全幅表示し、共通検索の位置を変えない");

        await FocusTransferControl(today);
        await PressReceiptKey(0x0D);
        await Wait(() => vm.Rows[0].IsDirty && !vm.Rows[0].IsUnchecked && save.IsEnabled);
        Check(!ShowsIcon("本日未確認") && ShowsIcon("未保存の変更"),
            "今日を選ぶと未確認のアイコンが消え、保存前の変更を別の名前付きアイコンで示す");
        await FocusTransferControl(memo);
        memo.Text = "未保存のメモ";
        await Wait(() => vm.Rows[0].Memo == memo.Text);
        await InvokeAsync(() => Part<Button>("MemoCollapse"));
        await Wait(() => Part<Button>("MemoExpand").Visibility == Visibility.Visible);
        await InvokeAsync(() => Part<Button>("MemoExpand"));
        await Wait(() => Part<Grid>("ExpandedPanel").Visibility == Visibility.Visible);
        Check(vm.IsDirty && reads == 1 && writes.Count == 0, "今日の通常Enterは確認日だけを更新。未保存の折りたたみ・再展開でメモGETせず入力保持");

        foreach (var (open, back) in new[] { ("NewReceiptButton", "ReceiptBack"), ("TransferRegisterPlaceholder", "TransferBack"), ("BalanceRegister", "BalanceBack") })
        {
            await InvokeAsync(() => Find<Button>(root, open));
            await Wait(() => (root.FindName("WorkspaceHost") as Frame)?.Content is FrameworkElement page &&
                page.FindName(back) is Button { ActualWidth: > 0, IsEnabled: true });
            Check(ReferenceEquals(vm, panel.ViewModel) && panel.Visibility == Visibility.Visible &&
                vm.Rows[0].Memo == "未保存のメモ" && reads == 1, $"{back}の専用入力でも同じ支払メモを維持し再取得しない");
            if (open == "BalanceRegister") break;
            await InvokeAsync(() => Find<Button>(root, back));
            await Wait(() => Visible(root, "HomePage"));
        }

        var balanceRows = Find<ListView>(root, "BalanceRows");
        await Wait(() => balanceRows.ContainerFromIndex(0) is not null);
        var left = All(balanceRows.ContainerFromIndex(0)).OfType<TextBox>()
            .Single(c => AutomationProperties.GetAutomationId(c) == "BalanceAmount");
        left.Text = "900";
        await Wait(() => Find<Button>(root, "BalanceSave").IsEnabled);
        await FocusTransferControl(First<Button>("MemoToday"));
        await PressReceiptKey(0x0D, 0x11);
        await Wait(() => writes.Count == 1 && vm.IsBusy && !save.IsEnabled);
        Check(Find<Button>(root, "BalanceSave").IsEnabled && left.Text == "900",
            "行の今日ボタンでCtrl＋EnterはパネルだけのPATCH。左の残高入力と登録は停止しない");
        var keyUp = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        KeyEventHandler observed = (_, args) => { if (args.Key == VirtualKey.Enter) keyUp.TrySetResult(); };
        panel.AddHandler(UIElement.KeyUpEvent, observed, true);
        try
        {
            await FocusTransferControl(boundary);
            await PressReceiptKey(0x0D, 0x11);
            await Wait(() => keyUp.Task.IsCompleted);
        }
        finally
        {
            panel.RemoveHandler(UIElement.KeyUpEvent, observed);
            released.TrySetResult();
        }
        await Wait(() => !vm.IsBusy && !vm.IsDirty && vm.Rows[0].Memo == saved);
        Check(writes.Count == 1 && reads == 1 && !save.IsEnabled && left.Text == "900" && Find<Button>(root, "BalanceSave").IsEnabled,
            "送信中のCtrl＋Enterは予約せず、PATCH成功全件を採用してメモGETしない。左の未保存内容も維持");
        // 二つとも未保存のとき、左を確定した後の右の取消は左を巻き戻さない。
        await Wait(() => list.ContainerFromIndex(0) is not null);
        First<TextBox>("PaymentMemoText").Text = "次の確認";
        await Wait(() => vm.IsDirty);
        await InvokeAsync(() => Find<Button>(root, "SettingsButton"));
        await Wait(() => DialogInputReady(EditorDialog(root, "BalanceConfirmationDialog")));
        Button Choose(ContentDialog dialog, string label) =>
            All(dialog).OfType<Button>().Single(b => b.IsLoaded && Equals(b.Content, label));
        await InvokeAsync(() => Choose(EditorDialog(root, "BalanceConfirmationDialog")!, "保存して移動"));
        ContentDialog? MemoDialog() => observedDialogs.FirstOrDefault(pair => pair.Value.Open &&
            pair.Key.Name == "MemoLeaveDialog" && ReferenceEquals(pair.Key.XamlRoot, root.XamlRoot)).Key;
        await Wait(() => Visible(root, "HomePage") && DialogInputReady(MemoDialog()));
        await InvokeAsync(() => Choose(MemoDialog()!, "編集に戻る"));
        await Wait(() => MemoDialog() is null);
        Check(Visible(root, "HomePage") && balanceWrites == 1 && vm.Rows[0].Memo == "次の確認" &&
            vm.IsDirty && writes.Count == 1, "記録外移動の左保存成功→右の取消はホームに留まり、左の保存を取り消さず右の入力を保持");
        await InvokeAsync(() => Find<Button>(root, "AnalyticsButton"));
        await Wait(() => DialogInputReady(MemoDialog()));
        await InvokeAsync(() => Choose(MemoDialog()!, "編集に戻る"));
        await Wait(() => MemoDialog() is null);
        Check(Visible(root, "HomePage") && vm.IsDirty && vm.Rows[0].Memo == "次の確認" &&
            !fixture.Requests.Any(path => path.EndsWith("/reports/cash-flow", StringComparison.Ordinal)),
            "集計への移動も未保存支払メモの確認を経由し、取消なら集計を取得しない");
        First<TextBox>("PaymentMemoText").Text = saved;
        await Wait(() => !vm.IsDirty);
        await InvokeAsync(() => Part<Button>("MemoCollapse"));
        await Wait(() => !layout.MemoExpanded);
        Check(layout.MemoWidth > width && Part<Button>("MemoExpand").Visibility == Visibility.Visible,
            "調整した幅と折りたたみ状態の両方を再起動用設定へ保存");
    }

    private async Task CheckPaymentMemoAuthentication()
    {
        using var fixture = new SyntheticConnection(saved: true, defaultPanelLayout: true) { HasPreviousLedger = true };
        var masters = new PaymentServer();
        fixture.UsePaymentPermissions(masters);
        fixture.PeopleHandler = (_, _) => Task.FromResult(PaymentServer.Json(masters.People()));
        fixture.PaymentsHandler = masters.HandleAsync;
        fixture.CategoriesHandler = new CategoryServer().HandleAsync;
        var reads = 0;
        var writes = 0;
        var estimates = 0;
        var expire = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.PaymentMemosHandler = (request, _) =>
        {
            if (request.Method == HttpMethod.Get) ++reads;
            else ++writes;
            return Task.FromResult(PaymentServer.Json(new { paymentMemos = Array.Empty<object>() }));
        };
        fixture.BalancesHandler = async (request, token) =>
        {
            if (!request.RequestUri!.AbsolutePath.EndsWith("/estimates", StringComparison.Ordinal))
                return PaymentServer.Json(new { balances = Array.Empty<object>(), nextCursor = (string?)null });
            if (++estimates == 2)
            {
                await expire.Task.WaitAsync(token);
                fixture.RejectAuthentication = true;
                return new HttpResponseMessage(System.Net.HttpStatusCode.Unauthorized);
            }
            return PaymentServer.Json(new { date = masters.Today, estimates = new[] {
                new { paymentMethodId = masters.ActiveId, status = "no_data", amount = (string?)null },
                new { paymentMethodId = masters.OtherActiveId, status = "no_data", amount = (string?)null }
            } });
        };
        var root = await OpenSyntheticWindow(fixture);
        await StartSyntheticAsync();
        var panel = (PaymentMemoPanel)root.FindName("MemoPanel");
        var list = (ListView)panel.FindName("MemoRows");
        await Wait(() => estimates == 1 && panel.ViewModel is { EstimatesLoading: false, MemosLoading: false, EstimateError: null, Rows.Count: 2 });
        await InvokeAsync(() => Find<Button>(root, "NewReceiptButton"));
        await Wait(() => ReceiptEditing is not null && reads == 1 && estimates == 1 && panel.ViewModel?.Rows.Count == 2 &&
            panel.ViewModel.Rows[0].CanEdit && list.ContainerFromIndex(0) is not null);
        var editor = ReceiptEditing!;
        var vm = panel.ViewModel!;
        var left = Find<TextBox>(root, "ReceiptMemo");
        left.Text = "左側の下書き";
        TextBox Right() => All(list.ContainerFromIndex(0)).OfType<TextBox>().Single(c =>
            AutomationProperties.GetAutomationId(c) == "PaymentMemoText");
        await ActivateReceiptInputWindowAsync();
        await FocusTransferControl(Right());
        Right().Text = "confirm later";
        await Wait(() => vm.Rows[0].Memo == "confirm later" && vm.CanSave);
        // 先行するレシート編集用マスタGETは完了済み。未保存の再展開では推算だけを取得する。
        await InvokeAsync(() => (Button)panel.FindName("MemoCollapse"));
        await InvokeAsync(() => (Button)panel.FindName("MemoExpand"));
        await Wait(() => estimates == 2 && vm.EstimatesLoading && list.ContainerFromIndex(0) is not null);
        await FocusTransferControl(Right());
        Right().Select(2, 4);
        expire.SetResult();
        await Wait(() => Visible(root, "LoginPage") && vm.AwaitingLogin);
        Check(vm.Rows[0].Memo == "confirm later" && ReferenceEquals(editor, ReceiptEditing) && writes == 0,
            "右パネルの本日推算401は左右の入力を両方退避し、メモを保存しない");
        await CompleteReceiptLogin(fixture, root);
        await Wait(() => panel.Visibility == Visibility.Visible && !vm.AwaitingLogin && vm.CanSave &&
            estimates == 3 && !vm.EstimatesLoading && vm.EstimateError is null &&
            list.ContainerFromIndex(0) is not null && ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), Right()) &&
            Right().SelectionStart == 2 && Right().SelectionLength == 4);
        Check(ReferenceEquals(vm, panel.ViewModel) && ReferenceEquals(editor, ReceiptEditing) &&
            Find<TextBox>(root, "ReceiptMemo").Text == "左側の下書き" && Right().Text == "confirm later" && reads == 1 && writes == 0,
            "同一本人復帰で未完了の本日推算だけを再開し、左の下書きと右の選択・フォーカス・版を維持");
    }
}
