using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Dispatching;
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
}

// ContentDialogは認証画面への遷移より先に無効になり、復帰時もOpenedと有効化の順序は一定しない。
internal sealed class MasterPeriodPosition
{
    private readonly ContentDialog dialog;
    private readonly ScrollViewer scroll;
    private MasterPeriodBox? active;
    private (MasterPeriodBox Field, int Start, int Length, double Offset)? saved;
    private bool suspended;

    internal MasterPeriodPosition(ContentDialog dialog, MasterPeriodBox from, MasterPeriodBox to, ScrollViewer scroll)
    {
        this.dialog = dialog;
        this.scroll = scroll;
        // ダイアログ内で実際に選ばれた欄だけを対象にする。背後の画面への一時移動で上書きしない。
        dialog.GettingFocus += (_, args) =>
        {
            if (suspended || saved.HasValue || !dialog.IsEnabled) return;
            active = ReferenceEquals(args.NewFocusedElement, from) ? from :
                ReferenceEquals(args.NewFocusedElement, to) ? to : null;
        };
        dialog.IsEnabledChanged += (_, _) => EnqueueRestore();
    }

    internal void Suspend()
    {
        if (!suspended && active is { } field)
            saved ??= (field, field.SelectionStart, field.SelectionLength, scroll.VerticalOffset);
        suspended = true;
    }

    internal bool Open()
    {
        suspended = false;
        EnqueueRestore();
        return saved.HasValue;
    }

    private void EnqueueRestore()
    {
        if (suspended || saved is not { } position || !dialog.IsEnabled) return;
        dialog.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (suspended || saved != position || !dialog.IsLoaded || !position.Field.IsEnabled) return;
            if (!position.Field.Focus(FocusState.Programmatic)) return;
            saved = null;
            active = position.Field;
            active.Select(position.Start, position.Length);
            RecoveryCaretScroll.SuppressNext(active);
            scroll.ChangeView(null, position.Offset, null, true);
        });
    }
}
