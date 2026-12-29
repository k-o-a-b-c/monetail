using System.Net;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Monetail.Domain.Ledgers;
using Monetail.Windows.Client.Transport;
using Monetail.WinUI.Views;
using Monetail.WinUI.Views.Ledgers;
using Monetail.WinUI.Views.Workspace;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    private async Task<LedgerDeleteDialog> DeleteReadyAsync()
    {
        await Wait(() => LedgerDialog<LedgerDeleteDialog>() is LedgerDeleteDialog dialog && DialogInputReady(dialog) &&
            All(dialog).OfType<Button>().Any(button => button.IsLoaded && Equals(button.Content, dialog.CloseButtonText)) &&
            Equals(TransferRuntime("busy"), false));
        return LedgerDialog<LedgerDeleteDialog>()!;
    }

    private async Task CheckLedgerDeleteAsync()
    {
        foreach (var mode in new[] { "conflict", "current", "other", "unknown", "unknown-list-failed", "permission", "removed", "401",
            "unknown-401", "unknown-401-account", "unknown-401-endpoint", "unknown-401-restart" })
        {
            var managed = mode is "current" or "other" or "401" or "unknown-401";
            using var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = managed, ChoiceCount = 2 };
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
            var remove = Find<Button>(page, "DeleteLedgerButton");
            var opened = TransferRuntime("currentLedger");
            Check(!remove.IsEnabled, "未選択では家計簿を削除できない");
            if (!managed)
            {
                list.SelectedIndex = 1;
                Check(!remove.IsEnabled, "他の家計簿でAdminでも選択行のViewerは削除できない");
            }
            list.SelectedIndex = mode == "other" ? 1 : 0;
            var target = (LedgerInfo)list.SelectedItem;
            var targetPath = $"/ledgers/{target.LedgerId:D}";
            var before = fixture.Requests.Count;
            await InvokeAsync(() => remove);
            var dialog = await DeleteReadyAsync();
            var description = Find<TextBlock>(dialog, "DeleteLedgerDescription").Text;
            Check(dialog.DefaultButton == ContentDialogButton.Close && dialog.CloseButtonText == "キャンセル" &&
                description.Contains(target.Name) && description.Contains("元に戻せません") && fixture.Requests.Count == before,
                "確認は対象名・不可逆性を表示し、キャンセル既定、事前GETなし");

            if (mode == "conflict")
            {
                await InvokeAsync(() => LedgerSwitchFooter(dialog, false));
                await Wait(() => LedgerDialog<LedgerDeleteDialog>() is null);
                Check(fixture.Requests.Count == before && page.SelectedId == target.LedgerId, "取消は対象を維持しDELETEしない");
                await InvokeAsync(() => remove);
                dialog = await DeleteReadyAsync();
                fixture.DeleteReferenced = true;
                await InvokeAsync(() => LedgerSwitchFooter(dialog, true));
                var notice = Find<InfoBar>(dialog, "Notice");
                await Wait(() => notice.IsOpen && notice.Message.Contains("残っている") && Equals(TransferRuntime("busy"), false));
                Check(Find<Button>(dialog, "ReadTargetButton").Visibility == Visibility.Collapsed &&
                    fixture.DeleteRevisions.SequenceEqual(new[] { target.Revision }), "業務記録ありは版競合と区別し、再読込も自動再送もしない");
                fixture.DeleteReferenced = false;
                fixture.RenameFirstLedger();
                await InvokeAsync(() => LedgerSwitchFooter(dialog, true));
                var reload = Find<Button>(dialog, "ReadTargetButton");
                await Wait(() => !dialog.IsPrimaryButtonEnabled && reload.Visibility == Visibility.Visible && Equals(TransferRuntime("busy"), false));
                Check(fixture.Requests.Skip(before).SequenceEqual(new[] { targetPath, targetPath }) &&
                    Find<TextBlock>(dialog, "DeleteLedgerDescription").Text.Contains(target.Name), "版競合だけでは元の確認内容を入れ替えず、削除を停止する");
                fixture.LedgerPermissionFailure = HttpStatusCode.ServiceUnavailable;
                await InvokeAsync(() => reload);
                await Wait(() => notice.Message.Contains("再読込できませんでした") && Equals(TransferRuntime("busy"), false));
                Check(!dialog.IsPrimaryButtonEnabled, "競合後の個別GET失敗では削除を再開しない");
                fixture.LedgerPermissionFailure = null;
                await InvokeAsync(() => reload);
                await Wait(() => dialog.IsPrimaryButtonEnabled && !notice.IsOpen && Equals(TransferRuntime("busy"), false));
                Check(Find<TextBlock>(dialog, "DeleteLedgerDescription").Text.Contains("変更後の家計簿") &&
                    fixture.DeleteRevisions.Count == 2, "明示GETで最新名を表示し、新しい確認操作を待つ");
                before = fixture.Requests.Count;
            }

            if (mode == "permission")
            {
                fixture.LedgerPermissions = row => row with { Role = LedgerRole.Viewer };
                fixture.LedgerPermissionFailure = HttpStatusCode.ServiceUnavailable;
                await InvokeAsync(() => LedgerSwitchFooter(dialog, true));
                var retry = Find<Button>(dialog, "ReadTargetButton");
                await Wait(() => retry.Visibility == Visibility.Visible && !dialog.IsPrimaryButtonEnabled && Equals(TransferRuntime("busy"), false));
                Check(Equals(retry.Content, "再試行") && fixture.Requests.Skip(before).SequenceEqual(new[] { targetPath, targetPath }),
                    "403後の確認失敗では権限喪失を断定せずDELETEを停止する");
                fixture.LedgerPermissionFailure = null;
                await InvokeAsync(() => retry);
                await Wait(() => Find<InfoBar>(dialog, "Notice").Message.Contains("権限がありません") && Equals(TransferRuntime("busy"), false));
                Check(!dialog.IsPrimaryButtonEnabled && retry.Visibility == Visibility.Collapsed && fixture.DeleteRevisions.Count == 1,
                    "権限確認の再試行はGETだけで、降格を確認した旧削除操作は再開しない");
                await InvokeAsync(() => LedgerSwitchFooter(dialog, false));
                await Wait(() => LedgerDialog<LedgerDeleteDialog>() is null);
                Check(!remove.IsEnabled && page.SelectedId == target.LedgerId, "一覧にも降格を反映する");
                continue;
            }
            if (mode == "removed")
            {
                fixture.RemoveFirstMembership();
                await InvokeAsync(() => LedgerSwitchFooter(dialog, true));
                await Wait(() => LedgerDialog<LedgerDeleteDialog>() is null && Equals(TransferRuntime("busy"), false));
                Check(page.SelectedId is null && page.Ledgers.Count == 1 &&
                    fixture.Requests.Skip(before).SequenceEqual(new[] { targetPath, targetPath, "/ledgers" }) &&
                    Find<InfoBar>(root, "ErrorNotice").Message.Contains("参加していない"),
                    "DELETEの404は個別GETで不在を確定し所属一覧へ戻る。新規登録や自動削除に移らない");
                continue;
            }

            if (mode == "401")
            {
                fixture.RejectSession = true;
                await InvokeAsync(() => LedgerSwitchFooter(dialog, true));
                await Wait(() => Visible(root, "LoginPage") && Find<Button>(root, "LoginButton").IsEnabled);
                fixture.RejectSession = false;
                fixture.CompleteLogin = true;
                before = fixture.Requests.Count;
                await InvokeAsync(() => Find<Button>(root, "LoginButton"));
                await Wait(() => Visible(root, "ManagementPage") && Equals(TransferRuntime("busy"), false));
                await fixture.CallbackTask!;
                Check(ReferenceEquals(page, Find<ManagementPage>(root, "ManagementPage").LedgerChoices) &&
                    page.SelectedId is null && LedgerDialog<LedgerDeleteDialog>() is null && Equals(opened, TransferRuntime("currentLedger")) &&
                    !(Find<InfoBar>(root, "ErrorNotice") is { IsOpen: true } open && open.Message.Contains("削除結果を確認できませんでした")) &&
                    fixture.Requests.Skip(before).Where(path => path.StartsWith("/ledgers")).SequenceEqual(new[] { "/ledgers" }),
                    "削除401からは未選択の管理一覧のみ復元し、確認再表示・DELETE・開くPOSTをしない");
                continue;
            }
            if (mode.StartsWith("unknown-401"))
            {
                await CheckUnknownDeleteLoginAsync(mode, fixture, root, dialog, target, before);
                continue;
            }
            fixture.LoseDeleteReply = mode.StartsWith("unknown");
            fixture.FailLedgerRead = mode == "unknown-list-failed";
            await InvokeAsync(() => LedgerSwitchFooter(dialog, true));
            await Wait(() => LedgerDialog<LedgerDeleteDialog>() is null && Equals(TransferRuntime("busy"), false));
            if (mode == "unknown-list-failed")
            {
                Check(page.Ledgers.Count == 2 && !remove.IsEnabled && !Find<Button>(page, "LedgerOrderButton").IsEnabled &&
                    Find<InfoBar>(root, "ErrorNotice").Message.Contains("削除結果を確認できませんでした") &&
                    fixture.Requests.Skip(before).SequenceEqual(new[] { targetPath, "/ledgers" }),
                    "結果不明時の一覧取得失敗では古い一覧を閲覧用に残し、DELETEを再送しない");
                continue;
            }

            var after = mode == "current" ? Find<LedgerChoiceView>(root, "LedgerChoicePage") : page;
            Check(after.SelectedId is null && after.Ledgers.Count == 1 && after.Ledgers.All(row => row.LedgerId != target.LedgerId) &&
                (mode != "other" || Equals(opened, TransferRuntime("currentLedger"))) &&
                (mode != "current" || TransferRuntime("currentLedger") is null),
                "削除後は未選択。開いている家計簿の削除だけ起動一覧に戻る");
            Check(fixture.Requests.Skip(before).SequenceEqual(mode == "unknown" ? new[] { targetPath, "/ledgers" } : new[] { targetPath }) &&
                (mode != "unknown" || Find<InfoBar>(root, "ErrorNotice").Message.Contains("削除結果を確認できませんでした")),
                "成功は応答一覧のみを使用し、結果不明は所属一覧を一度だけ読み直して削除成功と断定しない");
            if (mode == "conflict")
                Check(fixture.DeleteRevisions.Count == 3 && fixture.DeleteRevisions.Last() != target.Revision,
                    "利用者の再確認後だけ新しい行版でDELETEする");
        }
    }

    private async Task CheckUnknownDeleteLoginAsync(string mode, SyntheticConnection fixture, FrameworkElement root,
        LedgerDeleteDialog dialog, LedgerInfo target, int before)
    {
        fixture.LoseDeleteReply = fixture.RejectMembershipAfterRemoval = true;
        await InvokeAsync(() => LedgerSwitchFooter(dialog, true));
        await Wait(() => Visible(root, "LoginPage") && Find<Button>(root, "LoginButton").IsEnabled &&
            LedgerDialog<LedgerDeleteDialog>() is null);
        var targetPath = $"/ledgers/{target.LedgerId:D}";
        Check(fixture.Requests.Skip(before).Where(path => path.StartsWith("/ledgers")).SequenceEqual(new[] { targetPath, "/ledgers" }),
            "削除の応答喪失後に所属一覧の401でログインへ進む");
        fixture.RejectMembershipAfterRemoval = fixture.RejectAuthentication = false;
        before = fixture.Requests.Count;
        var sameOwner = mode == "unknown-401";
        if (mode == "unknown-401-restart")
        {
            fixture.Settings.Save(Monetail.Windows.Authentication.ApiEndpoint.Parse("https://other.example.test/"));
            fixture.Tokens.Current = new("synthetic-access", "synthetic-refresh", DateTimeOffset.UtcNow.AddMinutes(10));
            await StartSyntheticAsync(reloadSettings: true);
        }
        else
        {
            if (mode == "unknown-401-endpoint")
            {
                await FocusTransferControl(Find<HyperlinkButton>(root, "LoginChangeConnection"));
                await PressReceiptKey(0x0D);
                await Wait(() => ConnectionSetupVisible(root));
                Find<TextBox>(root, "ServerUrl").Text = "https://other.example.test/";
                await InvokeAsync(() => Find<Button>(root, "ConnectButton"));
                await Wait(() => Visible(root, "LoginPage") && Find<Button>(root, "LoginButton").IsEnabled);
                Check(fixture.Settings.Load()!.Value == "https://other.example.test/" && !fixture.OtherServerAuthenticated,
                    "ログイン画面から接続先を変更し、旧認証を新しい接続先に送らない");
            }
            if (mode == "unknown-401-account")
                fixture.AccountId = Guid.NewGuid();
            fixture.FailLedgerRead = sameOwner;
            fixture.CompleteLogin = true;
            await InvokeAsync(() => Find<Button>(root, "LoginButton"));
            if (sameOwner)
            {
                await Wait(() => Visible(root, "FailurePage") && Equals(TransferRuntime("busy"), false));
                fixture.FailLedgerRead = false;
                await InvokeAsync(() => Find<Button>(root, "RetryButton"));
            }
        }
        await Wait(() => Visible(root, "LedgerChoicePage") && Equals(TransferRuntime("busy"), false));
        if (mode != "unknown-401-restart")
            await fixture.CallbackTask!;
        var page = Find<LedgerChoiceView>(root, "LedgerChoicePage");
        var notice = Find<InfoBar>(root, "ErrorNotice");
        Check((notice.IsOpen && notice.Message == "削除結果を確認できませんでした。") == sameOwner,
            $"{mode}: 結果不明は同一本人・接続先の一覧にのみ通知する（表示={notice.IsOpen}、通知={notice.Message}）");
        Check(page.SelectedId is null && page.Ledgers.Count == 1 && page.Ledgers.All(row => row.LedgerId != target.LedgerId),
            $"{mode}: 再認証後は取得済みの一覧を未選択で表示する（行数={page.Ledgers.Count}、選択={page.SelectedId}）");
        var reads = fixture.Requests.Skip(before).Where(path => path.StartsWith("/ledgers")).ToArray();
        Check(LedgerDialog<LedgerDeleteDialog>() is null && fixture.DeleteRevisions.SequenceEqual(new[] { target.Revision }) &&
            reads.SequenceEqual(sameOwner ? new[] { "/ledgers", "/ledgers" } : new[] { "/ledgers/open-last", "/ledgers" }),
            $"{mode}: 確認やDELETEを復元せず必要な読取のみ行う（DELETE数={fixture.DeleteRevisions.Count}、通信={string.Join(", ", reads)}）");
    }
}
