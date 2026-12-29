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
    private (Guid AccountId, string Origin, string? Notice)? listRecoveryOwner;
    private bool OrderEditing => OrderChoices?.Order is not null || ManagementPage?.MasterOrderPage is not null;
    private bool NeedsOrderLeaveConfirmation => OrderChoices?.Order is { HasOrderChanges: true } or { IsResultUnknown: true } ||
        ManagementPage?.ViewModel.HasOrderChanges == true;
    private ContentDialog? orderLeaveDialog;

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
        view.MayOpenRow = () => !closed && !busy && authentication is null && !ManagementDialogOpen && ReferenceEquals(view, OrderChoices);
        view.RunRowAction = (action, failed) => RunLedgerRowActionAsync(view, action, failed);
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
            catch (LedgerRevisionConflictException)
            {
                if (!Current())
                    return;
                memberships.InvalidateOrder();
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

    // Windowの終了だけは認証待ちを中断できる。保存・切替・復帰処理中の離脱は許可しない。
    private bool OrderDepartureBusy(bool closingWindow) => busy && !(closingWindow && authentication?.IsBrowserLoginPending == true);

    // 承認は画面を離れる許可だけ。編集の解放は各呼出元の遷移・成功処理で行う。
    private async Task<bool> ConfirmOrderLeaveAsync(bool switchLedger = false, bool closingWindow = false)
    {
        if (OrderDepartureBusy(closingWindow) || closed || ManagementDialogOpen)
            return false;
        if (!NeedsOrderLeaveConfirmation)
            return true;

        var page = CurrentPage;
        var workspace = WorkspaceHost.Content;
        var masterOrderPage = ManagementPage?.MasterOrderPage;
        var order = OrderChoices?.Order;
        var api = connection.Api;
        var endpoint = connection.Endpoint;
        var accountId = account?.AuthUserId;
        var ledgerId = currentLedger?.LedgerId;
        var flow = authentication;
        var dialog = new ContentDialog
        {
            XamlRoot = WorkspaceRoot.XamlRoot,
            Title = order?.IsResultUnknown == true ? "並び順の保存結果を確認できていません" : "未保存の並び順があります",
            Content = order?.IsResultUnknown == true
                ? "離れると編集中の並び順は破棄されます。サーバーで確定した変更は取り消されません。"
                : "現在の画面を離れると、未保存の並び順は破棄されます。",
            PrimaryButtonText = order?.IsResultUnknown == true ? "結果未確認のまま離れる" : switchLedger ? "破棄して切替" : "破棄して移動",
            CloseButtonText = order?.IsResultUnknown == true ? "結果の確認に戻る" : "キャンセル",
            DefaultButton = ContentDialogButton.Close
        };
        orderLeaveDialog = dialog;
        try
        {
            using var cancellation = lifetime.Token.Register(dialog.Hide);
            return await dialog.ShowAsync() == ContentDialogResult.Primary &&
                !closed && !OrderDepartureBusy(closingWindow) && ReferenceEquals(page, CurrentPage) && ReferenceEquals(workspace, WorkspaceHost.Content) &&
                ReferenceEquals(masterOrderPage, ManagementPage?.MasterOrderPage) && ReferenceEquals(order, OrderChoices?.Order) &&
                ReferenceEquals(api, connection.Api) && Equals(endpoint, connection.Endpoint) &&
                accountId == account?.AuthUserId && ledgerId == currentLedger?.LedgerId && ReferenceEquals(flow, authentication);
        }
        finally
        {
            orderLeaveDialog = null;
            if (closingWindow)
                authentication?.SetOperationsEnabled();
        }
    }

    private void DiscardAccountOrder()
    {
        listRecoveryOwner = null;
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
    private async Task<bool> RecoverMembershipListAsync(AuthenticatedAccount authenticated, CancellationToken token)
    {
        if (listRecoveryOwner is not { } owner)
            return false;
        if (owner.AccountId != authenticated.AuthUserId || owner.Origin != connection.Endpoint?.Value ||
            OrderChoices is not { } page)
        {
            DiscardAccountOrder();
            return false;
        }
        var api = connection.Api;
        var order = page.Order;
        var flow = authentication;
        var authPage = flow?.Page;
        bool Current() => !closed && !token.IsCancellationRequested && listRecoveryOwner == owner &&
            ReferenceEquals(api, connection.Api) && ReferenceEquals(page, OrderChoices) && ReferenceEquals(flow, authentication) &&
            ReferenceEquals(authPage, flow?.Page);
        try
        {
            var latest = await api.ReadAccountOrderRecoveryAsync(currentLedger?.LedgerId, token);
            if (!Current())
                return true;
            account = authenticated;
            listRecoveryOwner = null;
            order?.Resume(latest);
            ReleaseAuthentication();
            if (AcceptLedgerList(api, latest))
            {
                if (order is { IsConflicted: false })
                    OrderChoices!.ShowOrder(order, allowLogout: true);
            }
            else
                RevealMembershipWorkspace();
            if (owner.Notice is { } notice)
                ShowError(notice);
        }
        catch (Exception error) when (error is AuthenticationRejectedException or AuthenticationContextChangedException)
        {
            if (Current())
                ShowLogin(order is null ? "ログインを継続できません。" : "ログインを継続できません。並び順を保持しています。");
        }
        catch (Exception error) when (error is ApiConnectionException or DefiniteApiResponseException or OperationCanceledException)
        {
            if (Current())
                flow?.ShowRecoveryFailure("参加中の家計簿一覧を確認できませんでした。",
                    next => RecoverMembershipListAsync(authenticated, next));
        }
        return true;
    }
}
