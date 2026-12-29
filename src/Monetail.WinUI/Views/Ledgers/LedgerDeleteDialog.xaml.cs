using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Monetail.Windows.Presentation.Management;

namespace Monetail.WinUI.Views.Ledgers;

public sealed partial class LedgerDeleteDialog : ContentDialog
{
    internal LedgerDeleteViewModel Model { get; }
    private readonly Func<Task> execute;
    private bool working;
    private bool released;

    internal LedgerDeleteDialog(LedgerDeleteViewModel model, Func<Task> execute)
    {
        Model = model;
        this.execute = execute;
        InitializeComponent();
        Render();
    }

    private void Render()
    {
        DeleteLedgerDescription.Text = $"「{Model.Target.Name}」を削除します。人物・科目・支払方法、参加者・招待の情報も削除され、元に戻せません。";
        Notice.Message = Model.Notice ?? "";
        Notice.IsOpen = Model.Notice is not null;
        ReadTargetButton.Content = Model.Retry == LedgerDeleteViewModel.Read.Reload ? "入力を破棄して再読込" : "再試行";
        ReadTargetButton.Visibility = Model.Retry.HasValue ? Visibility.Visible : Visibility.Collapsed;
        IsPrimaryButtonEnabled = Model.CanDelete;
    }

    private async void DeleteClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        args.Cancel = true;
        var deferral = args.GetDeferral();
        try
        {
            if (IsPrimaryButtonEnabled)
                await ExecuteAsync();
        }
        finally
        {
            deferral.Complete();
        }
    }

    private async void ReadTarget(object sender, RoutedEventArgs args)
    {
        if (Model.Retry.HasValue)
            await ExecuteAsync();
    }

    private async Task ExecuteAsync()
    {
        if (working || released)
            return;
        working = true;
        IsEnabled = false;
        try
        {
            await execute();
        }
        finally
        {
            working = false;
            if (!released)
            {
                IsEnabled = true;
                Render();
            }
        }
    }

    private void OnClosing(ContentDialog sender, ContentDialogClosingEventArgs args) => args.Cancel = working && !released;

    internal void Release()
    {
        if (released)
            return;
        released = true;
        Hide();
    }
}
