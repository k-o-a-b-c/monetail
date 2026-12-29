using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Monetail.Windows.Client.Input;

namespace Monetail.WinUI.Input;

/// <summary>マスタの任意期間。解釈できない文字列を空欄として送信しない。</summary>
public sealed class MasterPeriodBox : DateInputBox
{
    private bool composing;

    public MasterPeriodBox()
    {
        TextCompositionStarted += (_, _) => composing = true;
        TextCompositionEnded += (_, _) => composing = false;
    }

    protected override void CompleteOnBlur()
    {
        if (!composing) TryComplete(out _);
    }

    private bool TryComplete(out DateOnly? value)
    {
        if (!DateTimeInput.TryNormalizeDate(Text, AllowEmpty, DateOnly.FromDateTime(DateTime.Today), out value))
        {
            Description = "有効な日付を入力してください。";
            return false;
        }
        Description = null;
        Text = DateTimeInput.FormatDate(value);
        return true;
    }

    internal static bool TryCompletePeriod(MasterPeriodBox from, MasterPeriodBox to, out DateOnly? start, out DateOnly? end)
    {
        var validFrom = from.TryComplete(out start);
        var validTo = to.TryComplete(out end);
        if (validFrom && validTo) return true;
        (validFrom ? to : from).Focus(FocusState.Programmatic);
        return false;
    }

    // 認証退避時は補完せず、同じダイアログに戻った場合だけ欄と表示位置を戻す。
    internal static Action? RememberPosition(MasterPeriodBox from, MasterPeriodBox to, ScrollViewer scroll)
    {
        if (from.XamlRoot is null || FocusManager.GetFocusedElement(from.XamlRoot) is not MasterPeriodBox field ||
            !(ReferenceEquals(field, from) || ReferenceEquals(field, to))) return null;
        var start = field.SelectionStart;
        var length = field.SelectionLength;
        var offset = scroll.VerticalOffset;
        return () =>
        {
            field.Focus(FocusState.Programmatic);
            field.Select(start, length);
            RecoveryCaretScroll.SuppressNext(field);
            scroll.ChangeView(null, offset, null, true);
        };
    }
}
