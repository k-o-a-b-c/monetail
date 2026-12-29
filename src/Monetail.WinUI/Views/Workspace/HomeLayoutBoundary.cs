using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Monetail.WinUI.Views.Workspace;

/// <summary>記録ホームの2境界。値は先頭領域の比率、ポインターの捕捉は標準Thumbに委ねる。</summary>
public sealed class HomeLayoutBoundary : RangeBase
{
    private Thumb? handle;
    private bool height;
    private bool measuring;
    private bool dragging;
    private double original;
    private double extent;

    internal event Action<double>? Committed;

    public HomeLayoutBoundary()
    {
        ValueChanged += (_, args) =>
        {
            // キー／UI Automationの変更は即時確定。再測定とドラッグ途中は保存しない。
            if (!measuring && !dragging && IsLoaded)
                Committed?.Invoke(args.NewValue);
        };
    }

    internal void SetDirection(bool movesHeight)
    {
        height = movesHeight;
        ProtectedCursor = InputSystemCursor.Create(height ? InputSystemCursorShape.SizeNorthSouth : InputSystemCursorShape.SizeWestEast);
    }

    internal void MeasureRange(double available, double firstMin, double secondMin, double preferred)
    {
        if (available <= 0)
            return;
        extent = available;
        // OSによる配置確定前など、両側の最低寸法を同時に満たせない間は操作範囲を一点にする。
        var min = firstMin / Math.Max(available, firstMin + secondMin);
        var max = Math.Max(min, 1 - secondMin / available);
        measuring = true;
        try
        {
            var target = dragging ? Value : preferred;
            Minimum = min;
            Maximum = max;
            SmallChange = 8 / available;
            LargeChange = SmallChange;
            Value = Math.Clamp(target, min, max);
        }
        finally
        {
            measuring = false;
        }
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new BoundaryPeer(this);

    private sealed class BoundaryPeer(HomeLayoutBoundary owner) : RangeBaseAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Separator;
        protected override string GetClassNameCore() => nameof(HomeLayoutBoundary);
    }

    protected override void OnApplyTemplate()
    {
        if (handle is not null)
        {
            handle.DragStarted -= Started;
            handle.DragDelta -= Moved;
            handle.DragCompleted -= Ended;
        }
        base.OnApplyTemplate();
        handle = GetTemplateChild("Handle") as Thumb;
        if (handle is not null)
        {
            handle.DragStarted += Started;
            handle.DragDelta += Moved;
            handle.DragCompleted += Ended;
        }
    }

    private void Started(object sender, DragStartedEventArgs args)
    {
        Focus(FocusState.Pointer);
        dragging = true;
        original = Value;
    }

    private void Moved(object sender, DragDeltaEventArgs args)
    {
        if (dragging && extent > 0)
            Value = Math.Clamp(Value + (height ? args.VerticalChange : args.HorizontalChange) / extent, Minimum, Maximum);
    }

    private void Ended(object sender, DragCompletedEventArgs args)
    {
        if (!dragging)
            return;
        if (args.Canceled)
            Value = Math.Clamp(original, Minimum, Maximum);
        dragging = false;
        if (!args.Canceled && IsLoaded && Value != original)
            Committed?.Invoke(Value);
    }

    protected override void OnKeyDown(KeyRoutedEventArgs args)
    {
        var direction = (height, args.Key) switch
        {
            (true, VirtualKey.Up) or (false, VirtualKey.Left) => -1,
            (true, VirtualKey.Down) or (false, VirtualKey.Right) => 1,
            _ => 0
        };
        if (direction == 0)
        {
            base.OnKeyDown(args);
            return;
        }
        args.Handled = true;
        Value = Math.Clamp(Value + direction * SmallChange, Minimum, Maximum);
    }
}
