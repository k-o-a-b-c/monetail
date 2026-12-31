using System.Collections.Specialized;
using System.ComponentModel;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Monetail.Windows.Presentation.Lists;
using Windows.System;
using DispatcherQueuePriority = Microsoft.UI.Dispatching.DispatcherQueuePriority;

namespace Monetail.WinUI.Views;

/// <summary>記録一覧共通のスクロール操作意図、可視範囲測定、表示位置復元を管理する。</summary>
internal sealed class ListViewportController<TItem, TKey> where TItem : class where TKey : struct, IEquatable<TKey>
{
    private readonly UserControl owner;
    private readonly ListView list;
    private readonly Func<CursorListViewModel<TItem, TKey>?> model;
    private ScrollViewer? scroller;
    private bool viewportQueued, scrollIntent, queuedUserScroll;
    private double previousOffset;
    private ScrollBar? dragBar;
    private double previousDragValue;
    private uint dragPointerId;

    internal ListViewportController(UserControl owner, ListView list, Func<CursorListViewModel<TItem, TKey>?> model)
    {
        this.owner = owner;
        this.list = list;
        this.model = model;
        list.AddHandler(UIElement.PointerWheelChangedEvent,
            new PointerEventHandler((_, _) => scrollIntent = scroller?.ScrollableHeight > 0), true);
        list.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, args) =>
        {
            var thumb = false;
            for (var element = args.OriginalSource as DependencyObject; element is not null;
                element = VisualTreeHelper.GetParent(element))
            {
                thumb |= element is Thumb;
                if (element is not ScrollBar bar)
                    continue;
                if (bar.Orientation == Orientation.Vertical && thumb)
                {
                    StopDrag();
                    dragBar = bar;
                    dragPointerId = args.Pointer.PointerId;
                    scrollIntent = false;
                    previousDragValue = bar.Value;
                    bar.Scroll += BarScrolled;
                }
                else if (bar.Orientation == Orientation.Vertical)
                    scrollIntent = true;
                break;
            }
        }), true);
        list.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((_, args) =>
        {
            if (args.Key is VirtualKey.Down or VirtualKey.PageDown or VirtualKey.End or VirtualKey.Space)
                scrollIntent = scroller?.ScrollableHeight > 0;
        }), true);
        PointerEventHandler endPointer = (_, args) =>
        {
            if (args.Pointer.PointerId == dragPointerId)
                StopDrag();
        };
        list.AddHandler(UIElement.PointerCaptureLostEvent, endPointer, true);
        list.AddHandler(UIElement.PointerCanceledEvent, endPointer, true);
        list.Unloaded += (_, _) => IgnoreUserScroll();
        list.Loaded += (_, _) => Observe();
        list.SizeChanged += (_, _) => Observe();
    }

    internal void ChangeModel(CursorListViewModel<TItem, TKey>? previous, CursorListViewModel<TItem, TKey>? current)
    {
        if (previous is not null)
        {
            previous.PropertyChanged -= ModelChanged;
            ((INotifyCollectionChanged)previous.Rows).CollectionChanged -= RowsChanged;
        }
        ResetViewport();
        if (current is not null)
        {
            current.PropertyChanged += ModelChanged;
            ((INotifyCollectionChanged)current.Rows).CollectionChanged += RowsChanged;
        }
        Observe();
    }

    private void ModelChanged(object? sender, PropertyChangedEventArgs args)
    {
        var current = model();
        if (args.PropertyName == nameof(current.SelectedItem))
            ShowSavedSelection(current);
        // 全行重複だと行の通知は来ない。残っている補充を実際の表示領域で判定する。
        if (args.PropertyName == nameof(current.IsLoading) &&
            current is { IsLoading: false, HasLoaded: true, Failure: null, NextCursor: not null, AutomaticFillCount: < 2 })
            Observe();
    }

    private void RowsChanged(object? sender, NotifyCollectionChangedEventArgs args)
    {
        if (args.Action == NotifyCollectionChangedAction.Reset)
            ResetViewport();
        Observe();
    }

    private void ResetViewport()
    {
        IgnoreUserScroll();
        previousOffset = 0;
        scroller?.ChangeView(null, 0, null, true);
    }

    internal void IgnoreUserScroll()
    {
        StopDrag();
        scrollIntent = queuedUserScroll = false;
    }

    private void BarScrolled(object sender, ScrollEventArgs args)
    {
        // 途中のViewChangedで一回限りの操作意図が消えても、次のThumbTrackは別の実移動。
        if ((args.ScrollEventType is ScrollEventType.ThumbTrack or ScrollEventType.ThumbPosition) &&
            args.NewValue > previousDragValue)
            ScheduleViewport(true);
        previousDragValue = args.NewValue;
        if (args.ScrollEventType == ScrollEventType.EndScroll)
            StopDrag();
    }

    private void StopDrag()
    {
        if (dragBar is null)
            return;
        dragBar.Scroll -= BarScrolled;
        dragBar = null;
    }

    internal void RememberPosition()
    {
        if (model() is { } current)
            current.ViewPosition = new(scroller?.HorizontalOffset ?? 0, scroller?.VerticalOffset ?? 0);
    }

    internal void RestorePosition() => owner.DispatcherQueue.TryEnqueue(() =>
    {
        if (CanObserve())
        {
            list.UpdateLayout();
            ConnectScroller();
            IgnoreUserScroll();
            var position = model()?.ViewPosition ?? default;
            scroller?.ChangeView(position.Horizontal, position.Vertical, null, true);
        }
    });

    private void ShowSavedSelection(CursorListViewModel<TItem, TKey>? source)
    {
        if (source is not { IsFindingSaved: true, SelectedItem: { } selected })
            return;
        owner.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (!ReferenceEquals(model(), source) || !ReferenceEquals(source.SelectedItem, selected))
                return;

            // 保存行を含むページへ差し替えた後のレイアウトで、行の位置を決める。
            list.UpdateLayout();
            if (!ReferenceEquals(model(), source) || !ReferenceEquals(source.SelectedItem, selected))
                return;

            var index = list.Items.IndexOf(selected);
            if (list.ItemsPanelRoot is ItemsStackPanel panel && index >= 0 && index >= panel.FirstVisibleIndex && index <= panel.LastVisibleIndex)
                return;

            IgnoreUserScroll();
            list.ScrollIntoView(selected);
        });
    }

    internal void Observe() => ScheduleViewport(false);

    private bool CanObserve()
    {
        if (!owner.IsLoaded || model() is null)
            return false;
        for (DependencyObject? element = owner; element is not null; element = VisualTreeHelper.GetParent(element))
            if (element is FrameworkElement { Visibility: Visibility.Collapsed })
                return false;
        return true;
    }

    private void ScheduleViewport(bool user)
    {
        queuedUserScroll |= user;
        if (viewportQueued || !CanObserve())
            return;
        viewportQueued = true;
        owner.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, async () =>
        {
            // 行/サイズ変更のArrange後に測定し、連続通知を1回へまとめる。
            if (CanObserve())
            {
                list.UpdateLayout();
                ConnectScroller();
            }
            viewportQueued = false;
            var scrolled = queuedUserScroll;
            queuedUserScroll = false;
            if (!CanObserve() || scroller is null)
                return;
            var panel = list.ItemsPanelRoot as ItemsStackPanel;
            if (model() is { } current)
                await current.ObserveViewportAsync(panel?.LastVisibleIndex ?? -1, scroller.ScrollableHeight > 0, scrolled);
        });
    }

    private static T? Descendant<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T result)
                return result;
            if (Descendant<T>(child) is { } nested)
                return nested;
        }
        return null;
    }

    private void ConnectScroller()
    {
        var current = Descendant<ScrollViewer>(list);
        if (ReferenceEquals(scroller, current))
            return;
        if (scroller is not null)
        {
            scroller.ViewChanged -= ViewChanged;
            scroller.DirectManipulationStarted -= ListManipulationStarted;
        }
        scroller = current;
        previousOffset = scroller?.VerticalOffset ?? 0;
        IgnoreUserScroll();
        if (scroller is not null)
        {
            scroller.ViewChanged += ViewChanged;
            scroller.DirectManipulationStarted += ListManipulationStarted;
        }
    }

    private void ListManipulationStarted(object? sender, object args) =>
        scrollIntent = scroller?.ScrollableHeight > 0;

    private void ViewChanged(object? sender, ScrollViewerViewChangedEventArgs args)
    {
        if (scroller is null)
            return;
        var user = scrollIntent && scroller.VerticalOffset > previousOffset;
        previousOffset = scroller.VerticalOffset;
        if (!args.IsIntermediate)
            scrollIntent = false;
        ScheduleViewport(user);
    }
}
