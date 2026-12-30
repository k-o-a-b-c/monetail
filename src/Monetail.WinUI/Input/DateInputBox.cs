using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Monetail.Windows.Client.Input;

namespace Monetail.WinUI.Input;

/// <summary>補完は既存Clientを使い、入力中の文字列は確定まで変更しない。</summary>
public class DateInputBox : TextBox
{
    public static readonly DependencyProperty AllowEmptyProperty = DependencyProperty.Register(
        nameof(AllowEmpty), typeof(bool), typeof(DateInputBox), new PropertyMetadata(true));

    public bool AllowEmpty
    {
        get => (bool)GetValue(AllowEmptyProperty);
        set => SetValue(AllowEmptyProperty, value);
    }

    public DependencyObject? CancellationTarget { get; set; }
    public Func<DependencyObject?, bool>? IsCancellationTarget { get; set; }
    public bool SuppressCompletion { get; set; }
    public bool PreserveInvalidInput { get; set; }
    private bool composing;
    private bool leavingForCancellation;

    public DateInputBox()
    {
        TextCompositionStarted += (_, _) => composing = true;
        TextCompositionEnded += (_, _) => composing = false;
        LosingFocus += (_, args) => leavingForCancellation =
            ReferenceEquals(args.NewFocusedElement, CancellationTarget) || IsCancellationTarget?.Invoke(args.NewFocusedElement) == true;
        LostFocus += (_, _) =>
        {
            if (SuppressCompletion || IsReadOnly || !IsEnabled || leavingForCancellation) return;
            CompleteOnBlur();
        };
    }

    protected virtual void CompleteOnBlur()
    {
        if (PreserveInvalidInput)
            TryComplete(out _);
        else
            Complete();
    }

    internal bool TryComplete(out DateOnly? value)
    {
        value = null;
        if (composing) return false;
        if (!DateTimeInput.TryNormalizeDate(Text, AllowEmpty, DateOnly.FromDateTime(DateTime.Today), out value))
        {
            Description = "有効な日付を入力してください。";
            return false;
        }
        Description = null;
        Text = DateTimeInput.FormatDate(value);
        return true;
    }

    public DateOnly? Complete()
    {
        var value = DateTimeInput.NormalizeDate(Text, AllowEmpty, DateOnly.FromDateTime(DateTime.Now));
        Text = DateTimeInput.FormatDate(value);
        return value;
    }
}
