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
        view.Render(memberships, clearSelection: true);
        view.OpenRequested += OpenSelectedLedger;
        view.AddRequested += AddFromLedgerList;
        view.RefreshRequested += RefreshLedgerList;
        view.LogoutRequested += LogoutFromLedgerList;
        view.ReturnRequested += ReturnFromLedgerList;
        view.OrderRequested += BeginLedgerOrder;
        view.EditRequested += BeginLedgerRename;
        view.SaveOrderRequested += SaveLedgerOrder;
        view.ReloadOrderRequested += ReloadLedgerOrder;
        view.CancelOrderRequested += CancelLedgerOrder;
    }

    private async Task LoadManagementLedgerListAsync(LedgerChoiceView view)
    {
        BindLedgerChoices(view, managementList: true);
        await ReadLedgerChoicesAsync(view);
    }

    private async void ReloadLedgerOrder(object? sender, EventArgs args)
    {
        if (!closed && !busy && authentication is null && sender is LedgerChoiceView { Order: { IsConflicted: true } order } view &&
            ReferenceEquals(view, OrderChoices))
            await ReadLedgerChoicesAsync(view, order);
    }

    private Task ReadLedgerChoicesAsync(LedgerChoiceView view, LedgerOrderViewModel? conflict = null)
    {
        var api = connection.Api;
        bool Current() => !closed && authentication is null && ReferenceEquals(view, OrderChoices) && ReferenceEquals(api, connection.Api) &&
            (conflict is null || ReferenceEquals(conflict, view.Order));
        // 閲覧用の行と選択は維持する。最新の順序版を確認するまで並び順の編集は開始しない。
        memberships.BeginRefresh();
        view.Render(memberships);
        return RunAsync(async () =>
        {
            var latest = await api.ListLedgersAsync(lifetime.Token);
            if (Current())
            {
                if (!AcceptLedgerList(api, latest))
                    conflict?.ReloadVerified(latest);
            }
        }, message =>
        {
            if (Current())
            {
                FailMembershipRead();
                if (conflict is null)
                    ShowError(message);
                else
                    conflict.ReloadFailed();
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
            ReferenceEquals(page, OrderChoices) && memberships.CanStartOrder)
            page.ShowOrder(new LedgerOrderViewModel(memberships), currentLedger is null);
    }

    private async void SaveLedgerOrder(object? sender, EventArgs args)
    {
        if (closed || busy || authentication is not null || sender is not LedgerChoiceView { Order: { } order } page ||
            !ReferenceEquals(page, OrderChoices) || !order.CanSave)
            return;
        var api = connection.Api;
        bool Current() => !closed && authentication is null && ReferenceEquals(api, connection.Api) &&
            ReferenceEquals(page, OrderChoices) && ReferenceEquals(order, page.Order);
        await RunAsync(async () =>
        {
            try
            {
                var result = await order.SaveAsync(api, lifetime.Token);
                if (Current() && result is not null && !AcceptLedgerList(api, result))
                    page.ReleaseOrder();
            }
            catch (LedgerOrderConflictException conflict)
            {
                if (!Current())
                    return;
                // 競合中の入力・版には採用しない。現在の参加喪失だけは通常どおり編集を破棄する。
                if (currentLedger is { } opened)
                {
                    var confirmed = conflict.Latest.Ledgers.FirstOrDefault(row => row.LedgerId == opened.LedgerId);
                    if (confirmed is null)
                    {
                        AcceptLedgerList(api, conflict.Latest);
                        return;
                    }
                    if (memberships.List?.Ledgers.FirstOrDefault(row => row.LedgerId == opened.LedgerId) is { } previous)
                    {
                        var verified = previous with { Role = confirmed.Role, MyPersonId = confirmed.MyPersonId };
                        memberships.AcceptPermission(verified);
                        SynchronizeOpenedLedger(api, verified);
                    }
                }
                // 409の検証済み全一覧で判明した参加解除は、編集中の順序を置換しなくても確定する。
                transferConflicts.AcceptMembership(conflict.Latest.Ledgers.Select(row => row.LedgerId));
                page.Render(memberships);
            }
        });
    }

    private void CancelLedgerOrder(object? sender, EventArgs args)
    {
        if (closed || busy || sender is not LedgerChoiceView { Order: not null } view || !ReferenceEquals(view, OrderChoices))
            return;
        view.ReleaseOrder();
        view.Render(memberships);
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
            memberships.Clear();
            view.Render(memberships, clearSelection: true);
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
            ReleaseAuthentication();
            if (AcceptLedgerList(api, latest))
            {
                if (!order.IsConflicted)
                    OrderChoices!.ShowOrder(order, allowLogout: true);
            }
            else
                RevealMembershipWorkspace();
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
