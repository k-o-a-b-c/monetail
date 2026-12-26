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
using Monetail.WinUI.Views.Ledgers;

namespace Monetail.WinUI;

public sealed partial class MainWindow
{
    private (Guid LedgerId, string Name)? currentLedger;
    private LedgerList? ledgerList;
    private LedgerCreationDraft? creationDraft;
    private (Guid AccountId, string Origin)? creationOwner;
    private MenuFlyout? ledgerMenu;
    private ContentDialog? ledgerSwitchDialog;

    // 最後の家計簿・所属一覧・表示先の判断は業務APIクライアントに任せ、ここでは表示だけを決める。
    private async Task OpenInitialLedgerAsync(CancellationToken token)
    {
        var page = CurrentPage;
        var destination = await connection.Api.StartLedgersAsync(token);
        token.ThrowIfCancellationRequested();
        if (closed || !ReferenceEquals(CurrentPage, page))
            return;
        ledgerList = destination.List;
        if (destination.Opened is not null)
            DisplayLedger(destination.Opened);
        else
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
        const string removed = "この家計簿には参加していないか、家計簿が存在しません。";
        ShowError(removed);
        try
        {
            var choices = await api.ListLedgersAsync(token);
            token.ThrowIfCancellationRequested();
            if (Current() && page is LedgerChoiceView view)
            {
                ledgerList = choices;
                view.Ledgers = choices.Ledgers;
                view.CanStartOrder = true;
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
                ShowError(removed + " 参加中の家計簿一覧を取得できませんでした。");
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
    private void ClearLedger()
    {
        if (account is not null && currentLedger is not null)
            connection.Api.ClearLedgerMasters();
        currentLedger = null;
        ledgerList = null;
        creationDraft = null;
        creationFromManagement = false;
        if (WorkspaceHost.Content is LedgerChoiceView choices)
            choices.Ledgers = [];
        ledgerMenu = null;
        LedgerSelector.IsEnabled = false;
        LedgerName.Text = "家計簿を選択";
    }

    private LedgerCreatePage? CreationView => (LedgerPageHost.Content as Frame)?.Content as LedgerCreatePage;

    private void ShowCreation(bool returnToList = false, bool fromManagement = false)
    {
        // 所属0件の再確認では、入力と同名の作成再送要求をそのまま保持する。
        if (CreationView is not null)
            return;
        creationDraft = null;
        creationFromManagement = fromManagement;
        ReleaseAuthentication();
        HideWorkspace();
        AuthenticationNotice(null);
        var frame = new Frame { IsNavigationStackEnabled = false };
        LedgerPageHost.Content = frame;
        LedgerPageHost.Visibility = Visibility.Visible;
        frame.Navigate(typeof(LedgerCreatePage), (currentLedger is null && ledgerList?.Ledgers.Count is null or 0, returnToList));
        if (CreationView is { } creation)
        {
            creation.IsEnabled = !busy;
            creation.CreateRequested += CreateLedger;
            creation.RefreshRequested += RefreshLedgerMembership;
            creation.LogoutRequested += LogoutFromCreation;
            creation.CancelRequested += CancelCreation;
        }
    }

    private void ReleaseLedgerPage()
    {
        if (CreationView is { } creation)
        {
            creation.CreateRequested -= CreateLedger;
            creation.RefreshRequested -= RefreshLedgerMembership;
            creation.LogoutRequested -= LogoutFromCreation;
            creation.CancelRequested -= CancelCreation;
            creationDraft = null;
            creationOwner = null;
        }
        LedgerPageHost.Content = null;
        LedgerPageHost.Visibility = Visibility.Collapsed;
    }

    private async void CreateLedger(object? sender, string name)
    {
        if (!busy && !closed && ReferenceEquals(sender, CreationView))
            await CreateLedgerAsync(name);
    }

    private Task CreateLedgerAsync(string input)
    {
        if (CreationView is not { CreationEnded: false } page)
            return Task.CompletedTask;
        try
        {
            if (!page.CreationUnknown)
            {
                var name = LedgerCreationDraft.ValidateName(input);
                if (creationDraft?.Name != name)
                    creationDraft = new LedgerCreationDraft(name);
            }
        }
        catch (FormatException error)
        {
            ErrorNotice.IsOpen = false;
            ErrorNotice.Visibility = Visibility.Collapsed;
            page.ShowNameError(error.Message);
            return Task.CompletedTask;
        }
        var draft = creationDraft!;
        var api = connection.Api;
        bool Current() => !closed && ReferenceEquals(page, CreationView) && ReferenceEquals(api, connection.Api);
        return RunAsync(async () =>
        {
            try
            {
                var list = await api.CreateLedgerAsync(draft, replay: page.CreationUnknown, token: lifetime.Token);
                if (Current())
                {
                    ledgerList = list;
                    ShowListAfterCreation();
                }
            }
            catch (LedgerRequestException error) when (Current())
            {
                if (error.StatusCode == HttpStatusCode.UnprocessableEntity)
                {
                    var wasUnknown = page.CreationUnknown;
                    creationDraft = null;
                    page.ShowCreationConflict(currentLedger is null && ledgerList?.Ledgers.Count is null or 0);
                    ShowError(wasUnknown
                        ? "作成結果を確認できませんでした。この要求の再試行を終了しました。"
                        : "作成要求の内容が一致しません。この要求は終了しました。新しい作成操作を開始してください。");
                }
                else if (!page.CreationUnknown)
                {
                    creationDraft = null;
                    throw;
                }
                else if (error.StatusCode == HttpStatusCode.NotFound)
                {
                    creationDraft = null;
                    page.ShowCreationRecovery(ended: true, checkMembership: true);
                    await RefreshAfterCreationReplayAsync(page, api);
                }
                else
                {
                    ShowError(error.StatusCode == HttpStatusCode.ServiceUnavailable
                        ? "サーバーが一時的に利用できません。 作成結果は未確認です。元の要求を保持しています。"
                        : "再試行は拒否されました。作成結果は未確認です。元の要求を保持しています。");
                }
            }
            catch (Exception error) when (Current() && error is ApiConnectionException or AuthenticationContextChangedException or OperationCanceledException)
            {
                page.ShowCreationRecovery(ended: false);
                if (error is AuthenticationContextChangedException)
                    throw;
                ShowError("作成結果を確認できませんでした。同じ要求で再試行してください。");
            }
        });
    }

    private const string CreationMembershipNotice =
        "作成結果を確認できませんでした。現在の参加を確認できないため、再試行を終了しました。";

    private bool CanRefreshCreationMembership(LedgerCreatePage page, MonetailApiClient api) =>
        !closed && account is not null && page.MembershipPending &&
        ReferenceEquals(CreationView, page) && ReferenceEquals(connection.Api, api);

    private void ShowCreationMembershipRetry(LedgerCreatePage page, MonetailApiClient api)
    {
        ShowError(CreationMembershipNotice + " 参加中の家計簿一覧を取得できませんでした。");
        var retry = new Button { Content = "再試行" };
        retry.Click += async (_, _) =>
        {
            if (CanRefreshCreationMembership(page, api))
                await RunAsync(() => RefreshAfterCreationReplayAsync(page, api));
        };
        ErrorNotice.ActionButton = retry;
    }

    private async Task RefreshAfterCreationReplayAsync(LedgerCreatePage page, MonetailApiClient api)
    {
        try
        {
            var choices = await api.ListLedgersAsync(lifetime.Token);
            if (CanRefreshCreationMembership(page, api))
            {
                ledgerList = choices;
                page.ShowCreationRecovery(ended: true);
                ErrorNotice.ActionButton = null;
                ShowError(CreationMembershipNotice);
            }
        }
        catch (Exception error) when (error is ApiConnectionException or LedgerRequestException)
        {
            if (CanRefreshCreationMembership(page, api))
                ShowCreationMembershipRetry(page, api);
        }
        catch (Exception error) when ((error is AuthenticationRejectedException or AuthenticationContextChangedException) &&
            !CanRefreshCreationMembership(page, api))
        {
            // 旧Pageの認証失敗を現在の画面へ通知しない。
        }
    }

    private async void RefreshLedgerMembership(object sender, RoutedEventArgs args)
    {
        if (busy || closed || sender is not LedgerCreatePage { CreationEnded: false } page || !ReferenceEquals(page, CreationView))
            return;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        RoutedEventHandler leave = (_, _) => cancellation.Cancel();
        page.Unloaded += leave;
        try
        {
            await RunAsync(async () =>
            {
                try
                {
                    var list = await connection.Api.ListLedgersAsync(cancellation.Token);
                    if (ReferenceEquals(CreationView, page) && !cancellation.IsCancellationRequested)
                    {
                        ledgerList = list;
                        if (list.Ledgers.Count == 0)
                            page.ShowEmptyMembership();
                        else if (page.CreationUnknown)
                            ShowError("参加中の家計簿があります。作成結果を確認するか、現在の作成を閉じて一覧へ戻ってください。");
                        else
                            ShowListAfterCreation();
                    }
                }
                catch (Exception error) when ((cancellation.IsCancellationRequested || !ReferenceEquals(CreationView, page)) &&
                    error is OperationCanceledException or ApiConnectionException or HttpRequestException or
                        AuthenticationRejectedException or AuthenticationContextChangedException or LedgerRequestException or
                        IOException or UnauthorizedAccessException or CryptographicException or SocketException)
                {
                    // 離脱後の遅延応答/失敗は新画面へ出さない。表示中の失敗分類は共通RunAsyncへ委ねる。
                }
            });
        }
        finally
        {
            page.Unloaded -= leave;
        }
    }

    private async void LogoutFromCreation(object sender, RoutedEventArgs args)
    {
        if (!busy && !closed && ReferenceEquals(sender, CreationView))
            await LogoutAsync();
    }

    private async void CancelCreation(object sender, RoutedEventArgs args)
    {
        if (busy || closed || sender is not LedgerCreatePage page || !ReferenceEquals(page, CreationView))
            return;
        if (page.CreationUnknown)
        {
            var dialog = new ContentDialog
            {
                XamlRoot = page.XamlRoot,
                Title = "作成結果を確認できていません",
                Content = "離れてもサーバー側の作成処理は取り消されません。",
                PrimaryButtonText = "結果未確認のまま離れる",
                CloseButtonText = "戻る",
                DefaultButton = ContentDialogButton.Close
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || closed || !ReferenceEquals(page, CreationView))
                return;
        }
        if (page.CreationConflict)
        {
            if (currentLedger is not null)
                NavigateWorkspace(WorkspaceScreen.HomePage);
            else if (ledgerList?.Ledgers.Count is null or 0)
            {
                ReleaseLedgerPage();
                ShowCreation(page.ReturnToList);
            }
            else
                NavigateWorkspace(WorkspaceScreen.LedgerChoicePage);
            return;
        }
        if (page.ReturnToList || page.CreationEnded || page.CreationUnknown || currentLedger is null)
            ShowListAfterCreation();
        else
            NavigateWorkspace(WorkspaceScreen.HomePage);
    }

    private async void OpenSelectedLedger(object? sender, Guid ledgerId) => await OpenLedgerAsync(ledgerId);

    private void AddFromLedgerList(object? sender, EventArgs args)
    {
        if (!closed && !busy && ReferenceEquals(sender, OrderChoices))
            ShowCreation(returnToList: true, fromManagement: ManagementPage is not null);
    }

    private async void RefreshLedgerList(object? sender, EventArgs args)
    {
        if (closed || busy || sender is not LedgerChoiceView page || !ReferenceEquals(page, OrderChoices))
            return;
        var api = connection.Api;
        await RunAsync(async () =>
        {
            var list = await api.ListLedgersAsync(lifetime.Token);
            if (!closed && ReferenceEquals(page, OrderChoices) && ReferenceEquals(api, connection.Api))
            {
                ledgerList = list;
                page.Ledgers = list.Ledgers;
                page.CanStartOrder = true;
            }
        });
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

    private async Task OpenLedgerAsync(Guid ledgerId)
    {
        if (closed || busy || ManagementDialogOpen)
            return;
        ledgerMenu?.Hide();
        if (ManagementPage is not null && currentLedger?.LedgerId == ledgerId)
            return;
        if (!await LeaveRecordEditorAsync() || !await ConfirmManagementLedgerLeaveAsync())
            return;
        await RunAsync(async () =>
    {
        var opened = await connection.Api.OpenLedgerAsync(ledgerId, lifetime.Token);
        DisplayLedger(opened);
    });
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
        if (closed || busy || ManagementDialogOpen || !await LeaveRecordEditorAsync())
            return;
        if (closed)
            return;
        ReturnFromReleasedEditor();
        ledgerMenu?.Hide();
        ledgerMenu = null;
        var page = CurrentPage;
        await RunAsync(async () =>
        {
            var choices = await connection.Api.ListLedgersAsync(lifetime.Token);
            var menu = new MenuFlyout();
            foreach (var ledger in choices.Ledgers)
            {
                var item = new MenuFlyoutItem { Text = ledger.Name };
                item.Click += async (_, _) =>
                {
                    if (ReferenceEquals(page, CurrentPage))
                        await OpenLedgerAsync(ledger.LedgerId);
                };
                menu.Items.Add(item);
            }
            menu.Items.Add(new MenuFlyoutSeparator());
            var create = new MenuFlyoutItem { Text = "＋追加" };
            create.Click += async (_, _) =>
            {
                if (closed || busy || ManagementDialogOpen || !ReferenceEquals(page, CurrentPage))
                    return;
                menu.Hide();
                if (await ConfirmManagementLedgerLeaveAsync())
                    ShowCreation();
            };
            menu.Items.Add(create);
            menu.Closed += (_, _) =>
            {
                if (ReferenceEquals(ledgerMenu, menu))
                    ledgerMenu = null;
            };
            if (ReferenceEquals(page, CurrentPage))
                ledgerMenu = menu;
        });
        if (!closed && !ManagementDialogOpen && ReferenceEquals(page, CurrentPage) &&
            WorkspaceHost.Visibility == Visibility.Visible && WorkspaceHeader.Visibility == Visibility.Visible)
            ledgerMenu?.ShowAt(LedgerSelector);
    }

}
