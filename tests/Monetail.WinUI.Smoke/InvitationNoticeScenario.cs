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
        server.LoseCreation = true;
        await InvokeAsync(() => issue);
        await Wait(() => notice.IsOpen && notice.Message.Contains("発行結果を確認できませんでした") && InvokeTargetReady(issue));
        var draft = model.InvitationDraft;
        if (route == "retry")
        {
            server.NextInvitationRejection = HttpStatusCode.TooManyRequests;
            await InvokeAsync(() => issue);
            await Wait(() => notice.Message.Contains("回数") && InvokeTargetReady(issue));
            Check(notice.Message.StartsWith("招待の発行結果を確認できませんでした。") && notice.ActionButton is null &&
                ReferenceEquals(draft, model.InvitationDraft) && server.IssuanceBodies.Distinct().Count() == 1 && server.InvitationReads == reads,
                "招待の再送429は1つのInfoBarに元の結果不明と今回の拒否理由を示し、追加GETなし");
            fixture.LedgerPermissionFailure = HttpStatusCode.ServiceUnavailable;
        }
        else if (route == "demotion")
            server.Deny = true;
        else
        {
            fixture.RemoveFirstMembership();
            fixture.HasPreviousLedger = false;
            fixture.RejectMembershipAfterRemoval = route.StartsWith("removed-401");
        }
        server.NextInvitationRejection = HttpStatusCode.Forbidden;
        await InvokeAsync(() => issue);
        if (route == "retry")
        {
            var retry = Find<Button>(root, "RetryInvitationsButton");
            await Wait(() => notice.Message.Contains("権限を確認できませんでした") && InvokeTargetReady(retry));
            Check(notice.Message.StartsWith("招待の発行結果を確認できませんでした。") && issue.Visibility == Visibility.Collapsed &&
                !Find<InfoBar>(root, "ErrorNotice").IsOpen && ReferenceEquals(draft, model.InvitationDraft), "権限未確認は招待画面だけに通知し、発行ではなく確認だけを選べる");
            var writes = server.CreateRequests.Count;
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
            await Wait(() => ManagementDialogVisible(root, "InvitationCancelDialog"));
            server.RejectCancel = true;
            await InvokeAsync(() => ParticipantDialogAction(root, "InvitationCancelDialog", true));
            await Wait(() => Find<InfoBar>(root, "InvitationCancelError").IsOpen);
            Check(Find<InfoBar>(root, "InvitationCancelError").Message.Contains("回数") && !model.HasInvitationDraft &&
                server.CancelCount == 1 && server.InvitationReads == reads, "取消429は取消確認のInfoBarにだけ示し、発行を再開しない");
            await InvokeAsync(() => ParticipantDialogAction(root, "InvitationCancelDialog", false));
            await Wait(() => ManagementDialogClosed(root, "InvitationCancelDialog"));
            return;
        }
        if (route.StartsWith("removed-401"))
        {
            await Wait(() => Visible(root, "LoginPage") && InvokeTargetReady(Find<Button>(root, "LoginButton")));
            var beforeLogin = fixture.Requests.Count;
            fixture.RejectMembershipAfterRemoval = fixture.RejectAuthentication = false;
            if (route == "removed-401-other") fixture.AccountId = Guid.NewGuid();
            fixture.CompleteLogin = true;
            await InvokeAsync(() => Find<Button>(root, "LoginButton"));
            await Wait(() => Visible(root, "LedgerChoicePage") && Equals(TransferRuntime("busy"), false));
            await fixture.CallbackTask!;
            var expected = route == "removed-401" ? new[] { "/ledgers" } : new[] { "/ledgers/open-last", "/ledgers" };
            Check(fixture.Requests.Skip(beforeLogin).Where(p => p.StartsWith("/ledgers")).SequenceEqual(expected),
                "再ログインでは同一本人のみ所属一覧へ復帰。招待・編集・URLの復元なし");
        }
        else
            await Wait(() => Visible(root, route == "demotion" ? "HomePage" : "LedgerChoicePage") && Equals(TransferRuntime("busy"), false));
        var destination = Find<InfoBar>(root, "ErrorNotice");
        Check((destination.IsOpen && destination.Message.Contains("結果を確認できませんでした") && destination.Message.Contains("再試行できません")) ==
            (route != "removed-401-other") && model.Rows.Count == 0 && model.InvitationRows.Count == 0 && model.InvitationDraft is null,
            "降格時は記録ホーム、参加解除時は所属一覧へ終了理由だけを戻し、別本人へ通知や非公開一覧を持ち越さない");
        Check(server.CreateRequests.Count == 2 && server.IssuanceBodies.Distinct().Count() == 1 && server.InvitationReads == reads &&
            fixture.Requests.Count(p => p == fixture.LedgerDetailsPath) == permissions + 1 && !ManagementDialogVisible(root, "InvitationUrlDialog"),
            "権限喪失後は旧発行を再送せず、追加の招待取得・URL再表示なし");
    }
}
