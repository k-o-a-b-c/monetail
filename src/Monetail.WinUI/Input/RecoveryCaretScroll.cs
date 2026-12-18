using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace Monetail.WinUI.Input;

internal static class RecoveryCaretScroll
{
    internal static Action SuppressNext(TextBox input)
    {
        // 文字選択の復元は、フォーカス移動とは別に遅延したキャレット表示要求を発行する。
        var selectionStart = input.SelectionStart;
        var selectionLength = input.SelectionLength;
        var active = true;
        PointerEventHandler? pointer = null;
        pointer = OnPointerPressed;

        input.BringIntoViewRequested += OnBringIntoView;
        input.PreviewKeyDown += OnKeyDown;
        input.AddHandler(UIElement.PointerPressedEvent, pointer, true);
        input.SelectionChanged += OnSelectionChanged;
        input.TextChanged += OnTextChanged;
        input.LostFocus += OnEnd;
        input.Unloaded += OnEnd;
        return Cancel;

        void OnBringIntoView(UIElement sender, BringIntoViewRequestedEventArgs args)
        {
            if (!ReferenceEquals(args.OriginalSource, input))
                return;
            args.Handled = true;
            Cancel();
        }

        void OnKeyDown(object sender, KeyRoutedEventArgs args) => Cancel();
        void OnPointerPressed(object sender, PointerRoutedEventArgs args) => Cancel();
        void OnTextChanged(object sender, TextChangedEventArgs args) => Cancel();
        void OnEnd(object sender, RoutedEventArgs args) => Cancel();

        void OnSelectionChanged(object sender, RoutedEventArgs args)
        {
            if (input.SelectionStart != selectionStart || input.SelectionLength != selectionLength)
                Cancel();
        }

        void Cancel()
        {
            if (!active)
                return;
            active = false;
            input.BringIntoViewRequested -= OnBringIntoView;
            input.PreviewKeyDown -= OnKeyDown;
            if (pointer is not null)
                input.RemoveHandler(UIElement.PointerPressedEvent, pointer);
            input.SelectionChanged -= OnSelectionChanged;
            input.TextChanged -= OnTextChanged;
            input.LostFocus -= OnEnd;
            input.Unloaded -= OnEnd;
        }
    }
}
