using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Monetail.Windows.Presentation.Lists;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    // 両一覧の実Thumbで、復元・押下・途中の表示確定を末尾到達と区別する。
    private async Task CheckRecordThumb<T>(FrameworkElement root, UserControl view, Action restore, ListView list,
        ScrollViewer scroll, CursorListViewModel<T, Guid> model, List<int> reads, bool down) where T : class
    {
        var bar = All(scroll).OfType<ScrollBar>().First(b => b.Orientation == Orientation.Vertical);
        var thumb = All(bar).OfType<Thumb>().Single(t => t.Name == "VerticalThumb");
        // 30 DIP手前では長い一覧のThumb移動量が1物理画素未満になり得る。
        // 末尾を許さず、復元先とスクロールバーの実位置が一致してからドラッグする。
        var targetOffset = Math.Floor(scroll.ScrollableHeight * (down ? 0.70 : 0.995));
        var sign = down ? 1 : -1;
        var trace = new List<string>();
        int LastVisible() => (list.ItemsPanelRoot as ItemsStackPanel)?.LastVisibleIndex ?? -1;
        var viewChanges = 0;
        void ViewChange(object? sender, ScrollViewerViewChangedEventArgs args)
        {
            viewChanges++;
            trace.Add($"View:{scroll.VerticalOffset:F1}/{args.IsIntermediate}; intent={ViewportValue(view, "scrollIntent")}; queuedUser={ViewportValue(view, "queuedUserScroll")}; last={LastVisible()}");
        }
        void Scroll(object sender, ScrollEventArgs args) =>
            trace.Add($"Bar:{args.ScrollEventType}/{args.NewValue:F1}");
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
        bar.Scroll += Scroll;
        scroll.ViewChanged += ViewChange;
        try
        {
            model.ViewPosition = new(scroll.HorizontalOffset, targetOffset);
            restore();
            await Wait(() => Math.Abs(scroll.VerticalOffset - targetOffset) <= 1 &&
                Math.Abs(bar.Value - targetOffset) <= 1 && !model.IsLoading);
            await PositionTransferPointer(root, bar, bar.ActualWidth / 2, bar.ActualHeight / 2);
            await Wait(() => thumb.IsLoaded && thumb.ActualHeight > 0 && thumb.Opacity > 0.9);
            start = await PositionTransferPointer(root, thumb, thumb.ActualWidth / 2, thumb.ActualHeight / 2);
            end = TransferScreenPoint(root, bar, bar.ActualWidth / 2, bar.ActualHeight - 1);
            if (!down)
                end.Y = start.Y - 12;
            startOffset = scroll.VerticalOffset;
            if (Math.Abs(startOffset - targetOffset) > 1 || sign * (end.Y - start.Y) < 10 ||
                reads.Count != 5 || model.NextCursor != "500" || model.IsLoading)
                throw new InvalidOperationException("垂直Thumbの操作前提が成立していません。");
            SendTransferMouse(0x0002);
            try
            {
                await Wait(() => pressed);
                if (reads.Count != 5 || model.IsLoading || !ReferenceEquals(ViewportValue(view, "dragBar"), bar))
                    throw new InvalidOperationException("垂直Thumbの押下だけでは次ページを取得せず、今回のバーだけを購読します。");
                // カーソル位置の書き換えではなく、ボタンを保持したまま一筆で実入力を送る。
                // 中間点のPointerMovedが実際に届いてから終点へ進み、移動開始と追従を区別する。
                var beforeMove = viewChanges;
                MoveTransferMouse(start.X, start.Y + (end.Y - start.Y) / (down ? 4 : 2));
                await Wait(() => sign * heldDelta > 1 && viewChanges > beforeMove &&
                    sign * (scroll.VerticalOffset - startOffset) > 1 && !(bool)ViewportValue(view, "viewportQueued")!);
                if (reads.Count != 5 || (down && model.Rows.Count - 1 - LastVisible() <= 20))
                    throw new InvalidOperationException("中間位置で先読みに到達しました。");
                var halfway = heldDelta;
                MoveTransferMouse(start.X, end.Y);
                await Wait(() => sign * (heldDelta - halfway) > 0 && sign * dragDelta > 0 &&
                    sign * (scroll.VerticalOffset - startOffset) > 1);
                if (!down)
                {
                    // 押したまま標準キャプチャを解放し、次の位置復元が購読解除漏れを隠す前に調べる。
                    if (!thumb.PointerCaptures.Any(pointer => pointer.PointerId == pointerId))
                        throw new InvalidOperationException("操作中の垂直Thumbがポインターを捕捉していません。");
                    thumb.ReleasePointerCaptures();
                    await Wait(() => ViewportValue(view, "dragBar") is null);
                }
            }
            finally
            {
                SendTransferMouse(0x0004);
            }
            await Wait(() => released && ViewportValue(view, "dragBar") is null &&
                !(bool)ViewportValue(view, "viewportQueued")!);
            if (down)
                await Wait(() => model.IsLoading && reads.Count == 6);
            else
                Check(!model.IsLoading && reads.Count == 5, list.Name + "：末尾付近の上方向ドラッグ・復元・押下だけでは次ページを取得しない");
        }
        catch (Exception error) when (error is OperationCanceledException or InvalidOperationException or Win32Exception)
        {
            throw new InvalidOperationException($"垂直Thumb: {list.Name}; down={down}; target={targetOffset}; start={startOffset}; offset={scroll.VerticalOffset}/{scroll.ScrollableHeight}; value={bar.Value}/{bar.Maximum}; point=({start.X},{start.Y})→({start.X},{end.Y}); thumb={thumb.ActualWidth}x{thumb.ActualHeight}; pressed={pressed}; heldMoves={heldMoves}; heldDelta={heldDelta}; dragDelta={dragDelta}; released={released}; cursor={model.NextCursor}; reads={string.Join(',', reads)}; events=[{string.Join(" / ", trace)}]", error);
        }
        finally
        {
            thumb.RemoveHandler(UIElement.PointerPressedEvent, press);
            list.RemoveHandler(UIElement.PointerMovedEvent, move);
            list.RemoveHandler(UIElement.PointerReleasedEvent, release);
            thumb.DragDelta -= Drag;
            bar.Scroll -= Scroll;
            scroll.ViewChanged -= ViewChange;
            TraceInvocation($"thumb={list.Name}; down={down}; events=[{string.Join(" / ", trace)}]");
        }
    }
}
