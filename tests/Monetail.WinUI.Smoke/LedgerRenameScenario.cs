using System.Net;
using Monetail.Domain.Ledgers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Monetail.Windows.Client.Transport;
using Monetail.WinUI.Views;
using Monetail.WinUI.Views.Ledgers;
using Monetail.WinUI.Views.Workspace;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    // 実ボタンから開いた両方の標準ダイアログを、Windowではなく現在の一覧で確認する。
    private T? LedgerDialog<T>() where T : ContentDialog
    {
        if (TransferRuntime("OrderChoices") is not LedgerChoiceView choices)
            return null;
        var field = typeof(T) == typeof(LedgerCreateDialog) ? "createDialog" :
            typeof(T) == typeof(LedgerRenameDialog) ? "renameDialog" : "deleteDialog";
        return (T?)typeof(LedgerChoiceView).GetField(field,
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(choices);
    }

    private async Task<LedgerRenameDialog> RenameReadyAsync()
    {
        await Wait(() => LedgerDialog<LedgerRenameDialog>() is LedgerRenameDialog dialog && DialogInputReady(dialog) &&
            All(dialog).OfType<Button>().Any(button => button.IsLoaded && Equals(button.Content, dialog.CloseButtonText)) &&
            Equals(TransferRuntime("busy"), false));
        return LedgerDialog<LedgerRenameDialog>()!;
    }

    private async Task CheckLedgerRenameAsync()
    {
        foreach (var managed in new[] { false, true })
        {
            using var fixture = new SyntheticConnection(saved: true) { ChoiceCount = 2, HasPreviousLedger = managed };
            if (managed)
                fixture.AllowOtherRename();
            var root = await OpenSyntheticWindow(fixture);
            await StartSyntheticAsync();
            LedgerChoiceView page;
            if (managed)
            {
                await InvokeAsync(() => Find<Button>(root, "SettingsButton"));
                await Wait(() => Visible(root, "ManagementPage") && Equals(TransferRuntime("busy"), false));
                var settings = Find<ManagementPage>(root, "ManagementPage");
                Find<NavigationView>(root, "ManagementNavigation").SelectedItem = Find<NavigationViewItem>(root, "LedgersNavigation");
                await Wait(() => settings.LedgerChoices?.Ledgers.Count == 2 && Equals(TransferRuntime("busy"), false));
                page = settings.LedgerChoices!;
            }
            else
                page = Find<LedgerChoiceView>(root, "LedgerChoicePage");
            var list = Find<ListView>(page, "LedgerChoices");
            var edit = Find<Button>(page, "EditLedgerButton");
            Check(!edit.IsEnabled, "未選択では家計簿名を編集できない");
            if (!managed)
            {
                list.SelectedIndex = 1;
                Check(!edit.IsEnabled, "選択した家計簿がViewerなら編集できない");
            }
            list.SelectedIndex = managed ? 1 : 0;
            var target = (LedgerInfo)list.SelectedItem;
            var opened = TransferRuntime("currentLedger");
            await InvokeAsync(() => edit);
            var dialog = await RenameReadyAsync();
            var input = Find<TextBox>(dialog, "RenameText");
            Check(input.Text == target.Name, "選択中の家計簿名を標準ダイアログに表示する");
            input.Text = "   ";
            await InvokeAsync(() => LedgerSwitchFooter(dialog, true));
            await Wait(() => dialog.Model.HasNameError && Equals(TransferRuntime("busy"), false));
            Check(fixture.RenameBodies.Count == 0 && input.Text == "   ", "名前の入力エラーは欄を保持してPATCHしない");
            input.Text = "  改名後  ";
            fixture.LoseRenameReply = true;
            await InvokeAsync(() => LedgerSwitchFooter(dialog, true));
            await Wait(() => dialog.Model.IsResultUnknown && Equals(TransferRuntime("busy"), false));
            Check(input.IsReadOnly && dialog.PrimaryButtonText == "再試行" && fixture.RenameBodies.Count == 1,
                "改名結果が不明なら入力を固定して明示再試行だけ許す");

            if (managed)
            {
                fixture.RejectSession = true;
                await InvokeAsync(() => LedgerSwitchFooter(dialog, true));
                await Wait(() => Visible(root, "LoginPage") && Find<Button>(root, "LoginButton").IsEnabled);
                fixture.RejectSession = false;
                fixture.CompleteLogin = true;
                var before = fixture.Requests.Count;
                await InvokeAsync(() => Find<Button>(root, "LoginButton"));
                dialog = await RenameReadyAsync();
                await fixture.CallbackTask!;
                input = Find<TextBox>(dialog, "RenameText");
                Check(input.IsReadOnly && input.Text == "  改名後  " && dialog.Model.Target.Revision == target.Revision &&
                    fixture.Requests.Skip(before).Where(x => x.StartsWith("/ledgers")).SequenceEqual(
                        new[] { "/ledgers", $"/ledgers/{target.LedgerId:D}" }) && Equals(opened, TransferRuntime("currentLedger")),
                    "同じ本人の復帰で別家計簿の個別権限を照合し、元版・未確認入力・開いていた家計簿を保つ");
            }

            var retryStart = fixture.Requests.Count;
            await InvokeAsync(() => LedgerSwitchFooter(dialog, true));
            await Wait(() => dialog.Model.IsConflicted && Equals(TransferRuntime("busy"), false));
            var reload = Find<Button>(dialog, "ReloadLedgerName");
            var targetPath = $"/ledgers/{target.LedgerId:D}";
            Check(fixture.RenameBodies.Count == 2 && fixture.RenameBodies[0] == fixture.RenameBodies[1] &&
                dialog.Model.Target.Revision == target.Revision && input.IsReadOnly && input.Text == "  改名後  " &&
                !dialog.IsPrimaryButtonEnabled && Equals(reload.Content, "入力を破棄して再読込") &&
                fixture.Requests.Skip(retryStart).SequenceEqual(new[] { targetPath }),
                "正規409で元入力・版を保持し、明示操作まで個別GETも追加PATCHもしない");
            if (!managed)
            {
                fixture.LedgerPermissionFailure = HttpStatusCode.ServiceUnavailable;
                await InvokeAsync(() => reload);
                await Wait(() => Equals(TransferRuntime("busy"), false) && dialog.Model.Notice?.Contains("再読込できません") == true);
                Check(ReferenceEquals(LedgerDialog<LedgerRenameDialog>(), dialog) && input.IsReadOnly &&
                    input.Text == "  改名後  " && fixture.RenameBodies.Count == 2, "個別GET失敗は同じダイアログと旧入力を保つ");
                fixture.LedgerPermissionFailure = null;
            }
            await InvokeAsync(() => reload);
            await Wait(() => !dialog.Model.IsConflicted && Equals(TransferRuntime("busy"), false));
            Check(input.Text == "改名後" && !input.IsReadOnly && fixture.RenameBodies.Count == 2 &&
                dialog.Model.Target.Revision != target.Revision, "個別GET成功で初期の入力状態へ戻り、自動保存しない");
            input.Text = "確定名";
            await InvokeAsync(() => LedgerSwitchFooter(dialog, true));
            await Wait(() => LedgerDialog<LedgerRenameDialog>() is null && Equals(TransferRuntime("busy"), false));
            Check(list.SelectedIndex == -1 && page.Ledgers.Single(row => row.LedgerId == target.LedgerId).Name == "確定名" &&
                Equals(opened, TransferRuntime("currentLedger")) && fixture.Requests.Skip(retryStart).SequenceEqual(
                    Enumerable.Repeat(targetPath, managed ? 3 : 4)),
                "成功は応答一覧を未選択で反映し、余分なGETや家計簿の開き直しをしない");

            if (!managed)
            {
                Check(!page.HasListDialog && page.RenameClosing.IsCompleted,
                    "保存後の解放は標準ダイアログの終了と一致し、次の改名操作を取りこぼさない");
                list.SelectedIndex = 0;
                await InvokeAsync(() => edit);
                dialog = await RenameReadyAsync();
                Find<TextBox>(dialog, "RenameText").Text = "保存未確認";
                fixture.LoseRenameReply = true;
                await InvokeAsync(() => LedgerSwitchFooter(dialog, true));
                await Wait(() => dialog.Model.IsResultUnknown && Equals(TransferRuntime("busy"), false));
                var beforeClose = fixture.Requests.Count;
                await InvokeAsync(() => LedgerSwitchFooter(dialog, false));
                await Wait(() => LedgerDialog<LedgerRenameDialog>() is null);
                Check(fixture.Requests.Count == beforeClose && page.Ledgers.First().Name == "確定名",
                    "結果未確認のまま閉じる操作は通信せず、一覧の名前を推測で置き換えない");
                await InvokeAsync(() => edit);
                dialog = await RenameReadyAsync();
                await InvokeAsync(() => LedgerSwitchFooter(dialog, true));
                await Wait(() => dialog.Model.IsConflicted && Equals(TransferRuntime("busy"), false));
                await InvokeAsync(() => LedgerSwitchFooter(dialog, false));
                await Wait(() => LedgerDialog<LedgerRenameDialog>() is null);
                Check(!edit.IsEnabled && Find<Button>(page, "LedgerOrderButton").IsEnabled &&
                    fixture.Requests.Skip(beforeClose).SequenceEqual(new[] { targetPath }),
                    "改名競合の取消後はこの行だけ再編集を停止し、自動取得しない");
                await InvokeAsync(() => Find<Button>(page, "RefreshLedgerListButton"));
                await Wait(() => Equals(TransferRuntime("busy"), false) && page.Ledgers[0].Name == "保存未確認");
                list.SelectedIndex = 0;
                Check(edit.IsEnabled && fixture.Requests.Skip(beforeClose).SequenceEqual(new[] { targetPath, "/ledgers" }),
                    "通常の一覧更新で最新行から改名でき、自動PATCHしない");
            }
            if (managed)
            {
                list.SelectedIndex = 0;
                await InvokeAsync(() => edit);
                dialog = await RenameReadyAsync();
                Find<TextBox>(dialog, "RenameText").Text = "開いている家計簿";
                await InvokeAsync(() => LedgerSwitchFooter(dialog, true));
                await Wait(() => LedgerDialog<LedgerRenameDialog>() is null && Equals(TransferRuntime("busy"), false));
                Check(Find<TextBlock>(root, "LedgerName").Text == "開いている家計簿" &&
                    Find<TextBlock>(root, "LedgerContext").Text == "開いている家計簿", "現在の家計簿の改名ではヘッダーと管理欄の両方を更新する");
                list.SelectedIndex = 0;
                await InvokeAsync(() => edit);
                dialog = await RenameReadyAsync();
                fixture.LedgerPermissions = row => row with { Role = LedgerRole.Viewer };
                fixture.LedgerPermissionFailure = HttpStatusCode.ServiceUnavailable;
                Find<TextBox>(dialog, "RenameText").Text = "権限確認中の名前";
                await InvokeAsync(() => LedgerSwitchFooter(dialog, true));
                await Wait(() => dialog.Model.NeedsPermissionCheck && Equals(TransferRuntime("busy"), false));
                await InvokeAsync(() => LedgerSwitchFooter(dialog, false));
                await Wait(() => LedgerDialog<LedgerRenameDialog>() is null);
                Check(!edit.IsEnabled && list.SelectedIndex == 0, "権限確認失敗後は閉じても同じ行の編集を再開できない");
                var deniedSettings = Find<ManagementPage>(root, "ManagementPage").ViewModel;
                Check(deniedSettings.Context.Permissions is null && !deniedSettings.Context.CanOperate &&
                    !deniedSettings.ParticipantsVisible &&
                    Find<NavigationViewItem>(root, "ParticipantsNavigation").Visibility == Visibility.Collapsed,
                    "開いている家計簿の改名拒否後に権限確認できないときは旧Admin権限と参加者入口を無効にする");
                list.SelectedIndex = 1;
                Check(edit.IsEnabled, "権限未確認の別家計簿があっても確認済みの行まで停止しない");
                fixture.LedgerPermissionFailure = null;
                var beforeRefresh = fixture.Requests.Count;
                await InvokeAsync(() => Find<Button>(page, "RefreshLedgerListButton"));
                await Wait(() => list.SelectedIndex == -1 && Equals(TransferRuntime("busy"), false));
                list.SelectedIndex = 0;
                Check(!edit.IsEnabled && fixture.Requests.Skip(beforeRefresh).SequenceEqual(new[] { "/ledgers" }),
                    "再取得は所属一覧だけを読み直し、降格した行の改名を再開しない");
            }
        }
        await CheckRenamePermissionAfterAdditionCancelAsync();
        await CheckRenameIdentityChangeAsync();
        await CheckEndedRenameDuringMembershipLoginAsync();
        await CheckEndedRenameMembershipStorageFailureAsync();
    }

    private async Task CheckRenamePermissionAfterAdditionCancelAsync()
    {
        using var fixture = new SyntheticConnection(saved: true) { ChoiceCount = 2 };
        fixture.AllowOtherRename();
        var root = await OpenSyntheticWindow(fixture);
        await StartSyntheticAsync();
        var page = Find<LedgerChoiceView>(root, "LedgerChoicePage");
        var list = Find<ListView>(page, "LedgerChoices");
        list.SelectedIndex = 0;
        await InvokeAsync(() => Find<Button>(page, "EditLedgerButton"));
        var dialog = await RenameReadyAsync();
        fixture.LedgerPermissions = row => row with { Role = LedgerRole.Viewer };
        fixture.LedgerPermissionFailure = HttpStatusCode.ServiceUnavailable;
        Find<TextBox>(dialog, "RenameText").Text = "権限未確認";
        await InvokeAsync(() => LedgerSwitchFooter(dialog, true));
        await Wait(() => dialog.Model.NeedsPermissionCheck && Equals(TransferRuntime("busy"), false));
        await InvokeAsync(() => LedgerSwitchFooter(dialog, false));
        await Wait(() => LedgerDialog<LedgerRenameDialog>() is null);
        var beforeCancel = fixture.Requests.Count;
        await StartLedgerAdditionFromListAsync(root);
        await InvokeAsync(CloseCreationButton);
        await Wait(() => CreationClosed() && Visible(root, "LedgerChoicePage") && Equals(TransferRuntime("busy"), false));
        page = Find<LedgerChoiceView>(root, "LedgerChoicePage");
        list = Find<ListView>(page, "LedgerChoices");
        Check(list.Items.Count == 2 && fixture.Requests.Count == beforeCancel,
            "改名権限確認失敗後の追加・キャンセルは旧一覧を保持し通信しない");
        list.SelectedIndex = 0;
        Check(!Find<Button>(page, "EditLedgerButton").IsEnabled,
            "一覧を再生成しても未確認の対象家計簿を改名できない");
        list.SelectedIndex = 1;
        Check(Find<Button>(page, "EditLedgerButton").IsEnabled,
            "確認済みの別家計簿の改名まで停止しない");
        fixture.LedgerPermissionFailure = null;
        fixture.LedgerPermissions = row => row with { Role = LedgerRole.Admin };
        await InvokeAsync(() => Find<Button>(page, "RefreshLedgerListButton"));
        await Wait(() => list.SelectedIndex == -1 && Equals(TransferRuntime("busy"), false));
        list.SelectedIndex = 0;
        Check(Find<Button>(page, "EditLedgerButton").IsEnabled &&
            fixture.Requests.Skip(beforeCancel).SequenceEqual(new[] { "/ledgers" }),
            "明示再取得でAdmin権限を確認した後だけ対象家計簿の改名を再開する");
    }

    private async Task CheckEndedRenameDuringMembershipLoginAsync()
    {
        using var fixture = new SyntheticConnection(saved: true) { ChoiceCount = 2 };
        fixture.AllowOtherRename();
        var root = await OpenSyntheticWindow(fixture);
        await StartSyntheticAsync();
        var page = Find<LedgerChoiceView>(root, "LedgerChoicePage");
        Find<ListView>(page, "LedgerChoices").SelectedIndex = 1;
        await InvokeAsync(() => Find<Button>(page, "EditLedgerButton"));
        var dialog = await RenameReadyAsync();
        var target = dialog.Model.Target;
        var path = $"/ledgers/{target.LedgerId:D}";
        Find<TextBox>(dialog, "RenameText").Text = "参加喪失で終了する入力";
        fixture.RemoveSecondMembership();
        fixture.RejectMembershipAfterRemoval = true;
        fixture.LedgerListGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ContentDialogClosingDeferral? closing = null;
        void HoldClosing(ContentDialog sender, ContentDialogClosingEventArgs args) => closing ??= args.GetDeferral();
        dialog.Closing += HoldClosing;
        var before = fixture.Requests.Count;
        try
        {
            await InvokeAsync(() => LedgerSwitchFooter(dialog, true));
            await Wait(() => fixture.Requests.Skip(before).Contains("/ledgers"));
            Check(page.HasListDialog && !page.RenameClosing.IsCompleted &&
                fixture.Requests.Skip(before).SequenceEqual(new[] { path, path, "/ledgers" }),
                "改名PATCHと個別GETの404で操作を終了し、ダイアログの閉鎖中に所属一覧だけを取得する");
            fixture.LedgerListGate.SetResult(true);
            await Wait(() => Visible(root, "LoginPage") && Find<Button>(root, "LoginButton").IsEnabled);
        }
        finally
        {
            dialog.Closing -= HoldClosing;
            closing?.Complete();
        }

        fixture.RejoinSecondMembership();
        fixture.RejectMembershipAfterRemoval = fixture.RejectAuthentication = false;
        fixture.CompleteLogin = true;
        before = fixture.Requests.Count;
        await InvokeAsync(() => Find<Button>(root, "LoginButton"));
        await Wait(() => Visible(root, "LedgerChoicePage") && Equals(TransferRuntime("busy"), false));
        await fixture.CallbackTask!;
        var restored = Find<LedgerChoiceView>(root, "LedgerChoicePage");
        Check(restored.Ledgers.Any(row => row.LedgerId == target.LedgerId) && restored.SelectedId is null &&
            !restored.HasListDialog && fixture.RenameBodies.Count == 1 &&
            fixture.Requests.Skip(before).Where(p => p.StartsWith("/ledgers")).SequenceEqual(new[] { "/ledgers/open-last", "/ledgers" }),
            "一覧401の後で同じ本人が再参加しても、終了した改名の旧版・旧入力・個別GET・PATCHを復元しない");
    }

    private async Task CheckEndedRenameMembershipStorageFailureAsync()
    {
        using var fixture = new SyntheticConnection(saved: true) { ChoiceCount = 2 };
        fixture.AllowOtherRename();
        var root = await OpenSyntheticWindow(fixture);
        await StartSyntheticAsync();
        var page = Find<LedgerChoiceView>(root, "LedgerChoicePage");
        var list = Find<ListView>(page, "LedgerChoices");
        list.SelectedIndex = 1;
        await InvokeAsync(() => Find<Button>(page, "EditLedgerButton"));
        var dialog = await RenameReadyAsync();
        var path = $"/ledgers/{dialog.Model.Target.LedgerId:D}";
        Find<TextBox>(dialog, "RenameText").Text = "終了する改名";
        fixture.RemoveSecondMembership();
        // 個別GETの404照合が終わり、一覧からBを除いた瞬間に保存先を読めなくする。
        // HTTPハンドラーの障害ではなく、次の所属一覧GETを準備するClientSessionのLoadで失敗する。
        var callback = list.RegisterPropertyChangedCallback(ItemsControl.ItemsSourceProperty, (_, _) =>
        {
            if (page.Ledgers.Count == 1)
                fixture.Tokens.LoadFailure = new IOException("合成の認証保存先障害");
        });
        var before = fixture.Requests.Count;
        try
        {
            await InvokeAsync(() => LedgerSwitchFooter(dialog, true));
            await Wait(() => !page.HasListDialog && Equals(TransferRuntime("busy"), false));
            var notice = Find<InfoBar>(root, "ErrorNotice");
            Check(fixture.Tokens.LoadFailure is not null && page.Ledgers.Count == 1 && page.SelectedId is null &&
                notice.IsOpen && notice.Message.Contains("保存先へのアクセスを確認") &&
                !Find<Button>(page, "LedgerOrderButton").IsEnabled &&
                Equals(Find<Button>(page, "RefreshLedgerListButton").Content, "再試行") &&
                fixture.Requests.Skip(before).SequenceEqual(new[] { path, path }),
                "終了後の一覧GETに入る保存先障害は元の編集でなく一覧に通知し、対象を戻さず再試行を待つ");
        }
        finally
        {
            list.UnregisterPropertyChangedCallback(ItemsControl.ItemsSourceProperty, callback);
            fixture.Tokens.LoadFailure = null;
        }
        await InvokeAsync(() => Find<Button>(page, "RefreshLedgerListButton"));
        await Wait(() => Equals(TransferRuntime("busy"), false) && Find<Button>(page, "LedgerOrderButton").IsEnabled);
        Check(!page.HasListDialog && fixture.RenameBodies.Count == 1 &&
            fixture.Requests.Skip(before).SequenceEqual(new[] { path, path, "/ledgers" }),
            "保存先の復旧後は明示した一覧GETだけを行い、改名や個別確認を再実行しない");
    }

    private async Task CheckRenameIdentityChangeAsync()
    {
        foreach (var changeEndpoint in new[] { false, true })
        {
            using var fixture = new SyntheticConnection(saved: true) { ChoiceCount = 2 };
            var root = await OpenSyntheticWindow(fixture);
            await StartSyntheticAsync();
            var page = Find<LedgerChoiceView>(root, "LedgerChoicePage");
            Find<ListView>(page, "LedgerChoices").SelectedIndex = 0;
            await InvokeAsync(() => Find<Button>(page, "EditLedgerButton"));
            var dialog = await RenameReadyAsync();
            Find<TextBox>(dialog, "RenameText").Text = "元の本人の入力";
            fixture.RejectSession = true;
            await InvokeAsync(() => LedgerSwitchFooter(dialog, true));
            await Wait(() => Visible(root, "LoginPage") && Find<Button>(root, "LoginButton").IsEnabled);
            fixture.RejectSession = false;
            var before = fixture.Requests.Count;
            if (changeEndpoint)
            {
                fixture.Settings.Save(Monetail.Windows.Authentication.ApiEndpoint.Parse("https://other.example.test/"));
                fixture.Tokens.Current = new("synthetic-access", "synthetic-refresh", DateTimeOffset.UtcNow.AddMinutes(10));
                await StartSyntheticAsync(reloadSettings: true);
            }
            else
            {
                fixture.AccountId = Guid.NewGuid();
                fixture.CompleteLogin = true;
                await InvokeAsync(() => Find<Button>(root, "LoginButton"));
                await Wait(() => Visible(root, "LedgerChoicePage") && Equals(TransferRuntime("busy"), false));
                await fixture.CallbackTask!;
            }
            Check(LedgerDialog<LedgerRenameDialog>() is null && TransferRuntime("renameRecovery") is null &&
                !ReferenceEquals(page, Find<LedgerChoiceView>(root, "LedgerChoicePage")) &&
                fixture.Requests.Skip(before).Where(path => path.StartsWith("/ledgers")).SequenceEqual(new[] { "/ledgers/open-last", "/ledgers" })
                && fixture.RenameBodies.Count == 0, changeEndpoint ? "別接続先には家計簿名の編集を引き継がない" :
                "別本人には家計簿名の編集を引き継がず通常の起動へ戻る");
        }
    }
}
