using Monetail.Domain.Ledgers;
using Monetail.WinUI.Input;
using Monetail.Windows.Presentation.Management;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Monetail.Windows.Client.Transport;
using Windows.ApplicationModel.DataTransfer;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    private async Task CheckParticipantsAndInvitations()
    {
        using (var fixture = new SyntheticConnection(saved: true))
        {
            var server = new ParticipantsServer(fixture.AccountId);
            fixture.HasPreviousLedger = true;
            fixture.ParticipantsHandler = server.HandleAsync;
            fixture.PeopleHandler = server.PeopleAsync;
            fixture.LedgerPermissions = ledger => ledger with { Role = server.Deny ? LedgerRole.Viewer : LedgerRole.Admin, MyPersonId = server.OwnPersonId };
            var root = await OpenSyntheticWindow(fixture);
            await StartSyntheticAsync();
            await InvokeAsync(() => Find<Button>(root, "SettingsButton"));
            await Settle();
            var navigation = Find<NavigationView>(root, "ManagementNavigation");
            Check(Find<NavigationViewItem>(root, "ParticipantsNavigation").Visibility == Visibility.Visible, "家計簿管理者に参加者管理の入口を表示");
            navigation.SelectedItem = Find<NavigationViewItem>(root, "ParticipantsNavigation");
            var list = Find<ListView>(root, "ParticipantsList");
            await Wait(() => list.Items.Count == 2);
            Check(((ParticipantRow)list.Items[0]).Member.AccountId == fixture.AccountId && ((ParticipantRow)list.Items[1]).Member.AccountId == server.Other.AccountId,
                "参加者はAPIの本人先頭の配列順で表示する");
            await Settle();
            Check(All(list).OfType<TextBlock>().All(text => !text.Text.Contains(fixture.AccountId.ToString(), StringComparison.OrdinalIgnoreCase)), "一覧の同名アカウントに内部IDを表示しない");
            var own = (ParticipantRow)list.Items[0];
            Check(own.Name == "同じ名前（本人）" && own.Person == "父" && ((ParticipantRow)list.Items[1]).Name == "同じ名前", "一覧は受信した表示名を使い、本人だけに注記を付ける");
            var editButton = Find<Button>(root, "EditParticipantButton");
            var excludeButton = Find<Button>(root, "ExcludeParticipantButton");
            Check(list.SelectionMode == ListViewSelectionMode.Single && list.SelectedItem is null &&
                !editButton.IsEnabled && !excludeButton.IsEnabled && Find<Button>(root, "OpenInvitationsButton").IsEnabled &&
                !All(list).OfType<Button>().Any(), "参加者一覧は単一選択。未選択時は上部の招待だけ有効、行ボタンなし");
            list.SelectedItem = own;
            await Wait(() => editButton.IsEnabled && !excludeButton.IsEnabled);
            Check(list.SelectedItem == own && !excludeButton.IsEnabled, "本人は選択して編集できるが除外はできない");
            await OpenParticipantAsync(root, list, fixture.AccountId);
            await Wait(() => ManagementDialogInputReady(root, "ParticipantDialog"));
            await Settle();
            Check(Find<TextBlock>(root, "ParticipantName").Text == "同じ名前", "編集ダイアログは受信した表示名を表示");
            Check(Find<ComboBox>(root, "ParticipantRole").Visibility == Visibility.Collapsed && Find<TextBlock>(root, "ParticipantOwnRole").Text.Contains("管理者"), "本人の役割は読み取り専用");
            await InvokeAsync(() => Find<Button>(root, "RecordButton"));
            Check(Find<FrameworkElement>(root, "ManagementPage").Visibility == Visibility.Visible, "参加者ダイアログ中は背後の遷移を抑止");
            Find<ComboBox>(root, "ParticipantPerson").SelectedIndex = 0;
            await InvokeAsync(() => ParticipantDialogAction(root, "ParticipantDialog", true));
            await Wait(() => ParticipantEditorClosed(root));
            Check(server.OwnPersonCleared && list.SelectedItem is null, "未選択に戻り、本人の人物対応だけは編集・解除でき、役割は送らない");
            async Task ChangeOwnPerson(int index)
            {
                await OpenParticipantAsync(root, list, fixture.AccountId);
                await Wait(() => !ParticipantEditorClosed(root));
                await Settle();
                Find<ComboBox>(root, "ParticipantPerson").SelectedIndex = index;
                await InvokeAsync(() => ParticipantDialogAction(root, "ParticipantDialog", true));
                await Wait(() => ParticipantEditorClosed(root));
            }
            await ChangeOwnPerson(1);
            var beforeEdit = fixture.Requests.Count;
            await OpenParticipantAsync(root, list, server.Other.AccountId);
            await Wait(() => !ParticipantEditorClosed(root)); await Settle();
            ComboBox role() => Find<ComboBox>(root, "ParticipantRole"); ComboBox person() => Find<ComboBox>(root, "ParticipantPerson");
            Check(fixture.Requests.Count == beforeEdit && person().Items.OfType<ComboBoxItem>().Any(item => item.Tag is ParticipantPersonChoice { IsSelectable: false }), "編集開始は通信せず、取得済みの全人物のうち他者に対応済みの候補を無効化");
            var unavailable = person().Items.OfType<ComboBoxItem>().First(item => item.Tag is ParticipantPersonChoice { IsSelectable: false });
            person().IsDropDownOpen = true;
            await Wait(() => person().ContainerFromItem(unavailable) is ComboBoxItem { IsLoaded: true });
            Check(person().ContainerFromItem(unavailable) is ComboBoxItem { IsEnabled: false },
                "対応済み人物は表示用データだけでなく実際のComboBoxItemも選択不可にする");
            person().IsDropDownOpen = false;
            role().SelectedIndex = 2; person().SelectedIndex = 0;
            server.Conflict = true;
            var reads = server.ListReads;
            var peopleReads = server.PeopleReads;
            await InvokeAsync(() => ParticipantDialogAction(root, "ParticipantDialog", true));
            await Wait(() => Find<InfoBar>(root, "ParticipantConflict").IsOpen);
            Check(role().SelectedIndex == 2 && person().SelectedIndex == 0 && !ParticipantDialogAction(root, "ParticipantDialog", true).IsEnabled && server.ListReads == reads,
                "更新版競合は未保存入力と元の版を保持し、追加GETや自動上書きをしない");
            Check(!role().IsEnabled && !person().IsEnabled && Find<InfoBar>(root, "ParticipantConflict").Message.Contains("未保存の入力を破棄"),
                "競合した行だけ読取専用とし、InfoBarで再読込時の入力破棄を説明する");
            await InvokeAsync(() => Find<Button>(root, "ReloadParticipant"));
            await Wait(() => !Find<InfoBar>(root, "ParticipantConflict").IsOpen &&
                ParticipantDialogAction(root, "ParticipantDialog", true).IsEnabled);
            Check(role().SelectedIndex == 1 && person().SelectedIndex == 2 && server.ListReads == reads + 1 && server.PeopleReads == peopleReads + 1, "明示的な最新読込で参加者一覧・人物マスタを再取得し入力と更新版を切替");
            reads = server.ListReads;
            var latestRevision = server.Other.Revision;
            await InvokeAsync(() => ParticipantDialogAction(root, "ParticipantDialog", true));
            await Wait(() => ParticipantEditorClosed(root));
            Check(server.LastRevision == latestRevision && server.ListReads == reads && list.Items.Count == 2, "保存の成功一覧を使い追加GETなしで戻る");

            await ChangeOwnPerson(0);
            await OpenParticipantAsync(root, list, server.Other.AccountId);
            await Wait(() => !ParticipantEditorClosed(root)); await Settle();
            role().SelectedIndex = 2; person().SelectedIndex = 1;
            server.AssignConflict = true;
            reads = server.ListReads;
            await InvokeAsync(() => ParticipantDialogAction(root, "ParticipantDialog", true));
            await Wait(() => Find<TextBlock>(root, "ParticipantPersonError").Visibility == Visibility.Visible);
            await Wait(() => Find<ContentDialog>(root, "ParticipantDialog").IsEnabled && server.ListReads == reads + 1);
            Check(role().SelectedIndex == 2 && person().SelectedIndex == 1 && person().SelectedItem is ComboBoxItem { IsEnabled: false } &&
                !ParticipantDialogAction(root, "ParticipantDialog", true).IsEnabled, "人物対応の重複は参加者一覧を再取得し、元入力を保持して選び直しまで保存不可");
            person().SelectedIndex = 0;
            server.FailWrite = true;
            await InvokeAsync(() => ParticipantDialogAction(root, "ParticipantDialog", true));
            await Wait(() => Find<InfoBar>(root, "ParticipantError").IsOpen);
            Check(role().SelectedIndex == 2 && !ParticipantEditorClosed(root), "通信失敗はダイアログに表示し入力を保持");
            server.FailWrite = false;
            await InvokeAsync(() => ParticipantDialogAction(root, "ParticipantDialog", false)); await Wait(() => ParticipantEditorClosed(root));

            // 選択後に別の操作で削除された未使用人物を、人物不在400として返す。
            server.MissingPerson = true;
            await OpenParticipantAsync(root, list, server.Other.AccountId);
            await Wait(() => !ParticipantEditorClosed(root)); await Settle();
            role().SelectedIndex = 2;
            person().SelectedItem = person().Items.OfType<ComboBoxItem>().Single(item =>
                item.Tag is ParticipantPersonChoice choice && choice.PersonId == server.VanishingPersonId);
            var missingRevision = server.Other.Revision;
            reads = server.ListReads;
            peopleReads = server.PeopleReads;
            await InvokeAsync(() => ParticipantDialogAction(root, "ParticipantDialog", true));
            await Wait(() => Find<TextBlock>(root, "ParticipantPersonError").Visibility == Visibility.Visible &&
                Find<ContentDialog>(root, "ParticipantDialog").IsEnabled && server.PeopleReads == peopleReads + 1 &&
                person().SelectedItem is ComboBoxItem { IsEnabled: false });
            Check(server.ListReads == reads && server.PeopleReads == peopleReads + 1 && role().SelectedIndex == 2 &&
                person().SelectedItem is ComboBoxItem { IsEnabled: false, Tag: ParticipantPersonChoice { IsSelectable: false } missingChoice } &&
                missingChoice.PersonId == server.VanishingPersonId && !ParticipantDialogAction(root, "ParticipantDialog", true).IsEnabled &&
                server.LastRevision == missingRevision, "人物不在400は人物GETだけで候補を更新し、元入力・版を保持して保存を停止する");
            person().SelectedIndex = 0;
            await WaitParticipantDialogReady(root);
            await InvokeAsync(() => ParticipantDialogAction(root, "ParticipantDialog", true));
            await Wait(() => ParticipantEditorClosed(root));
            Check(server.LastRevision == missingRevision && server.Other.Role == LedgerRole.Admin &&
                server.Other.PersonId is null && server.ListReads == reads && server.PeopleReads == peopleReads + 1,
                "人物不在後の明示選び直しは元の更新版と役割を送信し、成功一覧を反映する");

            await OpenParticipantAsync(root, list, server.Other.AccountId, exclude: true);
            await Wait(() => !ParticipantEditorClosed(root)); await Settle();
            Check(Find<ContentDialog>(root, "ParticipantDialog").DefaultButton == ContentDialogButton.Close && server.Exclusions == 0, "除外は対象名を確認しキャンセルを既定にする");
            reads = server.ListReads;
            server.Conflict = true;
            await InvokeAsync(() => ParticipantDialogAction(root, "ParticipantDialog", true));
            await Wait(() => Find<InfoBar>(root, "ParticipantConflict").IsOpen);
            Check(server.Exclusions == 0 && server.ListReads == reads && !ParticipantDialogAction(root, "ParticipantDialog", true).IsEnabled,
                "除外競合だけでは追加GETせず、古い版での除外を停止する");
            await InvokeAsync(() => Find<Button>(root, "ReloadParticipant"));
            await WaitParticipantDialogReady(root);
            Check(server.Exclusions == 0 && server.ListReads == reads + 1 && !Find<InfoBar>(root, "ParticipantConflict").IsOpen,
                "InfoBarの明示操作で一覧を再取得して最新の確認に戻り、自動除外しない");
            await InvokeAsync(() => ParticipantDialogAction(root, "ParticipantDialog", true));
            await Wait(() => ParticipantEditorClosed(root));
            Check(list.Items.Count == 1 && list.SelectedItem is null && server.Exclusions == 1 && server.ListReads == reads + 1,
                "最新の確認で除外を選んだときだけ実行し、成功一覧で戻る");

            await InvokeAsync(() => Find<Button>(root, "OpenInvitationsButton"));
            var invitations = Find<ListView>(root, "InvitationsList");
            await Wait(() => invitations.Items.Count == 2);
            await Settle();
            Check(Find<Grid>(root, "InvitationsContent").Visibility == Visibility.Visible && Find<Grid>(root, "ParticipantsContent").Visibility == Visibility.Collapsed,
                "招待は別Windowやダイアログではなく右ペインの専用画面");
            Check(((LedgerInvitationRow)invitations.Items[0]).Invitation.CreatedAtUtc > ((LedgerInvitationRow)invitations.Items[1]).Invitation.CreatedAtUtc, "招待は新しい発行を上に表示");
            var newest = ((LedgerInvitationRow)invitations.Items[0]).Invitation;
            var replace = Find<Button>(root, "ReissueInvitationButton");
            var cancel = Find<Button>(root, "CancelInvitationButton");
            Check(invitations.SelectionMode == ListViewSelectionMode.Single && !replace.IsEnabled && !cancel.IsEnabled &&
                !All(invitations).OfType<Button>().Any(button => Equals(button.Content, "コピー")), "未選択の一覧は再発行と取消が無効で、既存リンクをコピーできない");
            var inviteReads = server.InvitationReads;
            server.LoseCreation = true;
            invitations.SelectedIndex = 0;
            await InvokeAsync(() => replace);
            await Wait(() => ManagementDialogInputReady(root, "InvitationReissueDialog"));
            Check(server.CreatedCount == 0, "旧リンクの無効化は再発行を明示確定するまで開始しない");
            await InvokeAsync(() => ParticipantDialogAction(root, "InvitationReissueDialog", true));
            await Wait(() => Find<InfoBar>(root, "InvitationNotice").IsOpen);
            Check(invitations.Items.Count == 2 && server.InvitationReads == inviteReads, "招待発行の応答喪失は自動再取得せず再試行を案内");
            await InvokeAsync(() => Find<Button>(root, "IssueInvitationButton"));
            await Wait(() => server.CreateRequests.Count == 2 && Find<InfoBar>(root, "InvitationNotice").Message.Contains("必要に応じて再発行", StringComparison.Ordinal));
            Check(invitations.Items.Count == 2 && invitations.SelectedItem is null &&
                invitations.Items.Cast<LedgerInvitationRow>().All(row => row.Invitation.InvitationId != newest.InvitationId) &&
                !ManagementDialogVisible(root, "InvitationUrlDialog") && server.ReplaceRequests.All(id => id == newest.InvitationId),
                "同じ再発行の明示再試行は元の対象を保持し、200でURLを表示せず選択を解除");
            Check(server.CreateRequests.Count == 2 && server.CreateRequests[0] == server.CreateRequests[1] && server.CreatedCount == 1 && server.InvitationReads == inviteReads,
                "応答喪失後の発行は同じ要求IDでリンクを重複作成せず応答一覧を使用");
            await InvokeAsync(() => Find<Button>(root, "IssueInvitationButton"));
            await Wait(() => invitations.Items.Count == 3 && ManagementDialogInputReady(root, "InvitationUrlDialog"));
            Check(server.CreateRequests[2] != server.CreateRequests[1], "次の新規招待発行は新しい要求ID");
            newest = ((LedgerInvitationRow)invitations.Items[0]).Invitation;
            var urlDialog = Find<ContentDialog>(root, "InvitationUrlDialog");
            Check(Equals(urlDialog.Content, ParticipantsServer.Url(newest.InvitationId)), "201だけに当該招待URLを表示");
            await InvokeAsync(() => ParticipantDialogAction(root, "InvitationUrlDialog", true));
            Check(await Clipboard.GetContent().GetTextAsync() == ParticipantsServer.Url(newest.InvitationId), "表示中の招待リンクだけを明示コピー");
            await InvokeAsync(() => ParticipantDialogAction(root, "InvitationUrlDialog", false));
            await Wait(() => ManagementDialogClosed(root, "InvitationUrlDialog") && urlDialog.Content is null);
            invitations.SelectedIndex = 0;
            await InvokeAsync(() => cancel);
            await Wait(() => Find<StackPanel>(root, "InvitationCancelContent").Visibility == Visibility.Visible); await Settle();
            Check(server.CancelCount == 0, "招待取消は確認するまでAPIを呼ばない");
            await InvokeAsync(() => ParticipantDialogAction(root, "InvitationCancelDialog", true));
            await Wait(() => !ManagementDialogVisible(root, "InvitationCancelDialog"));
            Check(invitations.Items.Count == 2 && server.CancelCount == 1 && server.InvitationReads == inviteReads, "招待取消は成功応答の一覧を反映");
            invitations.SelectedIndex = 0;
            var missingId = ((LedgerInvitationRow)invitations.SelectedItem).Invitation.InvitationId;
            var remainingId = ((LedgerInvitationRow)invitations.Items[1]).Invitation.InvitationId;
            await InvokeAsync(() => cancel);
            await Wait(() => ManagementDialogInputReady(root, "InvitationCancelDialog"));
            // 確認を開いた後、別の管理者が同じ招待を取り消す。
            server.RemoveInvitation(missingId);
            var beforeMissingCancel = fixture.Requests.Count;
            var cancelCount = server.CancelCount;
            await InvokeAsync(() => ParticipantDialogAction(root, "InvitationCancelDialog", true));
            await Wait(() => ManagementDialogClosed(root, "InvitationCancelDialog") &&
                InvokeTargetReady(Find<Button>(root, "IssueInvitationButton")));
            var invitationPath = fixture.LedgerDetailsPath + "/invitations";
            Check(fixture.Requests.Skip(beforeMissingCancel).Where(path => path == fixture.LedgerDetailsPath ||
                    path.StartsWith(invitationPath, StringComparison.Ordinal)).SequenceEqual(
                    [$"{invitationPath}/{missingId:D}", fixture.LedgerDetailsPath, invitationPath]),
                "取消404は対象へのDELETE、Adminの権限確認GET、有効な招待の一覧GETの順で処理する");
            Check(invitations.Items.Count == 1 && ((LedgerInvitationRow)invitations.Items[0]).Invitation.InvitationId == remainingId &&
                invitations.SelectedItem is null && !cancel.IsEnabled && !replace.IsEnabled &&
                Find<InfoBar>(root, "InvitationNotice").Message.Contains("取消対象", StringComparison.Ordinal) &&
                server.CancelCount == cancelCount + 1,
                "取消対象不在は残る招待の一覧に更新し、選択を解除して対象を取り消し直さない");
            await CheckInvitationRecoveryAndLeave(root, fixture, server, invitations);
        }
        // 権限拒否は再取得せず、閉じた後の参加者管理への入口を隠す。
        using (var fixture = new SyntheticConnection(saved: true))
        {
            var server = new ParticipantsServer(fixture.AccountId); fixture.HasPreviousLedger = true; fixture.ParticipantsHandler = server.HandleAsync; fixture.PeopleHandler = server.PeopleAsync;
            fixture.LedgerPermissions = ledger => ledger with { Role = server.Deny ? LedgerRole.Viewer : LedgerRole.Admin, MyPersonId = server.OwnPersonId };
            var root = await OpenSyntheticWindow(fixture); await StartSyntheticAsync(); await InvokeAsync(() => Find<Button>(root, "SettingsButton")); await Settle();
            Find<NavigationView>(root, "ManagementNavigation").SelectedItem = Find<NavigationViewItem>(root, "ParticipantsNavigation");
            var list = Find<ListView>(root, "ParticipantsList"); await Wait(() => list.Items.Count == 2); await Settle();
            await OpenParticipantAsync(root, list, server.Other.AccountId); await Wait(() => !ParticipantEditorClosed(root)); await Settle();
            Find<ComboBox>(root, "ParticipantRole").SelectedIndex = 1; server.Deny = true; var reads = server.ListReads;
            await InvokeAsync(() => ParticipantDialogAction(root, "ParticipantDialog", true));
            await Wait(() => Find<InfoBar>(root, "ParticipantError").IsOpen);
            Check(!ParticipantDialogAction(root, "ParticipantDialog", true).IsEnabled && Find<ComboBox>(root, "ParticipantRole").SelectedIndex == 1 &&
                Find<ComboBox>(root, "ParticipantPerson").Items.Count == 1 && !Find<ComboBox>(root, "ParticipantPerson").IsEnabled && server.ListReads == reads &&
                fixture.Requests.Count(path => path == fixture.LedgerDetailsPath) == 1,
                "個別GETで降格を確認し、参加者を再取得せず入力を保持して保存を止める");
            await InvokeAsync(() => ParticipantDialogAction(root, "ParticipantDialog", false)); await Wait(() => ParticipantEditorClosed(root));
            var returnedHome = Visible(root, "HomePage");
            await InvokeAsync(() => Find<Button>(root, "SettingsButton"));
            await Wait(() => Visible(root, "ManagementPage") && Equals(TransferRuntime("busy"), false));
            Check(returnedHome && Find<NavigationViewItem>(root, "ParticipantsNavigation").Visibility == Visibility.Collapsed,
                "権限喪失後は管理画面から閉じて再入場不可");
        }
        await CheckCommittedParticipantWrite(shortcut: false);
        await CheckCommittedParticipantWrite(shortcut: true);
        await CheckMissingParticipantAsync(exclude: false);
        await CheckMissingParticipantAsync(exclude: true);
        foreach (var route in new[] { "retry", "abandon", "ledger-list", "url", "demotion", "removed", "removed-401", "removed-401-other", "ended-demotion", "ended-removed-401" })
            await CheckInvitationNoticeAsync(route);
    }

    private async Task CheckMissingParticipantAsync(bool exclude)
    {
        using var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true };
        var server = new ParticipantsServer(fixture.AccountId);
        fixture.ParticipantsHandler = server.HandleAsync;
        fixture.PeopleHandler = server.PeopleAsync;
        fixture.LedgerPermissions = ledger => ledger with { Role = LedgerRole.Admin, MyPersonId = server.OwnPersonId };
        var root = await OpenSyntheticWindow(fixture);
        await StartSyntheticAsync();
        await InvokeAsync(() => Find<Button>(root, "SettingsButton"));
        await Settle();
        Find<NavigationView>(root, "ManagementNavigation").SelectedItem = Find<NavigationViewItem>(root, "ParticipantsNavigation");
        var list = Find<ListView>(root, "ParticipantsList");
        await Wait(() => list.Items.Count == 2);
        await OpenParticipantAsync(root, list, server.Other.AccountId, exclude);
        await WaitParticipantDialogReady(root);
        if (!exclude)
            Find<ComboBox>(root, "ParticipantRole").SelectedIndex = 1;
        server.TargetGone = true;
        var before = fixture.Requests.Count;
        var listReads = server.ListReads;
        await InvokeAsync(() => ParticipantDialogAction(root, "ParticipantDialog", true));
        await Wait(() => list.Items.Count == 1 && Find<InfoBar>(root, "ParticipantError").Message.Contains("除外されています"));
        Check(list.SelectedItem is null && !ParticipantDialogAction(root, "ParticipantDialog", true).IsEnabled &&
            (exclude || Find<ComboBox>(root, "ParticipantRole").SelectedIndex == 1) &&
            fixture.Requests.Skip(before).Count(path => path == fixture.LedgerDetailsPath) == 1 &&
            server.ListReads == listReads + 1 && server.Writes == 1,
            "対象404は家計簿権限を確認して参加者を再取得し、入力・確認対象を保って再送を停止する");
        await InvokeAsync(() => ParticipantDialogAction(root, "ParticipantDialog", false));
        await Wait(() => ParticipantEditorClosed(root));
        Check(list.SelectedItem is null && !Find<Button>(root, "EditParticipantButton").IsEnabled &&
            Find<Button>(root, "OpenInvitationsButton").IsEnabled && server.Writes == 1,
            "参加解除と誤認せず、対象が消えた一覧を未選択で表示する");
    }

    private async Task CheckCommittedParticipantWrite(bool shortcut)
    {
        using var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true };
        var server = new ParticipantsServer(fixture.AccountId);
        fixture.ParticipantsHandler = server.HandleAsync;
        fixture.PeopleHandler = server.PeopleAsync;
        fixture.LedgerPermissions = ledger => ledger with { Role = LedgerRole.Admin, MyPersonId = server.OwnPersonId };
        var root = await OpenSyntheticWindow(fixture);
        await StartSyntheticAsync();
        await InvokeAsync(() => Find<Button>(root, "SettingsButton"));
        await Settle();
        Find<NavigationView>(root, "ManagementNavigation").SelectedItem = Find<NavigationViewItem>(root, "ParticipantsNavigation");
        var list = Find<ListView>(root, "ParticipantsList");
        await Wait(() => list.Items.Count == 2);
        await OpenParticipantAsync(root, list, server.Other.AccountId);
        await WaitParticipantDialogReady(root);
        var role = Find<ComboBox>(root, "ParticipantRole");
        role.SelectedIndex = 1;
        var reads = server.ListReads;
        server.JoinDuringWrite = server.FailPeople = true;
        if (shortcut)
        {
            role.Focus(FocusState.Programmatic);
            await Settle();
            var dialog = Find<ContentDialog>(root, "ParticipantDialog");
            var keyboard = (FormKeyboard)dialog.GetType().GetField("keyboard",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(dialog)!;
            await (keyboard.HandleEnter(true, false) ?? throw new InvalidOperationException("Ctrl+Enterで保存を開始できません。"));
        }
        else
            await InvokeAsync(() => ParticipantDialogAction(root, "ParticipantDialog", true));

        await Wait(() => ParticipantEditorClosed(root) && InvokeTargetReady(Find<Button>(root, "RetryParticipantsButton")));
        var personReads = server.PeopleReads;
        Check(server.Writes == 1 && server.Other.Role == LedgerRole.Editor && server.ListReads == reads,
            $"{(shortcut ? "Ctrl+Enter" : "保存ボタン")}：保存後の人物取得失敗で確定済みの編集に戻らない");
        server.FailPeople = false;
        await InvokeAsync(() => Find<Button>(root, "RetryParticipantsButton"));
        await Wait(() => list.Items.Count == 3 && Find<Button>(root, "RetryParticipantsButton").Visibility == Visibility.Collapsed);
        Check(server.Writes == 1 && server.ListReads == reads && server.PeopleReads == personReads + 1 &&
            list.Items.Cast<ParticipantRow>().Any(row => row.Person == "新しい人物"),
            "明示再試行は失敗した人物GETだけを行い、保存応答の参加者を反映する");
    }

    private async Task CheckInvitationRecoveryAndLeave(FrameworkElement root, SyntheticConnection fixture, ParticipantsServer server, ListView invitations)
    {
        var issue = Find<Button>(root, "IssueInvitationButton");
        var retry = Find<Button>(root, "RetryInvitationsButton");
        var back = Find<Button>(root, "BackToParticipantsButton");
        var invitationCount = invitations.Items.Count;
        var reads = server.InvitationReads;
        server.LoseCreation = true;
        await InvokeAsync(() => issue);
        await Wait(() => Equals(issue.Content, "再試行") && InvokeTargetReady(issue));
        server.RejectInvitationReplay = server.FailInvitationRead = true;
        fixture.LedgerPermissionFailure = HttpStatusCode.ServiceUnavailable;
        var confirmationReads = fixture.Requests.Count(path => path == fixture.LedgerDetailsPath);
        await InvokeAsync(() => issue);
        await Wait(() => InvokeTargetReady(retry));
        var writes = server.CreateRequests.Count;
        Check(issue.Visibility == Visibility.Collapsed && server.InvitationReads == reads &&
            fixture.Requests.Count(path => path == fixture.LedgerDetailsPath) == confirmationReads + 1,
            "招待の再送404後に権限確認が失敗すると発行を止め、権限確認の再試行を示す");
        fixture.LedgerPermissionFailure = null;
        await InvokeAsync(() => retry);
        await Wait(() => InvokeTargetReady(retry) && server.InvitationReads == reads + 1 &&
            Equals(TransferRuntime("busy"), false));
        Check(server.CreateRequests.Count == writes &&
            fixture.Requests.Count(path => path == fixture.LedgerDetailsPath) == confirmationReads + 2 &&
            Find<InfoBar>(root, "InvitationNotice").Message.Contains("元の発行結果は未確認", StringComparison.Ordinal),
            "Adminの再確認後は元の招待発行を再送せず、結果未確認のまま終了して一覧を取得する");
        Check(invitations.Items.Count == invitationCount && !issue.IsEnabled && server.InvitationReads == reads + 1 &&
            !Find<Button>(root, "CancelInvitationButton").IsEnabled,
            "招待一覧再取得失敗は既存一覧を保持し、発行と取消を停止する");
        server.RejectInvitationReplay = server.FailInvitationRead = false;
        await InvokeAsync(() => retry);
        await Wait(() => retry.Visibility == Visibility.Collapsed && InvokeTargetReady(issue));
        Check(server.InvitationReads == reads + 2 && server.CreateRequests.Count == writes && invitations.Items.Count == invitationCount + 1,
            "明示再試行は招待一覧GETだけを実行し、取得後に発行を再開できる");

        server.LoseCreation = true;
        await InvokeAsync(() => issue);
        await Wait(() => Equals(issue.Content, "再試行") && InvokeTargetReady(issue));
        var replayId = server.CreateRequests[^1];
        var replayReads = server.InvitationReads;
        server.ReplayStateProblem = "invitation_expired";
        await InvokeAsync(() => issue);
        await Wait(() => Equals(issue.Content, "新しい招待リンクを発行") && InvokeTargetReady(issue));
        Check(server.CreateRequests.Count == writes + 2 && server.CreateRequests[^1] == replayId &&
            server.InvitationReads == replayReads + 1 &&
            Find<InfoBar>(root, "InvitationNotice").Message.Contains("期限切れ", StringComparison.Ordinal) &&
            Find<InfoBar>(root, "InvitationNotice").Message.Contains("元の発行結果は未確認", StringComparison.Ordinal),
            "招待の再送で期限切れ409を受けると同じ要求を結果未確認で終了し、一覧だけを更新する");
        server.ReplayStateProblem = null;
        writes = server.CreateRequests.Count;

        server.LoseCreation = true;
        await InvokeAsync(() => issue);
        await Wait(() => Equals(issue.Content, "再試行") && InvokeTargetReady(issue));
        var abandoned = server.CreateRequests[^1];
        var participantReads = server.ListReads;
        await InvokeAsync(() => back);
        await Wait(() => ManagementDialogInputReady(root, "InvitationLeaveDialog"));
        var dialog = Find<ContentDialog>(root, "InvitationLeaveDialog");
        Check(dialog.DefaultButton == ContentDialogButton.Close && dialog.CloseButtonText == "結果の確認に戻る",
            "招待の結果不明時は離脱確認で元の画面へ戻る操作を既定にする");
        await InvokeAsync(() => ParticipantDialogAction(root, "InvitationLeaveDialog", false));
        await Wait(() => ManagementDialogClosed(root, "InvitationLeaveDialog") && InvokeTargetReady(issue));
        Check(Equals(issue.Content, "再試行") && server.CreateRequests[^1] == abandoned, "離脱取消は同じ要求を保持する");
        await InvokeAsync(() => back);
        await Wait(() => ManagementDialogInputReady(root, "InvitationLeaveDialog"));
        await InvokeAsync(() => ParticipantDialogAction(root, "InvitationLeaveDialog", true));
        await Wait(() => Find<Grid>(root, "ParticipantsContent").Visibility == Visibility.Visible);
        Check(server.ListReads == participantReads, "離脱確定では取得済みの参加者一覧に戻る");
        await InvokeAsync(() => Find<Button>(root, "OpenInvitationsButton"));
        await Wait(() => Find<Grid>(root, "InvitationsContent").Visibility == Visibility.Visible);
        var reopenedIssue = Find<Button>(root, "IssueInvitationButton");
        await InvokeAsync(() => reopenedIssue);
        await Wait(() => server.CreateRequests.Count == writes + 2 && ManagementDialogInputReady(root, "InvitationUrlDialog"));
        await InvokeAsync(() => ParticipantDialogAction(root, "InvitationUrlDialog", false));
        await Wait(() => ManagementDialogClosed(root, "InvitationUrlDialog"));
        Check(server.CreateRequests[^1] != abandoned, "再入場後の発行は破棄した要求IDを使わない");
    }

    private async Task CheckSavedParticipantPermissionLoginAsync()
    {
        using var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true };
        var server = new ParticipantsServer(fixture.AccountId);
        fixture.PeopleHandler = server.PeopleAsync;
        fixture.ParticipantsHandler = async (request, token) =>
        {
            var response = await server.HandleAsync(request, token);
            if (request.Method == HttpMethod.Patch && response.IsSuccessStatusCode)
                fixture.RejectSession = true;
            return response;
        };
        fixture.LedgerPermissions = ledger => ledger with { Role = LedgerRole.Admin, MyPersonId = server.OwnPersonId };
        var root = await OpenSyntheticWindow(fixture);
        await StartSyntheticAsync();
        await InvokeAsync(() => Find<Button>(root, "SettingsButton"));
        await Settle();
        Find<NavigationView>(root, "ManagementNavigation").SelectedItem = Find<NavigationViewItem>(root, "ParticipantsNavigation");
        var list = Find<ListView>(root, "ParticipantsList");
        await Wait(() => list.Items.Count == 2);
        await OpenParticipantAsync(root, list, server.Other.AccountId);
        await WaitParticipantDialogReady(root);
        Find<ComboBox>(root, "ParticipantRole").SelectedIndex = 1;
        var reads = server.ListReads;
        await InvokeAsync(() => ParticipantDialogAction(root, "ParticipantDialog", true));
        await Wait(() => Visible(root, "LoginPage") && ParticipantEditorClosed(root));
        Check(server.Writes == 1 && server.Other.Role == LedgerRole.Editor,
            "参加者の保存ボタンからPATCHが成功し、直後の権限確認で認証が切れたときは再ログインへ進む");
        fixture.RejectSession = false;
        fixture.CompleteLogin = true;
        await InvokeAsync(() => Find<Button>(root, "LoginButton"));
        await Wait(() => Visible(root, "ManagementPage") && !Equals(TransferRuntime("busy"), true));
        var restored = Find<ListView>(root, "ParticipantsList");
        Check(ParticipantEditorClosed(root) && restored.SelectedItem is null &&
            restored.Items.OfType<ParticipantRow>().Any(row => row.Member == server.Other) &&
            server.Writes == 1 && server.ListReads == reads,
            "同じ管理者の復帰では保存した参加者一覧を表示し、編集再開・自動保存・余分な参加者GETをしない");
        await fixture.CallbackTask!;
    }

    private async Task CheckParticipantAuthenticationRecovery(bool includeInvitation = true)
    {
        foreach (var sameAccount in new[] { true, false })
        {
            using var fixture = new SyntheticConnection(saved: true);
            var server = new ParticipantsServer(fixture.AccountId); fixture.HasPreviousLedger = true; fixture.ParticipantsHandler = server.HandleAsync; fixture.PeopleHandler = server.PeopleAsync;
            fixture.LedgerPermissions = ledger => ledger with { Role = server.Deny ? LedgerRole.Viewer : LedgerRole.Admin, MyPersonId = server.OwnPersonId };
            var root = await OpenSyntheticWindow(fixture); await StartSyntheticAsync(); await InvokeAsync(() => Find<Button>(root, "SettingsButton")); await Settle();
            Find<NavigationView>(root, "ManagementNavigation").SelectedItem = Find<NavigationViewItem>(root, "ParticipantsNavigation");
            var list = Find<ListView>(root, "ParticipantsList"); await Wait(() => list.Items.Count == 2); await Settle();
            await OpenParticipantAsync(root, list, server.Other.AccountId); await Wait(() => !ParticipantEditorClosed(root)); await Settle();
            Find<ComboBox>(root, "ParticipantRole").SelectedIndex = 2;
            var revision = server.Other.Revision;
            fixture.RejectSession = true;
            await WaitParticipantDialogReady(root);
            var originalButton = ParticipantDialogAction(root, "ParticipantDialog", true);
            await InvokeAsync(() => originalButton);
            await Wait(() => Visible(root, "LoginPage") && ParticipantEditorClosed(root));
            await Wait(() => !InvokeTargetReady(originalButton));
            var rejected = false;
            try { Invoke(originalButton); }
            catch (InvocationRejectedException error) { rejected = error.Reason == "not_ready"; }
            Check(rejected, "閉鎖済みダイアログのButton参照はXamlRootが残っていてもPeerへ渡さない");
            if (!sameAccount) fixture.AccountId = Guid.NewGuid();
            fixture.RejectSession = false; fixture.CompleteLogin = true;
            await InvokeAsync(() => Find<Button>(root, "LoginButton"));
            if (sameAccount)
            {
                await Wait(() => !ParticipantEditorClosed(root)); await Settle();
                Check(Find<ComboBox>(root, "ParticipantRole").SelectedIndex == 2 && server.LastRevision == Guid.Empty,
                    "同じ本人の再ログインで参加者の未保存入力を復元し自動保存しない");
                server.Conflict = true;
                await WaitParticipantDialogReady(root);
                await InvokeAsync(() => ParticipantDialogAction(root, "ParticipantDialog", true));
                await Wait(() => Find<InfoBar>(root, "ParticipantConflict").IsOpen);
                Check(server.LastRevision == revision && Find<ComboBox>(root, "ParticipantRole").SelectedIndex == 2,
                    "参加者編集の認証復帰でも元の更新版を維持して他者の変更を上書きしない");
                await InvokeAsync(() => ParticipantDialogAction(root, "ParticipantDialog", false)); await Wait(() => ParticipantEditorClosed(root));
            }
            else
            {
                await Wait(() => Visible(root, "HomePage"));
                Check(ParticipantEditorClosed(root) && !fixture.Requests.Any(path => path.EndsWith("/edit", StringComparison.Ordinal)), "別アカウントへ参加者の入力を引き継がない");
            }
            await fixture.CallbackTask!;
        }
        if (!includeInvitation) return;
        await CheckSavedParticipantPermissionLoginAsync();
        using (var fixture = new SyntheticConnection(saved: true))
        {
            var server = new ParticipantsServer(fixture.AccountId); fixture.HasPreviousLedger = true; fixture.ParticipantsHandler = server.HandleAsync; fixture.PeopleHandler = server.PeopleAsync;
            fixture.LedgerPermissions = ledger => ledger with { Role = server.Deny ? LedgerRole.Viewer : LedgerRole.Admin, MyPersonId = server.OwnPersonId };
            var root = await OpenSyntheticWindow(fixture); await StartSyntheticAsync(); await InvokeAsync(() => Find<Button>(root, "SettingsButton")); await Settle();
            Find<NavigationView>(root, "ManagementNavigation").SelectedItem = Find<NavigationViewItem>(root, "ParticipantsNavigation");
            await Wait(() => Find<ListView>(root, "ParticipantsList").Items.Count == 2);
            await InvokeAsync(() => Find<Button>(root, "OpenInvitationsButton")); await Wait(() => Find<ListView>(root, "InvitationsList").Items.Count == 2);
            fixture.RejectSession = true;
            await InvokeAsync(() => Find<Button>(root, "IssueInvitationButton")); await Wait(() => Visible(root, "LoginPage"));
            var original = JsonDocument.Parse(fixture.RejectedManagementBodies.Single()).RootElement.GetProperty("requestId").GetGuid();
            fixture.RejectSession = false; fixture.CompleteLogin = true; await InvokeAsync(() => Find<Button>(root, "LoginButton"));
            await Wait(() => Visible(root, "ManagementPage") && Find<Grid>(root, "InvitationsContent").Visibility == Visibility.Visible);
            await Settle(); await fixture.CallbackTask!;
            Check(server.CreatedCount == 0 && Find<InfoBar>(root, "InvitationNotice").IsOpen,
                "招待発行の認証復帰は未完了要求を復元し自動発行しない");
            var page = (Monetail.WinUI.Views.Management.ParticipantsPage)ManagementFeature(root)!;
            var draft = page.ViewModel.InvitationDraft;
            var invitations = Find<ListView>(root, "InvitationsList");
            invitations.SelectedIndex = 0;
            await InvokeAsync(() => Find<Button>(root, "CancelInvitationButton"));
            await Wait(() => ManagementDialogInputReady(root, "InvitationCancelDialog"));
            fixture.RejectSession = true;
            await InvokeAsync(() => ParticipantDialogAction(root, "InvitationCancelDialog", true));
            await Wait(() => Visible(root, "LoginPage") && !page.HasDialog);
            fixture.RejectSession = false;
            fixture.CompleteLogin = true;
            await InvokeAsync(() => Find<Button>(root, "LoginButton"));
            await Wait(() => Visible(root, "ManagementPage") && Find<ContentControl>(root, "Operations").IsEnabled);
            await fixture.CallbackTask!;
            Check(ReferenceEquals(page, ManagementFeature(root)) && !page.HasDialog && page.ViewModel.Cancelling is null &&
                ReferenceEquals(draft, page.ViewModel.InvitationDraft) && server.CreatedCount == 0 && server.CancelCount == 0,
                "未完了発行を保持した取消中の401は、取消確認だけ解放して発行・取消を自動実行しない");
            await InvokeAsync(() => Find<Button>(root, "IssueInvitationButton")); await Wait(() => server.CreatedCount == 1);
            Check(server.CreateRequests.Single() == original, "招待発行の認証復帰でも同じrequestIdを再使用");
            await Wait(() => ManagementDialogInputReady(root, "InvitationUrlDialog"));
            await InvokeAsync(() => ParticipantDialogAction(root, "InvitationUrlDialog", false));
            await Wait(() => ManagementDialogClosed(root, "InvitationUrlDialog"));
        }
    }
    private static bool ParticipantEditorClosed(FrameworkElement root) => ManagementDialogClosed(root, "ParticipantDialog");
    private static async Task WaitParticipantDialogReady(FrameworkElement root) => await Wait(() => !ParticipantEditorClosed(root) &&
        DialogInputReady(Find<ContentDialog>(root, "ParticipantDialog")) && Find<ContentControl>(root, "Operations").IsEnabled &&
        All(Find<ContentDialog>(root, "ParticipantDialog")).OfType<Button>().Any(b => InvokeTargetReady(b) &&
            Equals(b.Content, Find<ContentDialog>(root, "ParticipantDialog").PrimaryButtonText)));
    private static Button ParticipantDialogAction(FrameworkElement root, string name, bool primary)
    {
        var dialog = Find<ContentDialog>(root, name);
        var text = primary ? dialog.PrimaryButtonText : dialog.CloseButtonText;
        var candidates = All(dialog).OfType<Button>().Where(button => Equals(button.Content, text)).ToArray();
        // 旧First選択との差を観測し、内容や認証データを出力しない。
        // 読み取り用途では無効な標準ボタンも返す。Invokeの可否は共通ヘルパーで検証する。
        var selected = candidates.OrderByDescending(InvokeTargetReady).ThenByDescending(button => button.IsLoaded).First();
        TraceInvocation($"participantButtonCandidates={candidates.Length}; first={TargetState(candidates[0])}; selected={TargetState(selected)}");
        return selected;
    }
    private static Task OpenParticipantAsync(FrameworkElement root, ListView list, Guid accountId, bool exclude = false)
    {
        list.SelectedItem = list.Items.Cast<ParticipantRow>().Single(row => row.Member.AccountId == accountId);
        return InvokeAsync(() => Find<Button>(root, exclude ? "ExcludeParticipantButton" : "EditParticipantButton"));
    }

    private sealed class ParticipantsServer
    {
        internal readonly Guid Account;
        internal MemberInfo Other;
        private MemberInfo own;
        internal bool OwnPersonCleared => own.PersonId is null;
        private readonly Guid occupied = Guid.NewGuid(), free = Guid.NewGuid();
        internal readonly Guid VanishingPersonId = Guid.NewGuid();
        private bool excluded, vanished;
        internal bool JoinDuringWrite, FailPeople, TargetGone;
        internal int Writes;
        private MemberInfo? joined;
        internal int ListReads, PeopleReads, InvitationReads, Exclusions, CreatedCount, CancelCount;
        internal bool Conflict, AssignConflict, MissingPerson, FailWrite, Deny, LoseCreation;
        internal bool RejectInvitationReplay, FailInvitationRead, DenyInvitationRead, RejectCancel;
        internal HttpStatusCode? NextInvitationRejection;
        internal readonly List<string> IssuanceBodies = [];
        internal string? ReplayStateProblem;
        internal Guid LastRevision;
        internal readonly List<Guid> CreateRequests = [];
        internal readonly List<Guid?> ReplaceRequests = [];
        private readonly Dictionary<Guid, LedgerInvitationInfo> results = [];
        private readonly List<LedgerInvitationInfo> invitations = [];
        internal ParticipantsServer(Guid account)
        {
            Account = account;
            own = new(account, "同じ名前", LedgerRole.Admin, occupied, Guid.NewGuid());
            Other = new(Guid.NewGuid(), "同じ名前", LedgerRole.Viewer, null, Guid.NewGuid());
            invitations.Add(NewInvitation(DateTimeOffset.UtcNow.AddDays(-2)));
            invitations.Add(NewInvitation(DateTimeOffset.UtcNow.AddDays(-1)));
        }
        internal void SetOwnPerson(bool assigned) => own = own with
        {
            PersonId = assigned ? occupied : null,
            Revision = Guid.NewGuid()
        };
        internal Task<HttpResponseMessage> PeopleAsync(HttpRequestMessage request, CancellationToken token)
        {
            PeopleReads++;
            if (FailPeople)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                {
                    Content = JsonContent.Create(new { type = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#store_unavailable",
                        status = 503, title = "一時停止", detail = "時間をおいてください。" }, mediaType: new("application/problem+json"))
                });
            return Task.FromResult(Json(new PeopleInfo(
                [new(occupied, "父", null, null, Guid.NewGuid()), new(free, "未使用の人物", null, new DateOnly(2000, 1, 1), Guid.NewGuid()),
                    .. (vanished ? Array.Empty<PersonInfo>() : [new PersonInfo(VanishingPersonId, "削除される人物", null, null, Guid.NewGuid())]),
                    .. (joined?.PersonId is Guid added ? new[] { new PersonInfo(added, "新しい人物", null, null, Guid.NewGuid()) } : [])], Guid.NewGuid())));
        }
        internal bool RemoveInvitation(Guid id) => invitations.RemoveAll(invite => invite.InvitationId == id) == 1;
        internal Guid? OwnPersonId => Deny ? null : own.PersonId;
        private MembersInfo Members => new(excluded ? [own] : joined is { } extra ? [own, extra, Other] : [own, Other]);
        private static LedgerInvitationInfo NewInvitation(DateTimeOffset created) => new(Guid.NewGuid(), created, created.AddDays(7));
        internal static string Url(Guid id) => SyntheticConnection.Endpoint.Value + "ledger-invitation#token=" +
            Convert.ToBase64String(id.ToByteArray().Concat(id.ToByteArray()).ToArray()).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        internal async Task<HttpResponseMessage> HandleAsync(HttpRequestMessage request, CancellationToken token)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.Contains("/members", StringComparison.Ordinal))
            {
                if (request.Method == HttpMethod.Get)
                {
                    if (!path.EndsWith("/members", StringComparison.Ordinal))
                        throw new InvalidOperationException("参加者編集は個別取得を行いません。");
                    ListReads++;
                    return Json(Members);
                }
                using var body = JsonDocument.Parse(request.Method == HttpMethod.Delete
                    ? WriteRequestCapture.Read(request)
                    : await request.Content!.ReadAsStringAsync(token));
                Writes++;
                LastRevision = body.RootElement.GetProperty("revision").GetGuid();
                if (TargetGone)
                {
                    excluded = true;
                    return NotFoundProblem();
                }
                if (Deny) return ForbiddenProblem();
                if (FailWrite) return new(HttpStatusCode.ServiceUnavailable);
                if (Conflict)
                {
                    Conflict = false; Other = Other with { Role = LedgerRole.Editor, PersonId = free, Revision = Guid.NewGuid() };
                    return RevisionProblem();
                }
                if (AssignConflict)
                {
                    AssignConflict = false;
                    if (body.RootElement.GetProperty("personId").GetGuid() != occupied)
                        throw new InvalidOperationException("対応人物の重複には競合した人物の指定が必要です。");
                    SetOwnPerson(true);
                    return new(HttpStatusCode.Conflict)
                    {
                        Content = new StringContent("""{"type":"https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#person_already_assigned","title":"競合","status":409,"detail":"人物対応が重複しています。","field":"personId"}""", System.Text.Encoding.UTF8, "application/problem+json")
                    };
                }
                if (MissingPerson)
                {
                    if (request.Method != HttpMethod.Patch || body.RootElement.GetProperty("personId").GetGuid() != VanishingPersonId)
                        throw new InvalidOperationException("人物不在には削除された人物の指定が必要です。");
                    MissingPerson = false;
                    vanished = true;
                    return new(HttpStatusCode.BadRequest)
                    {
                        Content = new StringContent("""{"type":"https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#invalid_input","title":"入力不正","status":400,"detail":"指定人物が存在しません。","errors":{"personId":["指定人物が存在しません。"]}}""", System.Text.Encoding.UTF8, "application/problem+json")
                    };
                }
                if (JoinDuringWrite)
                {
                    // 参加者一覧と同時に、キャッシュにない人物の参加が確定した状態を返す。
                    JoinDuringWrite = false;
                    joined = new(Guid.NewGuid(), "新しい参加者", LedgerRole.Viewer, Guid.NewGuid(), Guid.NewGuid());
                }
                if (request.Method == HttpMethod.Delete) { excluded = true; Exclusions++; }
                else
                {
                    var person = body.RootElement.GetProperty("personId");
                    if (path.EndsWith($"/{Account:D}", StringComparison.Ordinal))
                    {
                        if (body.RootElement.TryGetProperty("role", out _)) throw new InvalidOperationException("本人の役割は送信しません。");
                        own = own with { PersonId = person.ValueKind == JsonValueKind.Null ? null : person.GetGuid(), Revision = Guid.NewGuid() };
                        return Json(Members);
                    }
                    Other = Other with { Role = Enum.Parse<LedgerRole>(body.RootElement.GetProperty("role").GetString()!), PersonId = person.ValueKind == JsonValueKind.Null ? null : person.GetGuid(),
                        Revision = Guid.NewGuid() };
                }
                return Json(Members);
            }
            if (request.Method == HttpMethod.Get)
            {
                InvitationReads++;
                if (DenyInvitationRead) return ForbiddenProblem();
                return FailInvitationRead ? new(HttpStatusCode.ServiceUnavailable) : Json(new LedgerInvitationsInfo(invitations.ToArray()));
            }
            if (request.Method == HttpMethod.Post)
            {
                var bytes = await WriteRequestCapture.ReadReplayBodyAsync(request, token);
                IssuanceBodies.Add(bytes);
                using var body = JsonDocument.Parse(bytes);
                var id = body.RootElement.GetProperty("requestId").GetGuid();
                CreateRequests.Add(id);
                Guid? replaced = body.RootElement.TryGetProperty("replaceInvitationId", out var old) ? old.GetGuid() : null;
                ReplaceRequests.Add(replaced);
                if (NextInvitationRejection is { } refusal)
                {
                    NextInvitationRejection = null;
                    return refusal == HttpStatusCode.Forbidden ? ForbiddenProblem() : new(refusal);
                }
                if (RejectInvitationReplay && results.ContainsKey(id))
                    return NotFoundProblem();
                if (ReplayStateProblem is { } state && results.TryGetValue(id, out var inactive))
                {
                    invitations.RemoveAll(invite => invite.InvitationId == inactive.InvitationId);
                    return new(HttpStatusCode.Conflict)
                    {
                        Content = JsonContent.Create(new
                        {
                            type = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#" + state,
                            title = "競合", detail = "状態が変わりました。", status = 409
                        }, mediaType: new("application/problem+json"))
                    };
                }
                var replay = results.TryGetValue(id, out var created);
                if (!replay)
                {
                    if (replaced.HasValue && invitations.RemoveAll(invitation => invitation.InvitationId == replaced) != 1)
                        throw new InvalidOperationException("再発行対象が見つかりません。");
                    created = NewInvitation(DateTimeOffset.UtcNow);
                    results.Add(id, created);
                    invitations.Add(created);
                    CreatedCount++;
                }
                if (LoseCreation) { LoseCreation = false; return new(HttpStatusCode.ServiceUnavailable); }
                var issuedId = created!.InvitationId;
                return Json(new { invitationId = issuedId, url = replay ? null : Url(issuedId), invitations = invitations.ToArray() },
                    replay ? HttpStatusCode.OK : HttpStatusCode.Created);
            }
            var inviteId = Guid.Parse(path.Split('/').Last());
            CancelCount++;
            if (Deny) return ForbiddenProblem();
            if (RejectCancel) return new(HttpStatusCode.TooManyRequests);
            return RemoveInvitation(inviteId) ? Json(new LedgerInvitationsInfo(invitations.ToArray())) : NotFoundProblem();
        }
        private static HttpResponseMessage Json(object value, HttpStatusCode status = HttpStatusCode.OK) => new(status) { Content = JsonContent.Create(value, options: BusinessJson) };
    }
}
