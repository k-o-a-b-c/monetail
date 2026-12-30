using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Monetail.Windows.Client.Input;

namespace Monetail.WinUI.Input;

/// <summary>日付入力と同じ確定境界で、Clientの時刻補完を利用する。</summary>
public sealed class TimeInputBox : TextBox
{
    public bool AllowEmpty { get; set; }
    public bool SuppressCompletion { get; set; }
    public Func<DependencyObject?, bool>? IsCancellationTarget { get; set; }
    public bool PreserveInvalidInput { get; set; }
    private bool composing;
    private bool leavingForCancellation;
    public TimeInputBox()
    {
        TextCompositionStarted += (_, _) => composing = true;
        TextCompositionEnded += (_, _) => composing = false;
        LosingFocus += (_, args) => leavingForCancellation = IsCancellationTarget?.Invoke(args.NewFocusedElement) == true;
        LostFocus += (_, _) =>
        {
            if (SuppressCompletion || IsReadOnly || !IsEnabled || leavingForCancellation) return;
            if (PreserveInvalidInput) TryComplete(out _);
            else Complete();
        };
    }
    internal bool TryComplete(out TimeOnly? value)
    {
        value = null;
        if (composing) return false;
        if (!DateTimeInput.TryNormalizeTime(Text, AllowEmpty, out value))
        {
            Description = "有効な時刻を入力してください。";
            return false;
        }
        Description = null;
        Text = DateTimeInput.FormatTime(value);
        return true;
    }
    public TimeOnly? Complete()
    {
        var value = DateTimeInput.NormalizeTime(Text, AllowEmpty);
        Text = DateTimeInput.FormatTime(value); return value;
    }
}
