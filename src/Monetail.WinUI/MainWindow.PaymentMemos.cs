using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Monetail.Windows.Presentation.PaymentMemos;

namespace Monetail.WinUI;

public sealed partial class MainWindow
{
    // FrameのPageではなく記録機能が所有する。設定・本人・家計簿を離れたら明示解放する。
    private PaymentMemoPanelViewModel? paymentMemos;
    private DispatcherQueueTimer? memoClock;
    private bool memoExpanded;

    private void ShowMemoPanel()
    {
        if (account is null || currentLedger is null || closed)
            return;
        MemoPanel.Visibility = Visibility.Visible;
        if (paymentMemos is not null)
            return;
        var model = new PaymentMemoPanelViewModel(CreateRecordEditorContext(), DateOnly.FromDateTime(DateTime.Today));
        paymentMemos = model;
        model.AuthenticationRequired += StopEditorAuthentication;
        model.ParticipationEnded += MemoMembershipEnded;
        MemoPanel.Bind(model, layoutSettings);
        MemoPanel.ExpandedChanged += MemoExpandedChanged;
        memoExpanded = layoutSettings.MemoExpanded;
        memoClock = DispatcherQueue.CreateTimer();
        memoClock.Interval = TimeSpan.FromMinutes(1);
        memoClock.Tick += CheckMemoDate;
        memoClock.Start();
        _ = model.SetExpandedAsync(memoExpanded);
    }

    private async void CheckMemoDate(DispatcherQueueTimer sender, object args)
    {
        if (!IsInspectionVisible && ReferenceEquals(sender, memoClock) && paymentMemos is { AwaitingLogin: false } model)
            await model.CheckDateAsync(DateOnly.FromDateTime(DateTime.Today));
    }

    private async void MemoExpandedChanged(bool expanded)
    {
        memoExpanded = expanded;
        if (paymentMemos is { } model)
            await model.SetExpandedAsync(expanded);
    }

    private async void MemoMembershipEnded()
    {
        if (!closed && account is not null && paymentMemos is { } model && EditorContextMatches(model.Context))
            await ShowMembershipAfterRemovalAsync(connection.Api, lifetime.Token);
    }

    private void ResetMemoPanel()
    {
        if (memoClock is not null)
        {
            memoClock.Stop();
            memoClock.Tick -= CheckMemoDate;
            memoClock = null;
        }
        if (paymentMemos is { } model)
        {
            paymentMemos = null;
            MemoPanel.ExpandedChanged -= MemoExpandedChanged;
            model.AuthenticationRequired -= StopEditorAuthentication;
            model.ParticipationEnded -= MemoMembershipEnded;
            MemoPanel.Bind(null, layoutSettings);
            model.Release();
        }
        MemoPanel.Visibility = Visibility.Collapsed;
    }

    private bool SuspendMemoPanel()
    {
        if (paymentMemos is not { } model ||
            !memoExpanded && !model.IsDirty && !model.HasUnknownWrite && !model.IsBusy && !model.AwaitingLogin && !RecordEditorActive)
            return false;
        MemoPanel.SuspendInput();
        model.SuspendForAuthentication();
        MemoPanel.Visibility = Visibility.Collapsed;
        return true;
    }

    private Task InvalidateMemoEstimateAsync(IEnumerable<Guid> affected)
    {
        var methods = affected.Distinct().ToArray();
        return paymentMemos is { } model && methods.Length > 0
            ? model.InvalidateEstimateAsync(methods) : Task.CompletedTask;
    }

    // 外へ出る場合だけ、左側の通常確認→パネル確認。取消時は捨てず、保存成功は取り消さない。
    private async Task<bool> ConfirmRecordDepartureAsync()
    {
        if (paymentMemos?.IsBusy == true || authentication is not null && EditorAwaitingLogin)
            return false;
        var panel = paymentMemos;
        if (BalancePage is { } balance && !await balance.TryLeaveAsync() ||
            TransferPage is { } transfer && !await transfer.TryLeaveAsync() ||
            ReceiptPage is { } receipt && !await receipt.TryLeaveAsync())
            return false;
        return ReferenceEquals(panel, paymentMemos) && (panel is null ||
            !panel.AwaitingLogin && !panel.IsBusy && await MemoPanel.ConfirmLeaveAsync() &&
            ReferenceEquals(panel, paymentMemos) && !panel.AwaitingLogin && !panel.IsBusy);
    }
}
