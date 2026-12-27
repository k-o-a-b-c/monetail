using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Monetail.Windows.Client.Transport;

namespace Monetail.WinUI.Views.Ledgers;

public sealed partial class LedgerDeleteDialog : ContentDialog
{
    internal enum Operation { Delete, Reload, CheckPermission }

    private readonly Func<LedgerDeleteDialog, Operation, Task> execute;
    private Operation? read;
    private bool working;
    private bool released;

    internal LedgerInfo Target { get; private set; }

    internal LedgerDeleteDialog(LedgerInfo target, Func<LedgerDeleteDialog, Operation, Task> execute)
    {
        this.execute = execute;
        Target = target;
        InitializeComponent();
        ShowTarget(target);
    }

    internal void ShowTarget(LedgerInfo target)
    {
        Target = target;
        DeleteLedgerDescription.Text = $"「{target.Name}」を削除します。人物・科目・支払方法、参加者・招待の情報も削除され、元に戻せません。";
        ShowNotice(null);
    }

    internal void ShowNotice(string? message, Operation? retry = null, bool allowDelete = true)
    {
        Notice.Message = message ?? "";
        Notice.IsOpen = message is not null;
        read = retry;
        ReadTargetButton.Content = retry == Operation.Reload ? "入力を破棄して再読込" : "再試行";
        ReadTargetButton.Visibility = retry.HasValue ? Visibility.Visible : Visibility.Collapsed;
        IsPrimaryButtonEnabled = allowDelete && retry is null;
    }

    private async void DeleteClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        args.Cancel = true;
        var deferral = args.GetDeferral();
        try
        {
            if (IsPrimaryButtonEnabled)
                await ExecuteAsync(Operation.Delete);
        }
        finally
        {
            deferral.Complete();
        }
    }

    private async void ReadTarget(object sender, RoutedEventArgs args)
    {
        if (read.HasValue)
            await ExecuteAsync(read.Value);
    }

    private async Task ExecuteAsync(Operation operation)
    {
        if (working || released)
            return;
        working = true;
        IsEnabled = false;
        try
        {
            await execute(this, operation);
        }
        finally
        {
            working = false;
            IsEnabled = true;
        }
    }

    private void OnClosing(ContentDialog sender, ContentDialogClosingEventArgs args) => args.Cancel = working && !released;

    internal void Release()
    {
        released = true;
        Hide();
    }
}
