using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Management;
using Monetail.WinUI.Views;

namespace Monetail.WinUI;

public sealed partial class MainWindow
{
    private LedgerChoiceView? OrderChoices => WorkspaceHost.Content as LedgerChoiceView ?? ManagementPage?.LedgerChoices;
    private (Guid AccountId, string Origin)? orderOwner;
    private bool creationFromManagement;
    private bool NeedsOrderLeaveConfirmation => OrderChoices?.Order is { HasOrderChanges: true } or { IsResultUnknown: true } or { IsSaving: true };

    private void BindLedgerChoices(LedgerChoiceView view, bool managementList)
    {
        view.HasOpenLedger = currentLedger is not null;
        view.IsManagementList = managementList;
        view.CanStartOrder = ledgerList is not null;
        view.Ledgers = ledgerList?.Ledgers ?? [];
        view.OpenRequested += OpenSelectedLedger;
        view.AddRequested += AddFromLedgerList;
        view.RefreshRequested += RefreshLedgerList;
        view.LogoutRequested += LogoutFromLedgerList;
        view.ReturnRequested += ReturnFromLedgerList;
        view.OrderRequested += BeginLedgerOrder;
        view.EditRequested += BeginLedgerRename;
        view.SaveOrderRequested += SaveLedgerOrder;
        view.CancelOrderRequested += CancelLedgerOrder;
    }

    private async Task LoadManagementLedgerListAsync(LedgerChoiceView view)
    {
        BindLedgerChoices(view, managementList: true);
        await ReadLedgerChoicesAsync(view);
    }

    private Task ReadLedgerChoicesAsync(LedgerChoiceView view)
    {
        var api = connection.Api;
        bool Current() => !closed && authentication is null && ReferenceEquals(view, OrderChoices) && ReferenceEquals(api, connection.Api);
        // 閲覧用の行と選択は維持する。最新の順序版を確認するまで並び順の編集は開始しない。
        view.CanStartOrder = false;
        return RunAsync(async () =>
        {
            var latest = await api.ListLedgersAsync(lifetime.Token);
            if (Current())
            {
                ledgerList = latest;
                view.Ledgers = latest.Ledgers;
                view.AcceptMembershipList();
            }
        }, message =>
        {
            if (Current())
            {
                view.ShowRefreshRetry(true);
                ShowError(message);
            }
        });
    }

    private void ShowListAfterCreation()
    {
        if (creationFromManagement && currentLedger is not null)
        {
            NavigateWorkspace(WorkspaceScreen.ManagementPage);
            if (ManagementPage is { } settings)
                BindLedgerChoices(settings.ShowLedgerChoices(), managementList: true);
        }
        else
            NavigateWorkspace(WorkspaceScreen.LedgerChoicePage);
    }

    private void BeginLedgerOrder(object? sender, EventArgs args)
    {
        if (!closed && !busy && authentication is null && sender is LedgerChoiceView { Order: null } page &&
            ReferenceEquals(page, OrderChoices) && page.CanStartOrder && ledgerList is { } list)
            page.ShowOrder(new LedgerOrderViewModel(list), currentLedger is null);
    }

    private async void SaveLedgerOrder(object? sender, EventArgs args)
    {
        if (closed || busy || authentication is not null || sender is not LedgerChoiceView { Order: { } order } page ||
            !ReferenceEquals(page, OrderChoices))
            return;
        var api = connection.Api;
        await RunAsync(async () =>
        {
            var result = await order.SaveAsync(api, lifetime.Token);
            if (closed || !ReferenceEquals(page, OrderChoices) || !ReferenceEquals(order, page.Order) ||
                !ReferenceEquals(api, connection.Api) || authentication is not null)
                return;
            ledgerList = result ?? order.Baseline;
            if (result is not null)
                page.EndOrder(result);
        });
    }

    private void CancelLedgerOrder(object? sender, EventArgs args)
    {
        if (closed || busy || sender is not LedgerChoiceView { Order: { } order } view || !ReferenceEquals(view, OrderChoices))
            return;
        ledgerList = order.Baseline;
        view.EndOrder(order.Baseline, view.SelectedId);
    }

    private async Task<bool> ConfirmOrderLeaveAsync(bool switchLedger = false)
    {
        if (!NeedsOrderLeaveConfirmation)
            return true;
        var page = OrderChoices;
        if (busy || closed || ledgerSwitchDialog is not null || page?.XamlRoot is null)
            return false;
        var dialog = new ContentDialog
        {
            XamlRoot = page.XamlRoot,
            Title = page.Order?.IsResultUnknown == true ? "並び順の保存結果を確認できていません" : "未保存の並び順があります",
            Content = "離れると編集中の並び順は破棄されます。サーバーで確定した変更は取り消されません。",
            PrimaryButtonText = switchLedger ? "破棄して切替" : "破棄して移動",
            CloseButtonText = "キャンセル",
            DefaultButton = ContentDialogButton.Close
        };
        ledgerSwitchDialog = dialog;
        try
        {
            using var cancellation = lifetime.Token.Register(dialog.Hide);
            return await dialog.ShowAsync() == ContentDialogResult.Primary && !closed && ReferenceEquals(page, OrderChoices);
        }
        finally
        {
            ledgerSwitchDialog = null;
        }
    }

    private void DiscardAccountOrder()
    {
        orderOwner = null;
        if (OrderChoices is { } view)
        {
            view.ReleaseOrder();
            view.Ledgers = [];
        }
        ReleaseWorkspace();
        DiscardLedgerContents();
        ClearLedger();
    }

    // この編集は開いている家計簿ではなく本人と接続先に属する。復帰で開くPOSTや個別GETは送らない。
    private async Task<bool> RecoverAccountOrderAsync(AuthenticatedAccount authenticated, CancellationToken token)
    {
        if (orderOwner is not { } owner)
            return false;
        if (owner.AccountId != authenticated.AuthUserId || owner.Origin != connection.Endpoint?.Value ||
            OrderChoices is not { Order: { } order } page)
        {
            DiscardAccountOrder();
            return false;
        }
        var api = connection.Api;
        var flow = authentication;
        var authPage = flow?.Page;
        bool Current() => !closed && !token.IsCancellationRequested && orderOwner == owner &&
            ReferenceEquals(api, connection.Api) && ReferenceEquals(page, OrderChoices) && ReferenceEquals(flow, authentication) &&
            ReferenceEquals(authPage, flow?.Page);
        try
        {
            var latest = await api.ReadAccountOrderRecoveryAsync(currentLedger?.LedgerId, token);
            if (!Current())
                return true;
            account = authenticated;
            orderOwner = null;
            order.Resume(latest);
            if (currentLedger is { } opened && !latest.Ledgers.Any(row => row.LedgerId == opened.LedgerId))
            {
                DiscardLedgerContents();
                ClearLedger();
                ledgerList = latest;
                NavigateWorkspace(WorkspaceScreen.LedgerChoicePage);
                OrderChoices!.ShowOrder(order, allowLogout: true);
            }
            else
            {
                ledgerList = latest;
                ReleaseAuthentication();
                if (currentLedger is { } current)
                {
                    DisplayLedgerHeader(latest.Ledgers.Single(row => row.LedgerId == current.LedgerId));
                    if (management is { } settings)
                    {
                        settings.Context.Rebind(api);
                        settings.AccountName = authenticated.DisplayName;
                        settings.DropInaccessibleParticipants();
                    }
                    recordHome?.Rebind(api, lifetime.Token);
                }
                WorkspaceHost.Visibility = Visibility.Visible;
                WorkspaceHeader.Visibility = ManagementPage is null ? Visibility.Collapsed : Visibility.Visible;
            }
        }
        catch (Exception error) when (error is AuthenticationRejectedException or AuthenticationContextChangedException)
        {
            if (Current())
                ShowLogin("ログインを継続できません。並び順を保持しています。");
        }
        catch (Exception error) when (error is ApiConnectionException or DefiniteApiResponseException or OperationCanceledException)
        {
            if (Current())
                flow?.ShowRecoveryFailure("参加中の家計簿一覧を確認できませんでした。",
                    next => RecoverAccountOrderAsync(authenticated, next));
        }
        return true;
    }
}
