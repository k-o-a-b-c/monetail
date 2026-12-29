using Microsoft.UI.Xaml;
using Monetail.Windows.Presentation.Management;
using Monetail.WinUI.Views.Ledgers;

namespace Monetail.WinUI.Views;

public sealed partial class LedgerChoiceView
{
    private LedgerCreateDialog? createDialog;
    internal Task CreationClosing { get; private set; } = Task.CompletedTask;
    internal LedgerCreateDialog? Creation => createDialog is { Active: true } dialog ? dialog : null;
    internal Func<LedgerCreateViewModel, bool, Task>? SubmitCreation { get; set; }
    internal Action<string>? ShowFailure { get; set; }

    private void AddLedger(object sender, RoutedEventArgs args)
    {
        if (MayStart?.Invoke() == true && Order is null)
            ShowCreation(new());
    }

    internal void CloseCreation() => createDialog?.Release();

    internal void ShowCreation(LedgerCreateViewModel editor, (int Start, int Length, double Offset) position = default)
    {
        if (HasListDialog || SubmitCreation is not { } submit)
            return;
        var dialog = new LedgerCreateDialog(editor, !hasOpenLedger && state?.List?.Ledgers.Count is null or 0,
            retryList => submit(editor, retryList)) { XamlRoot = XamlRoot };
        createDialog = dialog;
        dialog.Opened += (_, _) => dialog.DispatcherQueue.TryEnqueue(() =>
        {
            if (ReferenceEquals(Creation, dialog))
                dialog.Position = position;
        });
        CreationClosing = ShowAsync();

        async Task ShowAsync()
        {
            try
            {
                await dialog.ShowAsync();
            }
            catch (Exception error) when (error is InvalidOperationException or System.Runtime.InteropServices.COMException)
            {
                ShowFailure?.Invoke("家計簿の作成ダイアログを表示できませんでした。");
                return;
            }
            finally
            {
                createDialog = null;
            }
            if (dialog.Dismissed || MayStart?.Invoke() != true)
                return;
            if (dialog.StartNew)
                ShowCreation(new());
            else if (editor.NeedsMembership && state?.NeedsListRetry == true && editor.Notice is { } notice)
                ShowFailure?.Invoke(notice);
            else if (editor.IsRejected && hasOpenLedger)
                ReturnRequested?.Invoke(this, EventArgs.Empty);
        }
    }
}
