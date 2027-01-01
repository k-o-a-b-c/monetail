using System.Reflection;
using System.Text.Json;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Monetail.WinUI.Views.Workspace;
using Monetail.Windows.Client.Transport;
using Windows.Graphics;
using Windows.UI.ViewManagement;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    private async Task CheckRecordHomeLayout()
    {
        using var first = new SyntheticConnection(saved: true) { HasPreviousLedger = true };
        using var next = new SyntheticConnection(saved: true) { HasPreviousLedger = true };
        var directory = next.LayoutDirectory;
        var file = Path.Combine(directory, "layout.json");
        var settings = new HomeLayoutSettings(directory);
        settings.SetMemoLayout(360, false);
        settings.SetReportNameWidth(240);
        // 接続・認証は別のWindowで、表示設定だけを同じWindowsユーザーとして復元する。
        var masters = new PaymentServer();
        first.UsePaymentPermissions(masters);
        first.PeopleHandler = (_, _) => Task.FromResult(PaymentServer.Json(masters.People()));
        first.PaymentsHandler = masters.HandleAsync;
        var date = DateOnly.FromDateTime(DateTime.Today).ToDateTime(new TimeOnly(12, 0));
        var receipt = new ReceiptSummaryInfo(Guid.NewGuid(), date, "配置検証店", null, masters.ActiveId, -120, null, false);
        first.ReceiptsHandler = (_, _) => Task.FromResult(PaymentServer.Json(new ReceiptListInfo([receipt], null)));
        var row = new TransferSummaryInfo(Guid.NewGuid(), date, "配置検証", masters.ActiveId, masters.OtherActiveId, 120, null);
        first.TransfersHandler = (_, _) => Task.FromResult(PaymentServer.Json(new TransferListInfo([row], null)));
        var balance = BalanceSmokeRow(DateOnly.FromDateTime(date), masters.ActiveId);
        first.BalancesHandler = (_, _) => Task.FromResult(PaymentServer.Json(new { balances = new[] { balance }, nextCursor = (string?)null }));
        var root = await OpenSyntheticWindow(first, layoutDirectory: directory);
        await StartSyntheticAsync();
        await ResizeLayoutHost(root, 1024, 720);
        var list = Find<ListView>(root, "TransferList");
        await Wait(() => list.Items.Count == 1 && window!.ReceiptHomeReady && window.TransferHomeReady);
        var balances = Find<ListView>(root, "BalanceList");
        balances.SelectedIndex = 0;
        var selectedBalance = balances.SelectedItem;
        list.SelectedIndex = 0;
        var selected = list.SelectedItem;
        const string draft = "未確定の配置検証";
        Find<TextBox>(root, "RecordKeyword").Text = draft;
        var height = Find<Control>(root, "HomeHeightBoundary");
        var width = Find<Control>(root, "HomeWidthBoundary");
        var heightRange = BoundaryRange(height);
        var widthRange = BoundaryRange(width);
        int Reads() => first.Requests.Count(path => path.EndsWith("/receipts", StringComparison.Ordinal) ||
            path.EndsWith("/transfers", StringComparison.Ordinal) || path.EndsWith("/balances", StringComparison.Ordinal));
        var initialReads = Reads();
        (double Top, double Left) Display() => LayoutFractions(root);
        await Wait(() => CloseRatio(Display().Top, 0.6) && CloseRatio(Display().Left, 2d / 3));
        Check(!heightRange.IsReadOnly && !widthRange.IsReadOnly && height.IsTabStop && width.IsTabStop &&
            AutomationProperties.GetAutomationId(height) == height.Name && AutomationProperties.GetAutomationId(width) == width.Name &&
            !string.IsNullOrWhiteSpace(AutomationProperties.GetName(height)) && !string.IsNullOrWhiteSpace(AutomationProperties.GetName(width)),
            "2境界に操作名・Tab移動・変更可能な標準RangeValueを提供する");

        // RangeValueが公開する両端で、列見出しと先頭行が実際のリスト領域内に収まる。
        // 明示設定だけで比率を動かし、後続のドラッグ試験前に初期配置へ戻す。
        foreach (var endpoint in new[] { heightRange.Minimum, heightRange.Maximum })
        {
            heightRange.SetValue(endpoint);
            await Wait(() => CloseRatio(Display().Top, endpoint) &&
                FirstLayoutRowVisible(Find<ListView>(root, "ReceiptList")) && FirstLayoutRowVisible(list) && FirstLayoutRowVisible(balances));
        }
        heightRange.SetValue(.6);
        await Wait(() => CloseRatio(Display().Top, .6));
        Check(true, "上下境界の両端でも3一覧の見出しと実データ先頭行を表示");

        await FocusTransferControl(height);
        await PressReceiptKey(0x09, 0x10);
        await Wait(() => !ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), height));
        await PressReceiptKey(0x09);
        await Wait(() => ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), height));
        var grid = Find<Grid>(root, "RecordContent");
        var before = grid.RowDefinitions[0].ActualHeight;
        await PressReceiptKey(0x28);
        await Wait(() => Math.Abs(grid.RowDefinitions[0].ActualHeight - before - 8) <= 1);
        Check(true, "Tabで戻った上下境界の下矢印1回は上段を8 DIP広げる");
        await FocusTransferControl(width);
        var leftBefore = grid.ColumnDefinitions[0].ActualWidth;
        await PressReceiptKey(0x25);
        await Wait(() => Math.Abs(grid.ColumnDefinitions[0].ActualWidth - leftBefore + 8) <= 1);
        Check(true, "左右境界の左矢印1回は下段左を8 DIP縮める");

        var start = await PositionTransferPointer(root, height, height.ActualWidth / 2, height.ActualHeight / 2);
        var dragStart = grid.RowDefinitions[0].ActualHeight;
        var pressed = false;
        PointerEventHandler press = (_, _) => pressed = true;
        height.AddHandler(UIElement.PointerPressedEvent, press, true);
        try
        {
            SendTransferMouse(0x0002);
            try
            {
                await Wait(() => pressed);
                MoveTransferMouse(start.X, start.Y - (int)Math.Round(32 * root.XamlRoot.RasterizationScale));
                await Wait(() => grid.RowDefinitions[0].ActualHeight < dragStart - 15);
            }
            finally
            {
                SendTransferMouse(0x0004);
            }
        }
        finally
        {
            height.RemoveHandler(UIElement.PointerPressedEvent, press);
        }
        var savedTop = Display().Top;
        // 広いときの左端まで寄せる。狭幅では最小表示幅のためこれより大きい比率が必要。
        widthRange.SetValue(widthRange.Minimum);
        await Wait(() => CloseRatio(Display().Left, widthRange.Minimum));
        var savedLeft = Display().Left;
        await Wait(() => Stored(savedTop, savedLeft));
        bool Stored(double expectedTop, double expectedLeft)
        {
            if (!File.Exists(file))
                return false;
            using var data = JsonDocument.Parse(File.ReadAllBytes(file));
            return data.RootElement.TryGetProperty("homeTopRatio", out var top) &&
                data.RootElement.TryGetProperty("homeBottomLeftRatio", out var left) &&
                CloseRatio(top.GetDouble(), expectedTop) && CloseRatio(left.GetDouble(), expectedLeft);
        }
        await ResizeLayoutHost(root, 720, 630);
        await Wait(() => Display().Left > savedLeft + .015);
        Check(Stored(savedTop, savedLeft) && CloseRatio(Display().Left, widthRange.Minimum),
            "縮小時は実表示だけを最小寸法に収め、保存した比率を変えない");
        await ResizeLayoutHost(root, 1024, 720);
        await Wait(() => CloseRatio(Display().Top, savedTop) && CloseRatio(Display().Left, savedLeft));
        Check(ReferenceEquals(list.SelectedItem, selected) && selected is not null &&
            Reads() == initialReads && Find<TextBox>(root, "RecordKeyword").Text == draft,
            "ドラッグ・支援技術・リサイズ後も一覧選択、下書き、取得回数を維持");

        // OS全体の設定は変えず、実Pageの通知入口へ別スレッドから倍率を渡す。
        var page = Find<RecordHomePage>(root, "HomePage");
        const BindingFlags binding = BindingFlags.Instance | BindingFlags.NonPublic;
        var sourceField = typeof(RecordHomePage).GetField("uiSettings", binding)!;
        var source = (UISettings)sourceField.GetValue(page)!;
        var notify = typeof(RecordHomePage).GetMethod("QueueTextScaleChange", binding)!;
        var presenter = (OverlappedPresenter)window!.AppWindow.Presenter;
        var queue = page.DispatcherQueue;
        var size = window.AppWindow.ClientSize;
        var limits = (H: presenter.PreferredMinimumHeight, W: presenter.PreferredMinimumWidth,
            UpperMin: heightRange.Minimum, LeftMin: widthRange.Minimum);
        var factor = source.TextScaleFactor;
        var larger = factor * 1.10;
        var onUI = false;
        var storedBefore = File.ReadAllBytes(file);
        async Task NotifyScale(Func<double> readScale)
        {
            await Task.Run(() => notify.Invoke(page, new object[] { source, readScale }));
            // 同じDispatcherの通知に後続する印まで待つ（離脱済み通知には画面変更がない）。
            var drained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!queue.TryEnqueue(() => drained.SetResult()))
                throw new InvalidOperationException("テストWindowのUIキューが終了しました。");
            await drained.Task;
        }

        await NotifyScale(() =>
        {
            onUI = queue.HasThreadAccess;
            return larger;
        });
        Check(onUI && heightRange.Minimum > limits.UpperMin && widthRange.Minimum > limits.LeftMin &&
            presenter.PreferredMinimumHeight > limits.H && presenter.PreferredMinimumWidth > limits.W &&
            window.AppWindow.ClientSize.Equals(size), "Window寸法不変の文字倍率通知をUIスレッドで処理し、両境界とWindowの下限を拡大");
        // 戻す側はOSの実倍率を読む本来のイベントハンドラーを通す。
        var actualHandler = typeof(RecordHomePage).GetMethod("TextScaleChanged", binding)!;
        await Task.Run(() => actualHandler.Invoke(page, new object?[] { source, null }));
        await Wait(() => CloseRatio(heightRange.Minimum, limits.UpperMin) && CloseRatio(widthRange.Minimum, limits.LeftMin) &&
            presenter.PreferredMinimumHeight == limits.H && presenter.PreferredMinimumWidth == limits.W &&
            CloseRatio(Display().Top, savedTop) && CloseRatio(Display().Left, savedLeft));
        Check(window.AppWindow.ClientSize.Equals(size) && File.ReadAllBytes(file).SequenceEqual(storedBefore) &&
            ReferenceEquals(list.SelectedItem, selected) && selectedBalance is not null && ReferenceEquals(balances.SelectedItem, selectedBalance) &&
            Find<TextBox>(root, "RecordKeyword").Text == draft &&
            Reads() == initialReads, "元の文字倍率で表示だけを復元し、保存値・選択・下書き・GET回数を維持");

        async Task Reset(bool accept)
        {
            await InvokeAsync(() => Find<Button>(root, "SettingsButton"));
            await Wait(() => Visible(root, "ManagementPage") && Equals(TransferRuntime("busy"), false));
            if (!accept)
            {
                var afterLeave = (presenter.PreferredMinimumWidth, presenter.PreferredMinimumHeight);
                var readAfterLeave = false;
                await NotifyScale(() =>
                {
                    readAfterLeave = true;
                    return larger;
                });
                Check(sourceField.GetValue(page) is null && !readAfterLeave &&
                    (presenter.PreferredMinimumWidth, presenter.PreferredMinimumHeight) == afterLeave &&
                    Reads() == initialReads && File.ReadAllBytes(file).SequenceEqual(storedBefore),
                    "管理への離脱後に届いた旧通知は倍率を読まず、Presenter下限も設定・一覧も更新しない");
            }
            var item = Find<NavigationViewItem>(root, "ResetLayoutNavigation");
            await FocusTransferControl(item);
            await PressReceiptKey(0x0D);
            ContentDialog? dialog = null;
            await Wait(() =>
            {
                dialog = observedDialogs.FirstOrDefault(pair => pair.Value.Open && pair.Key.Name == "LayoutResetDialog" &&
                    ReferenceEquals(pair.Key.XamlRoot, root.XamlRoot)).Key;
                return DialogInputReady(dialog);
            });
            await InvokeAsync(() => LedgerSwitchFooter(dialog!, accept));
            await Wait(() => observedDialogs.TryGetValue(dialog!, out var display) && !display.Open &&
                !Find<ManagementPage>(root, "ManagementPage").HasDialog);
            await InvokeAsync(() => Find<Button>(root, "RecordButton"));
            await Wait(() => Visible(root, "HomePage") && TransferRuntime("homeResume") is null);
        }
        await Reset(false);
        await Wait(() => CloseRatio(Display().Top, savedTop) && CloseRatio(Display().Left, savedLeft));
        Check(Stored(savedTop, savedLeft) && settings.ReportNameWidth == 240 && Find<TextBox>(root, "RecordKeyword").Text == draft &&
            ReferenceEquals(Find<ListView>(root, "TransferList").SelectedItem, selected) && Reads() == initialReads,
            "リセット取消後はページを再生成しても両比率・検索下書き・選択を維持する");

        root = await OpenSyntheticWindow(next);
        await StartSyntheticAsync();
        await ResizeLayoutHost(root, 1024, 720);
        await Wait(() => CloseRatio(Display().Top, savedTop) && CloseRatio(Display().Left, savedLeft));
        Check(true, "新しいWindow・家計簿でも同じWindowsユーザーの保存済み2比率を復元する");
        Find<TextBox>(root, "RecordKeyword").Text = draft;
        // 直前まで実測した1024 DIPでリセット。展開中は一覧の最小寸法が優先される。
        await Reset(true);
        var panel = (FrameworkElement)root.FindName("MemoPanel");
        var collapse = (Button)panel.FindName("MemoCollapse");
        var resetBounds = BoundaryRange(Find<Control>(root, "HomeWidthBoundary"));
        await Wait(() => collapse.IsLoaded && collapse.ActualWidth > 0 &&
            Math.Abs(panel.ActualWidth - HomeLayoutSettings.DefaultMemoWidth) <= 1 &&
            CloseRatio(Display().Top, .6) && CloseRatio(Display().Left, Math.Clamp(2d / 3, resetBounds.Minimum, resetBounds.Maximum)));
        Check(Stored(.6, 2d / 3) && settings.MemoExpanded && settings.MemoWidth == HomeLayoutSettings.DefaultMemoWidth &&
            settings.ReportNameWidth == HomeLayoutSettings.DefaultReportNameWidth &&
            Find<TextBox>(root, "RecordKeyword").Text == draft,
            "管理メニューの標準確認で2比率・パネル幅・開閉・集計名前列幅の5項目が初期値に戻り、検索下書きは消えない");
        await InvokeAsync(() => collapse);
        await Wait(() => CloseRatio(Display().Top, .6) && CloseRatio(Display().Left, 2d / 3));
        Check(Stored(.6, 2d / 3), "パネルを折りたたんで一覧の幅が戻ると、表示にも初期比率がそのまま適用される");
    }

    private static bool FirstLayoutRowVisible(ListView list)
    {
        if (list.Header is not FrameworkElement header || list.ContainerFromIndex(0) is not ListViewItem row ||
            row.ActualHeight <= 0 || header.ActualHeight <= 0 || !header.IsLoaded)
            return false;
        var headerY = header.TransformToVisual(list).TransformPoint(default).Y;
        var rowY = row.TransformToVisual(list).TransformPoint(default).Y;
        return headerY >= -1 && rowY >= headerY + header.ActualHeight - 1 &&
            rowY + row.ActualHeight <= list.ActualHeight + 1;
    }

    private static bool CloseRatio(double actual, double expected) => Math.Abs(actual - expected) < .006;

    private static (double Top, double Left) LayoutFractions(FrameworkElement root)
    {
        var grid = Find<Grid>(root, "RecordContent");
        var top = grid.RowDefinitions[0].ActualHeight;
        var left = grid.ColumnDefinitions[0].ActualWidth;
        return (top / (top + grid.RowDefinitions[2].ActualHeight), left / (left + grid.ColumnDefinitions[2].ActualWidth));
    }

    private static IRangeValueProvider BoundaryRange(Control boundary) =>
        FrameworkElementAutomationPeer.CreatePeerForElement(boundary)?.GetPattern(PatternInterface.RangeValue) as IRangeValueProvider
            ?? throw new InvalidOperationException($"境界のRangeValueがありません：{boundary.Name}");

    private async Task ResizeLayoutHost(FrameworkElement root, int width, int height)
    {
        var scale = root.XamlRoot.RasterizationScale;
        window!.AppWindow.ResizeClient(new SizeInt32((int)Math.Round(width * scale), (int)Math.Round(height * scale)));
        await Wait(() => Math.Abs(root.ActualWidth - width) < 2 && Math.Abs(root.ActualHeight - height) < 2);
        root.UpdateLayout();
    }
}
