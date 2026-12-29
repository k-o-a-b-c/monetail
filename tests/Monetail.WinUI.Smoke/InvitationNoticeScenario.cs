using System.Net;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Monetail.Domain.Ledgers;
using Monetail.WinUI.Views.Management;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    private async Task CheckInvitationNoticeAsync(string route)
    {
        using var fixture = new SyntheticConnection(saved: true);
        var server = new ParticipantsServer(fixture.AccountId);
        fixture.HasPreviousLedger = true;
        fixture.ParticipantsHandler = server.HandleAsync;
        fixture.PeopleHandler = server.PeopleAsync;
        fixture.LedgerPermissions = ledger => ledger with { Role = server.Deny ? LedgerRole.Viewer : LedgerRole.Admin, MyPersonId = server.OwnPersonId };
        var root = await OpenSyntheticWindow(fixture);
        await StartSyntheticAsync();
        await InvokeAsync(() => Find<Button>(root, "SettingsButton"));
        await Wait(() => Find<ContentControl>(root, "Operations").IsEnabled && Visible(root, "ManagementPage"));
        Find<NavigationView>(root, "ManagementNavigation").SelectedItem = Find<NavigationViewItem>(root, "ParticipantsNavigation");
        await Wait(() => Find<ListView>(root, "ParticipantsList").Items.Count == 2 && InvokeTargetReady(Find<Button>(root, "OpenInvitationsButton")));
        await InvokeAsync(() => Find<Button>(root, "OpenInvitationsButton"));
        var list = Find<ListView>(root, "InvitationsList");
        var issue = Find<Button>(root, "IssueInvitationButton");
        await Wait(() => list.Items.Count == 2 && InvokeTargetReady(issue));
        var model = ((ParticipantsPage)ManagementFeature(root)!).ViewModel;
        var notice = Find<InfoBar>(root, "InvitationNotice");
        var permissions = fixture.Requests.Count(p => p == fixture.LedgerDetailsPath);
        var reads = server.InvitationReads;
        if (route == "url")
        {
            await InvokeAsync(() => issue);
            await Wait(() => ManagementDialogInputReady(root, "InvitationUrlDialog"));
            var url = Find<ContentDialog>(root, "InvitationUrlDialog");
            Check(url.Content is string && server.CreatedCount == 1, "初回201のURLは表示中だけ保持する");
            // 表示中に他の管理者が降格させ、通常の家計簿GETがその変更を確定した場合。
            server.Deny = true;
            await model.Context.Api.GetLedgerAsync(model.Context.LedgerId);
            await Wait(() => Visible(root, "HomePage") && url.Content is null && ManagementDialogClosed(root, "InvitationUrlDialog"));
            var ended = Find<InfoBar>(root, "ErrorNotice");
            Check(ended.IsOpen && ended.Message.Contains("権限がなくなりました") && !ended.Message.Contains("結果を確認できませんでした") &&
                model.InvitationRows.Count == 0 && model.Rows.Count == 0 && server.CreateRequests.Count == 1 &&
                server.InvitationReads == reads && fixture.Requests.Count(p => p == fixture.LedgerDetailsPath) == permissions + 1,
                "201の表示中に降格するとURLを破棄してホームに戻り、成功済みの発行を結果不明にしない");
            return;
        }
        server.LoseCreation = true;
        await InvokeAsync(() => issue);
        await Wait(() => notice.IsOpen && notice.Message.Contains("発行結果を確認できませんでした") && InvokeTargetReady(issue));
        var draft = model.InvitationDraft;
        var endedByConflict = route.StartsWith("ended-");
        if (route == "ledger-list")
        {
            fixture.ChoiceCount = 2;
            server.Deny = true;
            var listReads = fixture.Requests.Count(p => p == "/ledgers");
            await InvokeAsync(() => Find<Button>(root, "LedgerSelector"));
            await Wait(() => Visible(root, "HomePage") && Equals(TransferRuntime("busy"), false));
            var ended = Find<InfoBar>(root, "ErrorNotice");
            Check(ended.IsOpen && ended.Message.Contains("結果を確認できませんでした") && ended.Message.Contains("再試行できません") &&
                model.InvitationDraft is null && model.InvitationRows.Count == 0 && server.CreateRequests.Count == 1 &&
                fixture.Requests.Count(p => p == "/ledgers") == listReads + 1 && fixture.Requests.Count(p => p == fixture.LedgerDetailsPath) == permissions,
                "家計簿切替の所属一覧だけで降格を確認しても、記録ホームに発行結果不明を通知。追加の個別GETなし");
            return;
        }
        if (route is "retry" or "abandon")
        {
            server.NextInvitationRejection = HttpStatusCode.TooManyRequests;
            await InvokeAsync(() => issue);
            await Wait(() => notice.Message.Contains("回数") && InvokeTargetReady(issue));
            Check(notice.Message.StartsWith("招待の発行結果を確認できませんでした。") && notice.ActionButton is null &&
                ReferenceEquals(draft, model.InvitationDraft) && server.IssuanceBodies.Distinct().Count() == 1 && server.InvitationReads == reads,
                "招待の再送429は1つのInfoBarに元の結果不明と今回の拒否理由を示し、追加GETなし");
            fixture.LedgerPermissionFailure = HttpStatusCode.ServiceUnavailable;
        }
        else if (route.EndsWith("demotion"))
            server.Deny = true;
        else
        {
            fixture.RemoveFirstMembership();
            fixture.HasPreviousLedger = false;
            fixture.RejectMembershipAfterRemoval = route.Contains("removed-401");
        }
        if (endedByConflict)
        {
            server.ReplayStateProblem = "invitation_revoked";
            server.DenyInvitationRead = true;
        }
        else
            server.NextInvitationRejection = HttpStatusCode.Forbidden;
        await InvokeAsync(() => issue);
        if (route is "retry" or "abandon")
        {
            var retry = Find<Button>(root, "RetryInvitationsButton");
            await Wait(() => notice.Message.Contains("権限を確認できませんでした") && InvokeTargetReady(retry));
            Check(notice.Message.StartsWith("招待の発行結果を確認できませんでした。") && issue.Visibility == Visibility.Collapsed &&
                !Find<InfoBar>(root, "ErrorNotice").IsOpen && ReferenceEquals(draft, model.InvitationDraft), "権限未確認は招待画面だけに通知し、発行ではなく確認だけを選べる");
            var writes = server.CreateRequests.Count;
            if (route == "abandon")
            {
                var memberReads = server.ListReads;
                await InvokeAsync(() => Find<Button>(root, "BackToParticipantsButton"));
                await Wait(() => ManagementDialogInputReady(root, "InvitationLeaveDialog"));
                await InvokeAsync(() => ParticipantDialogAction(root, "InvitationLeaveDialog", true));
                await Wait(() => InvokeTargetReady(Find<Button>(root, "RetryParticipantsButton")));
                Check(model.InvitationDraft is null && server.ListReads == memberReads && server.CreateRequests.Count == writes &&
                    !model.CanViewMembers && model.ListError?.Contains("権限を確認できませんでした") == true,
                    "権限未確認で結果不明の招待を離れると旧要求は破棄し、参加者一覧で確認の再試行を残す");
                return;
            }
            fixture.LedgerPermissionFailure = null;
            await InvokeAsync(() => retry);
            await Wait(() => InvokeTargetReady(issue));
            Check(server.CreateRequests.Count == writes && server.InvitationReads == reads &&
                fixture.Requests.Count(p => p == fixture.LedgerDetailsPath) == permissions + 2 &&
                notice.Message.Contains("発行結果を確認できませんでした") && !notice.Message.Contains("権限を確認できませんでした"),
                "Admin確認の再試行は家計簿GETだけ、確認失敗通知を解消し旧発行は自動再送しない");
            await InvokeAsync(() => issue);
            await Wait(() => model.InvitationDraft is null && notice.Message.Contains("必要に応じて再発行") && InvokeTargetReady(issue));
            Check(server.CreateRequests.Count == writes + 1 && server.IssuanceBodies.Distinct().Count() == 1 && server.CreatedCount == 1 &&
                !ManagementDialogVisible(root, "InvitationUrlDialog") && server.InvitationReads == reads,
                "明示再送200は元のIDと本文だけで発行済み一覧を反映し、URLを表示しない");
            list.SelectedIndex = 0;
            await InvokeAsync(() => Find<Button>(root, "CancelInvitationButton"));
            await Wait(() => ManagementDialogInputReady(root, "InvitationCancelDialog"));
            server.RejectCancel = true;
            await InvokeAsync(() => ParticipantDialogAction(root, "InvitationCancelDialog", true));
            await Wait(() => Find<InfoBar>(root, "InvitationCancelError").IsOpen);
            Check(Find<InfoBar>(root, "InvitationCancelError").Message.Contains("回数") && !model.HasInvitationDraft &&
                server.CancelCount == 1 && server.InvitationReads == reads, "取消429は取消確認のInfoBarにだけ示し、発行を再開しない");
            server.Deny = true;
            await InvokeAsync(() => ParticipantDialogAction(root, "InvitationCancelDialog", true));
            await Wait(() => !model.CanSubmitCancellation && Find<InfoBar>(root, "InvitationCancelError").Message.Contains("現在の権限"));
            Check(ManagementDialogVisible(root, "InvitationCancelDialog") && model.InvitationRows.Count == 0 && model.Cancelling is null &&
                !Find<ContentDialog>(root, "InvitationCancelDialog").IsPrimaryButtonEnabled && server.CancelCount == 2 &&
                fixture.Requests.Count(p => p == fixture.LedgerDetailsPath) == permissions + 3,
                "取消403から降格を確認したら、前の429を失権理由に替え、閉じるまでは確認に留まる");
            await InvokeAsync(() => ParticipantDialogAction(root, "InvitationCancelDialog", false));
            await Wait(() => ManagementDialogClosed(root, "InvitationCancelDialog") && Visible(root, "HomePage"));
            Check(server.CancelCount == 2 && server.InvitationReads == reads && Find<InfoBar>(root, "ErrorNotice").Message.Contains("権限がなくなりました"),
                "失権した取消確認を閉じて記録ホームに戻り、招待の読取・書込を追加しない");
            return;
        }
        if (route.Contains("removed-401"))
        {
            await Wait(() => Visible(root, "LoginPage") && InvokeTargetReady(Find<Button>(root, "LoginButton")));
            var beforeLogin = fixture.Requests.Count;
            fixture.RejectMembershipAfterRemoval = fixture.RejectAuthentication = false;
            if (route == "removed-401-other") fixture.AccountId = Guid.NewGuid();
            fixture.CompleteLogin = true;
            await InvokeAsync(() => Find<Button>(root, "LoginButton"));
            await Wait(() => Visible(root, "LedgerChoicePage") && Equals(TransferRuntime("busy"), false));
            await fixture.CallbackTask!;
            var expected = route.EndsWith("removed-401") ? new[] { "/ledgers" } : new[] { "/ledgers/open-last", "/ledgers" };
            Check(fixture.Requests.Skip(beforeLogin).Where(p => p.StartsWith("/ledgers")).SequenceEqual(expected),
                "再ログインでは同一本人のみ所属一覧へ復帰。招待・編集・URLの復元なし");
        }
        else
            await Wait(() => Visible(root, route.EndsWith("demotion") ? "HomePage" : "LedgerChoicePage") && Equals(TransferRuntime("busy"), false));
        var destination = Find<InfoBar>(root, "ErrorNotice");
        var endedNotice = destination.IsOpen && (endedByConflict
            ? destination.Message.Contains("取消済み") && destination.Message.Contains("元の発行結果は未確認") && destination.Message.Contains("再試行を終了")
            : destination.Message.Contains("結果を確認できませんでした") && destination.Message.Contains("再試行できません"));
        Check(endedNotice == (route != "removed-401-other") && model.Rows.Count == 0 && model.InvitationRows.Count == 0 && model.InvitationDraft is null,
            $"降格時は記録ホーム、参加解除時は所属一覧へ終了理由だけを戻し、別本人へ通知や非公開一覧を持ち越さない（経路={route}、通知={endedNotice}、参加者={model.Rows.Count}、招待={model.InvitationRows.Count}、要求保持={model.InvitationDraft is not null}）");
        Check(server.CreateRequests.Count == 2 && server.IssuanceBodies.Distinct().Count() == 1 && server.InvitationReads == reads + (endedByConflict ? 1 : 0) &&
            fixture.Requests.Count(p => p == fixture.LedgerDetailsPath) == permissions + 1 && !ManagementDialogVisible(root, "InvitationUrlDialog"),
            "権限喪失後は旧発行を再送せず、追加の招待取得・URL再表示なし");
    }
}
