using System.ComponentModel;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Monetail.WinUI.Views.Transfers;
using Monetail.Windows.Client.Transport;
using Windows.Foundation;
using Windows.Graphics;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    private async Task CheckTransferViewportTriggers()
    {
        using var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true };
        var masters = new PaymentServer();
        var reads = new List<int>();
        var monthRows = 0;
        TaskCompletionSource<bool>? pageGate = null;
        fixture.PeopleHandler = (_, _) => Task.FromResult(PaymentServer.Json(masters.People()));
        fixture.UsePaymentPermissions(masters); fixture.PaymentsHandler = masters.HandleAsync;
        fixture.TransfersHandler = async (request, token) =>
        {
            var query = TransferQueryValues(request.RequestUri!);
            var offset = query.TryGetValue("cursor", out var cursor) ? int.Parse(cursor) : 0;
            bool all = query["month"] == "all";
            reads.Add(offset);
            if (pageGate is { } gate)
                await gate.Task.WaitAsync(token);
            return PaymentServer.Json(new TransferListInfo(Enumerable.Range(offset + 1, all ? 100 : monthRows).Select(i => new TransferSummaryInfo(
                Guid.Parse(i.ToString("x32")), new(2026, 11, 10), "行" + i, masters.ActiveId, masters.OtherActiveId, i, null)).ToArray(), all ? (offset + 100).ToString() : null));
        };
        var root = await OpenSyntheticWindow(fixture);
        await StartSyntheticAsync();
        reads.Clear();
        Find<RadioButton>(root, "ReceiptAllPeriods").IsChecked = true;
        await Wait(() => reads.Count == 1 && window!.TransferHomeReady);
        var active = window ?? throw new InvalidOperationException("Windowがありません。");
        var area = DisplayArea.GetFromWindowId(active.AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        active.AppWindow.Move(new PointInt32(area.X, area.Y));
        active.AppWindow.ResizeClient(new SizeInt32(1100, 780));
        var view = Find<TransferListView>(root, "TransfersView");
        var model = view.ViewModel ?? throw new InvalidOperationException("一覧VMがありません。");
        var list = Find<ListView>(root, "TransferList");
        await Wait(() => list.IsLoaded && All(list).OfType<ScrollViewer>().Any());
        var scroll = All(list).OfType<ScrollViewer>().First();
        await Settle();
        Check(reads.SequenceEqual(new[] { 0 }) && list.Items.Count == 100, "通常の表示領域は初回100件だけを取得する");

        // 物理画面より大きい合成レイアウトで、100件でも埋まらない表示領域を再現する。
        view.Height = 20000;
        try
        {
            await Wait(() => model.Rows.Count == 300 && !model.IsLoading && model.CanContinue);
        }
        catch (OperationCanceledException error)
        {
            var suspended = model.GetType().GetField("suspended", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(model);
            throw new InvalidOperationException($"補充後の状態: rows={model.Rows.Count}, reads={string.Join(',', reads)}, fill={model.AutomaticFillCount}, loading={model.IsLoading}, filled={model.ViewportFilled}, view={view.ActualHeight}, list={list.ActualHeight}, viewport={scroll.ViewportHeight}, extent={scroll.ExtentHeight}, scrollable={scroll.ScrollableHeight}, sameScroller={ReferenceEquals(ViewportValue(view, "scroller"), scroll)}, queued={ViewportValue(view, "viewportQueued")}, suspended={suspended}, cursor={model.NextCursor}, finding={model.IsFindingSaved}, failure={model.Failure}", error);
        }
        await Settle();
        Check(reads.SequenceEqual(new[] { 0, 100, 200 }) && model.AutomaticFillCount == 2 && scroll.ScrollableHeight == 0,
            "SizeChangedと行追加でレイアウト確定後に2回補充し、300件で自動取得を停止する");
        await Wait(() => !(bool)ViewportValue(view, "viewportQueued")!);
        Find<TextBox>(root, "RecordKeyword").Text = "未確定の下書き";
        model.CanRegister = false;
        Check(!(bool)ViewportValue(view, "viewportQueued")!, "共通キーワード下書き/CanRegisterの変更だけでは表示範囲の測定を予約しない");
        await Wait(() => !Find<Button>(root, "TransferRegisterPlaceholder").IsEnabled);
        model.CanRegister = true;
        await Wait(() => Find<Button>(root, "TransferRegisterPlaceholder").IsEnabled);
        Check(reads.Count == 3, "登録CommandのCanExecute通知だけで標準Buttonの有効状態が往復し、検索や取得を行わない");

        view.RememberPosition();
        SetViewportValue(view, "scrollIntent", true);
        SetViewportValue(view, "queuedUserScroll", true);
        view.RestorePosition();
        await Wait(() => !(bool)ViewportValue(view, "scrollIntent")! && !(bool)ViewportValue(view, "queuedUserScroll")!);
        view.ObserveViewport();
        await Settle();
        Check(reads.Count == 3 && model.Rows.Count == 300, "表示位置の復元は操作意図を解除し、300件到達後の自動取得を再開しない");
        Check(Find<Button>(root, "TransferContinue").Visibility == Visibility.Visible &&
            ReferenceEquals(Find<Button>(root, "TransferContinue").Command, model.ContinueCommand), "300件到達後の続行ボタンは既存Commandへ接続される");
        await model.ContinueCommand.ExecuteAsync(null);
        await Wait(() => model.Rows.Count == 400 && !model.IsLoading);
        await Settle();
        Check(reads.SequenceEqual(new[] { 0, 100, 200, 300 }) && model.CanContinue, "明示続行だけで次の100件を追加し、領域が空いてもさらに自動取得しない");

        view.Height = 150;
        list.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Visible);
        await Wait(() => scroll.ScrollableHeight > 0 && model.ViewportFilled && !model.CanContinue);
        Check(model.Rows.Count == 400 && reads.Count == 4, "狭い領域へのリサイズで充足状態を再測定し、取得済み行を保持する");
        // 実入力は画面内に十分な高さを確保して行う。合成の巨大/狭小レイアウトを持ち越さない。
        var record = Find<Grid>(root, "RecordContent");
        foreach (var child in record.Children.OfType<FrameworkElement>().Where(child => Grid.GetRow(child) == 1))
            child.Visibility = Visibility.Collapsed;
        record.RowDefinitions[1].Height = new GridLength(0);
        record.RowDefinitions[2].Height = new GridLength(1, GridUnitType.Star);
        view.Height = double.NaN;
        await Wait(() => scroll.ViewportHeight > 150 && scroll.ScrollableHeight > 0);
        async Task NearEnd()
        {
            // 次の操作位置への準備も製品の復元経路を使い、直前のホイール意図を持ち越さない。
            model.ViewPosition = new(scroll.HorizontalOffset, scroll.ScrollableHeight - 30);
            view.RestorePosition();
            await Wait(() => scroll.VerticalOffset >= scroll.ScrollableHeight - 31);
            await Settle();
        }
        async Task FinishPage(int expected)
        {
            await Wait(() => model.IsLoading && reads.Count == expected);
            var gate = pageGate ?? throw new InvalidOperationException("追加ページの待機がありません。");
            pageGate = null;
            gate.SetResult(true);
            await Wait(() => !model.IsLoading && model.Rows.Count == expected * 100);
            await Settle();
            Check(reads.Count == expected && model.Rows.Count == expected * 100, "利用者の末尾方向操作は同一カーソルを一度だけ取得する: " + expected);
        }

        await NearEnd();
        pageGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await PositionTransferPointer(root, scroll, scroll.ActualWidth / 2, scroll.ActualHeight / 2);
        SendTransferMouse(0x0800, unchecked((uint)-120));
        await FinishPage(5);

        pageGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var bar = All(scroll).OfType<ScrollBar>().First(b => b.Orientation == Orientation.Vertical);
        var thumb = All(bar).OfType<Thumb>().Single(t => t.Name == "VerticalThumb");
        // 30 DIP手前では長い一覧のThumb移動量が1物理画素未満になり得る。
        // 末尾を許さず、復元先とスクロールバーの実位置が一致してからドラッグする。
        var targetOffset = Math.Floor(scroll.ScrollableHeight * 0.85);
        double startOffset = -1, dragDelta = 0, pressY = 0, heldDelta = 0;
        uint pointerId = 0;
        var heldMoves = 0;
        ReceiptScreenPoint start = default, end = default;
        var pressed = false;
        var released = false;
        PointerEventHandler press = (_, args) =>
        {
            pointerId = args.Pointer.PointerId;
            pressY = args.GetCurrentPoint(root).Position.Y;
            pressed = true;
        };
        PointerEventHandler move = (_, args) =>
        {
            var point = args.GetCurrentPoint(root);
            if (!pressed || args.Pointer.PointerId != pointerId || !point.Properties.IsLeftButtonPressed)
                return;
            heldMoves++;
            heldDelta = point.Position.Y - pressY;
        };
        PointerEventHandler release = (_, args) => released |= args.Pointer.PointerId == pointerId;
        void Drag(object sender, DragDeltaEventArgs args) => dragDelta += args.VerticalChange;
        thumb.AddHandler(UIElement.PointerPressedEvent, press, true);
        list.AddHandler(UIElement.PointerMovedEvent, move, true);
        list.AddHandler(UIElement.PointerReleasedEvent, release, true);
        thumb.DragDelta += Drag;
        try
        {
            model.ViewPosition = new(scroll.HorizontalOffset, targetOffset);
            view.RestorePosition();
            await Wait(() => Math.Abs(scroll.VerticalOffset - targetOffset) <= 1 &&
                Math.Abs(bar.Value - targetOffset) <= 1 && !model.IsLoading);
            await PositionTransferPointer(root, bar, bar.ActualWidth / 2, bar.ActualHeight / 2);
            await Wait(() => thumb.IsLoaded && thumb.ActualHeight > 0 && thumb.Opacity > 0.9);
            start = await PositionTransferPointer(root, thumb, thumb.ActualWidth / 2, thumb.ActualHeight / 2);
            end = TransferScreenPoint(root, bar, bar.ActualWidth / 2, bar.ActualHeight - 1);
            startOffset = scroll.VerticalOffset;
            if (Math.Abs(startOffset - targetOffset) > 1 || end.Y - start.Y < 10 ||
                reads.Count != 5 || model.NextCursor != "500" || model.IsLoading)
                throw new InvalidOperationException("垂直Thumbの操作前提が成立していません。");
            SendTransferMouse(0x0002);
            try
            {
                await Wait(() => pressed);
                if (reads.Count != 5 || model.IsLoading)
                    throw new InvalidOperationException("ドラッグ移動前に次ページが要求されました。");
                // カーソル位置の書き換えではなく、ボタンを保持したまま一筆で実入力を送る。
                // 中間点のPointerMovedが実際に届いてから終点へ進み、移動開始と追従を区別する。
                MoveTransferMouse(start.X, start.Y + (end.Y - start.Y) / 2);
                await Wait(() => heldDelta > 1);
                var halfway = heldDelta;
                MoveTransferMouse(start.X, end.Y);
                await Wait(() => heldDelta > halfway && dragDelta > 0 && scroll.VerticalOffset > startOffset + 1);
            }
            finally
            {
                SendTransferMouse(0x0004);
            }
            await Wait(() => released && model.IsLoading && reads.Count == 6);
        }
        catch (Exception error) when (error is OperationCanceledException or InvalidOperationException or Win32Exception)
        {
            throw new InvalidOperationException($"垂直Thumb: target={targetOffset}; start={startOffset}; offset={scroll.VerticalOffset}/{scroll.ScrollableHeight}; value={bar.Value}/{bar.Maximum}; point=({start.X},{start.Y})→({start.X},{end.Y}); thumb={thumb.ActualWidth}x{thumb.ActualHeight}; pressed={pressed}; heldMoves={heldMoves}; heldDelta={heldDelta}; dragDelta={dragDelta}; released={released}; cursor={model.NextCursor}; reads={string.Join(',', reads)}", error);
        }
        finally
        {
            thumb.RemoveHandler(UIElement.PointerPressedEvent, press);
            list.RemoveHandler(UIElement.PointerMovedEvent, move);
            list.RemoveHandler(UIElement.PointerReleasedEvent, release);
            thumb.DragDelta -= Drag;
        }
        await FinishPage(6);

        await NearEnd();
        pageGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var manipulation = Viewport(view).GetType().GetMethod("ListManipulationStarted", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("タッチ相当の開始処理がありません。");
        manipulation.Invoke(Viewport(view), [scroll, new object()]);
        scroll.ChangeView(null, scroll.ScrollableHeight, null, true);
        await FinishPage(7);

        list.SelectedIndex = list.Items.Count - 5;
        list.ScrollIntoView(list.SelectedItem);
        await Wait(() => list.ContainerFromItem(list.SelectedItem) is ListViewItem { IsLoaded: true, ActualHeight: > 0 });
        ((ListViewItem)list.ContainerFromItem(list.SelectedItem)).Focus(FocusState.Keyboard);
        pageGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await PressReceiptKey(0x23);
        await FinishPage(8);
        Check(reads.SequenceEqual(Enumerable.Range(0, 8).Select(i => i * 100)), "ホイール・スクロールバー・合成タッチ開始・実Endキーは既存の順序で100件ずつ取得する");
        monthRows = 501;
        Find<RadioButton>(root, "RecordMonthPeriod").IsChecked = true;
        await Wait(() => model.Rows.Count == monthRows && !model.IsLoading);
        foreach (var target in new[] { 2, 250, 450 })
        {
            var before = reads.Count;
            var id = Guid.Parse(target.ToString("x32"));
            await model.ShowSavedAsync(id);
            try
            {
                await Wait(() => model.SelectedTransferId == id && list.SelectedItem is { } selected &&
                    ReferenceEquals(model.SelectedItem, selected) &&
                    list.ContainerFromItem(selected) is FrameworkElement { IsLoaded: true, ActualHeight: > 0 } item &&
                    item.TransformToVisual(scroll).TransformPoint(new Point()).Y >= 0 &&
                    item.TransformToVisual(scroll).TransformPoint(new Point()).Y < scroll.ViewportHeight);
            }
            catch (OperationCanceledException error)
            {
                var item = list.SelectedItem is null ? null : list.ContainerFromItem(list.SelectedItem) as FrameworkElement;
                var y = item?.TransformToVisual(scroll).TransformPoint(new Point()).Y;
                throw new InvalidOperationException($"保存行表示待機: target={target}; selectedMatches={model.SelectedTransferId == id}; selectedInList={ReferenceEquals(model.SelectedItem, list.SelectedItem)}; rows={model.Rows.Count}; loading={model.IsLoading}; finding={model.IsFindingSaved}; offset={scroll.VerticalOffset}/{scroll.ScrollableHeight}; viewport={scroll.ViewportHeight}; itemLoaded={item?.IsLoaded}; height={item?.ActualHeight}; y={y}; reads={reads.Count}", error);
            }
            await Settle();
            if (target == 2)
                Check(scroll.VerticalOffset == 0, "既に見えている保存行は先頭へスクロールしない");
            Check(model.SelectedTransferId == id && reads.Skip(before).SequenceEqual(new[] { 0 }),
                "保存行の選択通知だけで行を可視範囲へ表示し、余分なページを取得しない: " + target);
        }
        view.Height = double.NaN;
    }
    private async Task<ReceiptScreenPoint> PositionTransferPointer(FrameworkElement root, FrameworkElement target, double x, double y)
    {
        await Wait(() => target.IsLoaded && target.ActualWidth > 0 && target.ActualHeight > 0);
        await ActivateReceiptInputWindowAsync();
        var point = TransferScreenPoint(root, target, x, y);
        if (!SetCursorPos(point.X, point.Y))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return point;
    }
    private ReceiptScreenPoint TransferScreenPoint(FrameworkElement root, FrameworkElement target, double x, double y)
    {
        var logical = target.TransformToVisual(root).TransformPoint(new Point(x, y));
        var point = new ReceiptScreenPoint { X = (int)Math.Round(logical.X * root.XamlRoot.RasterizationScale), Y = (int)Math.Round(logical.Y * root.XamlRoot.RasterizationScale) };
        if (!ClientToScreen(WinRT.Interop.WindowNative.GetWindowHandle(window!), ref point))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        var area = DisplayArea.GetFromWindowId(window!.AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        if (logical.X < 0 || logical.Y < 0 || logical.X >= root.ActualWidth || logical.Y >= root.ActualHeight ||
            point.X < area.X || point.Y < area.Y || point.X >= area.X + area.Width || point.Y >= area.Y + area.Height)
            throw new InvalidOperationException($"実入力の対象が画面外です: {target.Name}, logical={logical.X},{logical.Y}, screen={point.X},{point.Y}");
        return point;
    }
    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);
    private static void MoveTransferMouse(int screenX, int screenY)
    {
        // MOUSEINPUTの絶対座標（0..65535）を仮想デスクトップの物理画素から算出する。
        var x = (int)Math.Round((screenX - GetSystemMetrics(76)) * 65535.0 / (GetSystemMetrics(78) - 1));
        var y = (int)Math.Round((screenY - GetSystemMetrics(77)) * 65535.0 / (GetSystemMetrics(79) - 1));
        const uint flags = 0x8000 | 0x4000 | 0x2000 | 0x0001; // ABSOLUTE | VIRTUALDESK | MOVE_NOCOALESCE | MOVE
        ReceiptNativeInput[] input = [new() { Type = 0, Data = new() { Mouse = new() { Flags = flags, X = x, Y = y } } }];
        if (SendInput(1, input, Marshal.SizeOf<ReceiptNativeInput>()) != 1)
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }
    private static void SendTransferMouse(uint flags, uint data = 0, int deltaY = 0)
    {
        ReceiptNativeInput[] input = [new() { Type = 0, Data = new() { Mouse = new() { Flags = flags, Data = data, Y = deltaY } } }];
        if (SendInput(1, input, Marshal.SizeOf<ReceiptNativeInput>()) != 1)
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }
    private async Task CheckTransferRegistrationCommand()
    {
        foreach (var role in new[] { "Viewer", "Editor" })
        {
            using var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true };
            var masters = new PaymentServer { Role = role, Mapped = false };
            fixture.PeopleHandler = (_, _) => Task.FromResult(PaymentServer.Json(masters.People()));
            fixture.UsePaymentPermissions(masters); fixture.PaymentsHandler = masters.HandleAsync;
            var root = await OpenSyntheticWindow(fixture);
            await StartSyntheticAsync();
            var view = Find<TransferListView>(root, "TransfersView");
            await Wait(() => !Find<Button>(root, "TransferRegisterPlaceholder").IsEnabled);
            Check(view.ViewModel is { } model && !model.RegisterCommand.CanExecute(null), "登録Commandだけで権限不足のボタンを無効にする: " + role);
        }
        using (var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true })
        {
            var masters = new PaymentServer();
            var detailGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var server = new TransferInputServer(masters) { DetailGate = detailGate };
            var saved = server.Add();
            fixture.PeopleHandler = (_, _) => Task.FromResult(PaymentServer.Json(masters.People()));
            fixture.UsePaymentPermissions(masters); fixture.PaymentsHandler = masters.HandleAsync;
            fixture.TransfersHandler = server.HandleAsync;
            var root = await OpenSyntheticWindow(fixture);
            await StartSyntheticAsync();
            var view = Find<TransferListView>(root, "TransfersView");
            var model = view.ViewModel ?? throw new InvalidOperationException("一覧VMがありません。");
            var opening = window!.OpenTransferEditorAsync(saved.TransferId);
            await Wait(() => server.Details == 1 && !Find<Button>(root, "TransferRegisterPlaceholder").IsEnabled);
            Check(!model.RegisterCommand.CanExecute(null), "編集画面を開く途中の登録CommandとButtonを無効にする");
            detailGate.SetResult(true);
            await opening;
            var editor = TransferEditing;
            await model.RegisterCommand.ExecuteAsync(null);
            Check(editor is not null && ReferenceEquals(editor, TransferEditing) && !Visible(root, "RecordContent") && server.Details == 1,
                "編集中は既存の一覧非表示と起動ガードを維持し、追加画面を二重起動しない");
            await InvokeAsync(() => Find<Button>(root, "TransferBack"));
            await Wait(() => TransferEditing is null && Find<Button>(root, "TransferRegisterPlaceholder").IsEnabled);
            Check(model.RegisterCommand.CanExecute(null), "編集取消後は同じCommandから登録ボタンの有効状態を復元する");
        }
    }
}
