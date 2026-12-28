using Monetail.Windows.Authentication;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Monetail.Windows.Client;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;
using Monetail.WinUI.Views;
using Monetail.Windows.Presentation.Management;
using Monetail.WinUI.Views.Ledgers;

namespace Monetail.WinUI;

public sealed partial class MainWindow
{
    private (Guid LedgerId, string Name)? currentLedger;
    private readonly LedgerChoiceState memberships = new();
    private const string MembershipLost = "この家計簿には参加していないか、家計簿が存在しません。";
    private MenuFlyout? ledgerMenu;
    private ContentDialog? ledgerSwitchDialog;

    // Clientが応答全体と世代を検証してから渡す一覧だけを採用する。追加の所属確認GETは送らない。
    // trueは開いていた家計簿の参加喪失で起動一覧へ遷移したことを示す。
    private bool AcceptLedgerList(MonetailApiClient api, LedgerList list, bool clearSelection = true, Guid? deletedLedger = null)
    {
        memberships.AcceptList(list);
        if (currentLedger is { } current)
        {
            var opened = list.Ledgers.FirstOrDefault(row => row.LedgerId == current.LedgerId);
            if (opened is null)
            {
                DiscardLedgerContents();
                ClearLedger(clearMemberships: false);
                NavigateWorkspace(WorkspaceScreen.LedgerChoicePage);
                if (deletedLedger != current.LedgerId)
                    ShowError(MembershipLost);
                return true;
            }
            SynchronizeOpenedLedger(api, opened);
        }
        OrderChoices?.Render(memberships, clearSelection);
        return false;
    }

    private void SynchronizeOpenedLedger(MonetailApiClient api, LedgerInfo? opened = null)
    {
        if (opened is not null)
            DisplayLedgerHeader(opened);
        if (management is { } settings)
        {
            settings.Context.Rebind(api);
            if (account is not null)
                settings.AccountName = account.DisplayName;
            if (opened is { Role: not Monetail.Domain.Ledgers.LedgerRole.Admin } &&
                ManagementPage?.ViewModel.SelectedSection == Monetail.Windows.Presentation.Workspace.ManagementSection.Participants)
            {
                settings.Participants.DropAdminData();
                NavigateWorkspace(WorkspaceScreen.HomePage);
                ShowError("この家計簿の参加者・招待を管理する権限がなくなりました。");
            }
            else
                settings.DropInaccessibleParticipants();
        }
        recordHome?.Rebind(api, lifetime.Token);
    }

    private void FailMembershipRead()
    {
        memberships.FailRefresh();
        OrderChoices?.Render(memberships);
    }

    private void RevealMembershipWorkspace()
    {
        WorkspaceHost.Visibility = Visibility.Visible;
        WorkspaceHeader.Visibility = currentLedger is null ? Visibility.Collapsed : Visibility.Visible;
    }

    // 最後の家計簿・所属一覧・表示先の判断は業務APIクライアントに任せ、ここでは表示だけを決める。
    private async Task OpenInitialLedgerAsync(CancellationToken token)
    {
        var page = CurrentPage;
        var api = connection.Api;
        var destination = await api.StartLedgersAsync(token);
        token.ThrowIfCancellationRequested();
        if (closed || !ReferenceEquals(api, connection.Api) || !ReferenceEquals(CurrentPage, page))
            return;
        if (destination.Opened is not null)
        {
            memberships.Clear();
            DisplayLedger(destination.Opened);
        }
        else if (destination.List is { } choices && !AcceptLedgerList(api, choices))
            NavigateWorkspace(WorkspaceScreen.LedgerChoicePage);
    }

    private async Task ShowMembershipAfterRemovalAsync(MonetailApiClient api, CancellationToken token)
    {
        DiscardLedgerContents();
        ClearLedger();
        NavigateWorkspace(WorkspaceScreen.LedgerChoicePage);
        var page = CurrentPage;
        bool Current() => !closed && !token.IsCancellationRequested && ReferenceEquals(api, connection.Api) &&
            ReferenceEquals(page, CurrentPage);
        ShowError(MembershipLost);
        try
        {
            var choices = await api.ListLedgersAsync(token);
            token.ThrowIfCancellationRequested();
            if (Current() && page is LedgerChoiceView)
            {
                AcceptLedgerList(api, choices);
            }
        }
        catch (Exception error) when (error is AuthenticationRejectedException or AuthenticationContextChangedException)
        {
            if (Current())
                NavigateToLogin("ログインを継続できません。もう一度ログインしてください。");
        }
        catch (Exception error) when (error is LedgerRequestException or ApiConnectionException)
        {
            if (Current())
            {
                FailMembershipRead();
                ShowError(MembershipLost + " 参加中の家計簿一覧を取得できませんでした。");
            }
        }
    }

    // 家計簿を離れることが確定した時だけ呼ぶ。401退避では振替の入力を保持する。
    private void DiscardLedgerContents()
    {
        ResetTransferEditor();
        ResetReceiptEditor();
        ResetRecordHome();
        DiscardManagement();
    }

    // 選択中の家計簿とヘッダーだけを解除する。編集状態の破棄は呼出元で明示する。
    private void ClearLedger(bool clearMemberships = true)
    {
        if (account is not null && currentLedger is not null)
            connection.Api.ClearLedgerMasters();
        currentLedger = null;
        if (clearMemberships)
            memberships.Clear();
        OrderChoices?.Render(memberships, clearSelection: true);
        ledgerMenu = null;
        LedgerSelector.IsEnabled = false;
        LedgerName.Text = "家計簿を選択";
    }

    private async void OpenSelectedLedger(object? sender, Guid ledgerId) => await OpenLedgerAsync(ledgerId);

    private async void RefreshLedgerList(object? sender, EventArgs args)
    {
        if (closed || busy || sender is not LedgerChoiceView page || !ReferenceEquals(page, OrderChoices))
            return;
        await ReadLedgerChoicesAsync(page);
    }

    private async void LogoutFromLedgerList(object? sender, EventArgs args)
    {
        if (!closed && !busy && ReferenceEquals(sender, OrderChoices))
            await LogoutAsync();
    }

    private void ReturnFromLedgerList(object? sender, EventArgs args)
    {
        if (!closed && !busy && currentLedger is not null && ReferenceEquals(sender, CurrentPage))
            NavigateWorkspace(WorkspaceScreen.HomePage);
    }

    private bool selectingLedger;
    private bool LedgerNavigationBlocked => closed || busy || selectingLedger || ManagementDialogOpen ||
        authentication is not null || receiptOpening is not null || transferOpening is not null ||
        ReceiptPage?.ViewModel?.IsTransitioning == true ||
        TransferPage?.ViewModel is { IsSending: true } or { IsPreparingSave: true } or { IsReloadingConflict: true };

    private async Task OpenLedgerAsync(Guid ledgerId)
    {
        if (LedgerNavigationBlocked || account is null)
            return;
        ledgerMenu?.Hide();
        if (currentLedger?.LedgerId == ledgerId)
            return;

        var api = connection.Api;
        var owner = account.AuthUserId;
        var source = currentLedger?.LedgerId;
        var page = CurrentPage;
        var transfer = TransferPage;
        selectingLedger = true;
        try
        {
            // 破棄の承認ではまだ編集を解放しない。保存して移動の場合だけ通常の保存後一覧へ戻る。
            if (transfer is not null && !await transfer.TryLeaveAsync() ||
                ReceiptPage is { } receipt && !await receipt.TryLeaveAsync() ||
                !await ConfirmManagementLedgerLeaveAsync())
                return;
            if (closed || authentication is not null || account?.AuthUserId != owner ||
                currentLedger?.LedgerId != source || !ReferenceEquals(api, connection.Api) ||
                !ReferenceEquals(page, CurrentPage) && !(transfer is not null && IsRecordPageVisible))
                return;
            await OpenOrRefreshLedgerAsync(api, ledgerId);
        }
        finally
        {
            selectingLedger = false;
        }
    }

    private Task OpenOrRefreshLedgerAsync(MonetailApiClient api, Guid ledgerId)
    {
        const string unavailable = "選択した家計簿には参加していないか、家計簿が存在しません。";
        var refreshing = false;
        return RunLedgerPageRequestAsync(api, async (token, current) =>
        {
            LedgerInfo opened;
            try
            {
                opened = await api.OpenLedgerAsync(ledgerId, token);
            }
            catch (LedgerRequestException error) when (error.StatusCode == HttpStatusCode.NotFound)
            {
                if (!current())
                    return;
                refreshing = true;
                ShowError(unavailable);
                memberships.BeginRefresh();
                OrderChoices?.Render(memberships);
                var latest = await api.ListLedgersAsync(token);
                if (current())
                    AcceptLedgerList(api, latest);
                return;
            }
            if (current())
                DisplayLedger(opened);
        }, message =>
        {
            if (refreshing)
            {
                FailMembershipRead();
                ShowError(unavailable + " 所属一覧を更新できませんでした。" + message);
            }
            else
                ShowError(message);
        });
    }

    // 読み込み元Pageを離れた場合はClientへの適用も中止し、古い401で新しい画面を退避しない。
    private async Task RunLedgerPageRequestAsync(MonetailApiClient api,
        Func<CancellationToken, Func<bool>, Task> request, Action<string> failed)
    {
        if (CurrentPage is not FrameworkElement page || account is null)
            return;
        var owner = account.AuthUserId;
        var source = currentLedger?.LedgerId;
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        bool Current() => !closed && !pending.IsCancellationRequested && authentication is null &&
            account?.AuthUserId == owner && currentLedger?.LedgerId == source &&
            ReferenceEquals(api, connection.Api) && ReferenceEquals(page, CurrentPage);
        RoutedEventHandler leave = (_, _) => pending.Cancel();
        page.Unloaded += leave;
        try
        {
            await RunAsync(async () =>
            {
                try
                {
                    await request(pending.Token, Current);
                }
                catch (Exception error) when (!Current() && error is AuthenticationRejectedException or AuthenticationContextChangedException)
                {
                    // 現在の画面の認証には反映しない。
                }
            }, message =>
            {
                if (Current())
                    failed(message);
            });
        }
        finally
        {
            page.Unloaded -= leave;
        }
    }

    private async Task<bool> ConfirmManagementLedgerLeaveAsync()
    {
        if (closed || busy || ManagementDialogOpen)
            return false;
        if (ManagementPage is not { } page)
            return true;
        if (page.LedgerChoices?.Order is not null)
            return await ConfirmOrderLeaveAsync(switchLedger: true);
        if (!await page.ConfirmLeaveAsync() || closed || !ReferenceEquals(page, CurrentPage))
            return false;
        if (!page.ViewModel.HasOrderChanges)
            return true;
        var ledgerId = currentLedger?.LedgerId;
        var accountId = account?.AuthUserId;
        var dialog = new ContentDialog
        {
            XamlRoot = WorkspaceRoot.XamlRoot,
            Title = "未保存の並び順があります",
            Content = "現在の管理画面を離れると、未保存の並び順は破棄されます。",
            PrimaryButtonText = "破棄して切替",
            CloseButtonText = "キャンセル",
            DefaultButton = ContentDialogButton.Close
        };
        ledgerSwitchDialog = dialog;
        try
        {
            using var cancellation = lifetime.Token.Register(dialog.Hide);
            return await dialog.ShowAsync() == ContentDialogResult.Primary && !closed &&
                ReferenceEquals(page, CurrentPage) && currentLedger?.LedgerId == ledgerId &&
                account?.AuthUserId == accountId;
        }
        finally
        {
            ledgerSwitchDialog = null;
        }
    }

    private async void ShowLedgerMenu(object sender, RoutedEventArgs args)
    {
        if (LedgerNavigationBlocked || account is null || currentLedger is null)
            return;
        ledgerMenu?.Hide();
        ledgerMenu = null;
        var page = CurrentPage;
        var api = connection.Api;
        var source = currentLedger.Value.LedgerId;
        var owner = account.AuthUserId;
        bool Current() => !closed && authentication is null && currentLedger?.LedgerId == source &&
            account?.AuthUserId == owner && ReferenceEquals(page, CurrentPage) && ReferenceEquals(api, connection.Api);
        memberships.BeginRefresh();
        OrderChoices?.Render(memberships);
        await RunLedgerPageRequestAsync(api, async (token, current) =>
        {
            var choices = await api.ListLedgersAsync(token);
            if (!current() || AcceptLedgerList(api, choices, clearSelection: false))
                return;
            var menu = new MenuFlyout();
            foreach (var ledger in choices.Ledgers)
            {
                var item = new MenuFlyoutItem { Text = ledger.Name };
                item.Click += async (_, _) =>
                {
                    if (Current())
                        await OpenLedgerAsync(ledger.LedgerId);
                };
                menu.Items.Add(item);
            }
            menu.Closed += (_, _) =>
            {
                if (ReferenceEquals(ledgerMenu, menu))
                    ledgerMenu = null;
            };
            if (Current())
                ledgerMenu = menu;
        }, message =>
        {
            FailMembershipRead();
            ShowError(message);
        });
        if (Current() && !LedgerNavigationBlocked &&
            WorkspaceHost.Visibility == Visibility.Visible && WorkspaceHeader.Visibility == Visibility.Visible)
            ledgerMenu?.ShowAt(LedgerSelector);
    }

}
