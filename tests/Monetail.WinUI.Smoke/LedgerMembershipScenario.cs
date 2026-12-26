using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Monetail.Domain.Ledgers;
using Monetail.Windows.Client.Transport;
using Monetail.WinUI.Views;
using Monetail.WinUI.Views.Ledgers;
using Monetail.WinUI.Views.Management;
using Monetail.WinUI.Views.Workspace;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    // 取得、他家計簿の改名、順序保存の成功・競合後の明示再読込をそれぞれ実際の管理入口から実行する。
    private async Task CheckMembershipListReconcilesActiveLedgerAsync()
    {
        foreach (var (source, removed) in new[]
        {
            ("GET", false), ("GET", true), ("PATCH", false), ("PATCH", true),
            ("PUT", false), ("409", false), ("409", true), ("403", false)
        })
        {
            using var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true, ChoiceCount = 2 };
            fixture.AllowOtherRename();
            var server = new ParticipantsServer(fixture.AccountId);
            var originalPersonId = server.OwnPersonId;
            fixture.PeopleHandler = server.PeopleAsync;
            fixture.ParticipantsHandler = server.HandleAsync;
            fixture.LedgerPermissions = row => row with { Role = server.Deny ? LedgerRole.Viewer : LedgerRole.Admin, MyPersonId = server.OwnPersonId };
            var root = await OpenSyntheticWindow(fixture);
            await StartSyntheticAsync();
            await InvokeAsync(() => Find<Button>(root, "SettingsButton"));
            await Wait(() => Visible(root, "ManagementPage") && Equals(TransferRuntime("busy"), false));
            var settings = Find<ManagementPage>(root, "ManagementPage");
            var model = settings.ViewModel;
            var context = model.Context;
            var ledgerId = context.LedgerId;
            var navigation = Find<NavigationView>(root, "ManagementNavigation");
            navigation.SelectedItem = Find<NavigationViewItem>(root, "ParticipantsNavigation");
            await Wait(() => ManagementFeature(root) is ParticipantsPage participants &&
                participants.FindName("ParticipantsList") is ListView { Items.Count: 2 } && Equals(TransferRuntime("busy"), false));
            Check(model.Participants.Info is not null && context.Permissions is { CurrentRole: LedgerRole.Admin } permission &&
                permission.MyPersonId == originalPersonId && context.Api.CachedPeople(ledgerId) is not null,
                source + "の検証前に管理者の参加者データ、本人対応、人物キャッシュを取得する");
            navigation.SelectedItem = Find<NavigationViewItem>(root, "LedgersNavigation");
            await Wait(() => settings.LedgerChoices?.Ledgers.Count == 2 && Equals(TransferRuntime("busy"), false));
            var choices = settings.LedgerChoices!;
            var list = Find<ListView>(choices, "LedgerChoices");
            var other = choices.Ledgers.Single(row => row.LedgerId != ledgerId);

            LedgerRenameDialog? rename = null;
            LedgerOrderView? order = null;
            if (source is "PATCH" or "403")
            {
                list.SelectedIndex = source == "403" ? 0 : 1;
                await InvokeAsync(() => Find<Button>(choices, "EditLedgerButton"));
                rename = await RenameReadyAsync();
                Find<TextBox>(rename, "RenameText").Text = "別の家計簿の改名";
            }
            else if (source != "GET")
            {
                await InvokeAsync(() => Find<Button>(choices, "LedgerOrderButton"));
                order = (LedgerOrderView)Find<ContentControl>(choices, "OrderHost").Content;
                Find<ListView>(order, "LedgerOrderRows").SelectedIndex = 0;
                await InvokeAsync(() => Find<Button>(order, "MoveLedgerDown"));
            }

            if (removed)
                fixture.RemoveFirstMembership();
            else
            {
                server.Deny = true;
                if (source == "403")
                    fixture.LedgerPermissionFailure = System.Net.HttpStatusCode.ServiceUnavailable;
                if (source == "409")
                    fixture.ChangeAccountOrder();
            }
            var before = fixture.Requests.Count;
            if (source == "GET")
                await InvokeAsync(() => Find<Button>(choices, "RefreshLedgerListButton"));
            else if (rename is not null)
                await InvokeAsync(() => LedgerSwitchFooter(rename, true));
            else
                await InvokeAsync(() => Find<Button>(order!, "SaveLedgerOrder"));
            if (source == "403")
            {
                await Wait(() => rename!.Model.NeedsPermissionCheck && Equals(TransferRuntime("busy"), false));
                await InvokeAsync(() => LedgerSwitchFooter(rename!, false));
                await Wait(() => TransferRuntime("renameDialog") is null && Equals(TransferRuntime("busy"), false));
                Check(context.Permissions is null && !context.CanOperate && model.Participants.Info is null &&
                    !model.ParticipantsVisible &&
                    Find<NavigationViewItem>(root, "ParticipantsNavigation").Visibility == Visibility.Collapsed &&
                    fixture.Requests.Skip(before).SequenceEqual(new[] { fixture.LedgerDetailsPath, fixture.LedgerDetailsPath }),
                    "現在対象の改名403・確認GET503は取得済みのAdminデータと操作を停止し自動取得を重ねない");
                await StartLedgerAdditionFromListAsync(root);
                await InvokeAsync(() => Find<Button>(root, "CancelLedgerCreation"));
                await Wait(() => Visible(root, "ManagementPage") && Equals(TransferRuntime("busy"), false));
                choices = Find<ManagementPage>(root, "ManagementPage").LedgerChoices!;
                list = Find<ListView>(choices, "LedgerChoices");
                list.SelectedIndex = 0;
                Check(!Find<Button>(choices, "EditLedgerButton").IsEnabled && context.Permissions is null &&
                    !context.CanOperate && !model.ParticipantsVisible,
                    "管理一覧から追加・キャンセルしても未確認の現在家計簿と旧Adminを復活させない");
                list.SelectedIndex = 1;
                Check(Find<Button>(choices, "EditLedgerButton").IsEnabled &&
                    fixture.Requests.Skip(before).SequenceEqual(new[] { fixture.LedgerDetailsPath, fixture.LedgerDetailsPath }),
                    "管理一覧の再生成後も別家計簿は確認済みのままで追加通信しない");
                fixture.LedgerPermissionFailure = null;
                server.Deny = false;
                await InvokeAsync(() => Find<Button>(choices, "RefreshLedgerListButton"));
                await Wait(() => list.SelectedIndex == -1 && Equals(TransferRuntime("busy"), false));
                list.SelectedIndex = 0;
                Check(Find<Button>(choices, "EditLedgerButton").IsEnabled && context.Permissions?.CurrentRole == LedgerRole.Admin &&
                    model.ParticipantsVisible && fixture.Requests.Skip(before).SequenceEqual(
                        new[] { fixture.LedgerDetailsPath, fixture.LedgerDetailsPath, "/ledgers" }),
                    "管理一覧の明示更新で現在対象のAdminを再確認した後だけ入口を再開する");
                continue;
            }

            await Wait(() => Equals(TransferRuntime("busy"), false) && TransferRuntime("renameDialog") is null);
            string[] expectedRequests = source switch
            {
                "GET" => ["/ledgers"],
                "PATCH" => [$"/ledgers/{other.LedgerId:D}"],
                "409" => ["/ledgers/order", "/ledgers"],
                _ => ["/ledgers/order"]
            };
            if (source == "409")
            {
                Check(choices.Order is { IsConflicted: true, HasOrderChanges: true } &&
                    !Find<Button>(order!, "SaveLedgerOrder").IsEnabled && order!.Model.Selected is not null &&
                    fixture.Requests.Skip(before).SequenceEqual(new[] { "/ledgers/order" }),
                    "競合だけでは旧順序・選択を保持し、再取得や保存を行わない");
                // 参加者画面の一覧は離脱時に破棄される。残る管理入口と権限・人物キャッシュを確認する。
                Check(context.Permissions is { CurrentRole: LedgerRole.Admin } retained && retained.MyPersonId == originalPersonId &&
                    model.ParticipantsVisible && context.Api.CachedPeople(ledgerId) is not null,
                    "競合だけでは取得済みの権限・本人対応・人物キャッシュを変えない");
                await InvokeAsync(() => Find<Button>(order!, "ReloadLedgerOrder"));
                await Wait(() => Equals(TransferRuntime("busy"), false) &&
                    (removed ? Visible(root, "LedgerChoicePage") : !order!.Model.IsConflicted));
            }
            Check(fixture.Requests.Skip(before).SequenceEqual(expectedRequests),
                source + "の最新一覧は追加GET・開くPOSTなしで反映する");

            if (removed)
            {
                Check(Visible(root, "LedgerChoicePage") && context.IsDisposed &&
                    context.Api.CachedPeople(ledgerId) is null && context.Api.LedgerPermissions(ledgerId)?.CurrentRole is null,
                    source + "の最新一覧から開いていた家計簿が消えたら管理・キャッシュ・本人権限を破棄する");
                var remaining = Find<LedgerChoiceView>(root, "LedgerChoicePage");
                Check(remaining.Order is null && remaining.Ledgers.Select(row => row.LedgerId).SequenceEqual(new[] { other.LedgerId }) &&
                    Find<ListView>(remaining, "LedgerChoices").SelectedIndex == -1 &&
                    TransferRuntime("currentLedger") is null && fixture.Requests.Skip(before).SequenceEqual(expectedRequests),
                    source + "の参加解除では残った家計簿だけを未選択で表示し再取得・再オープンしない");
            }
            else
            {
                Check(Visible(root, "ManagementPage") && context.Permissions is { CurrentRole: LedgerRole.Viewer, MyPersonId: null } &&
                    !model.ParticipantsVisible && model.Participants.Info is null &&
                    Find<NavigationViewItem>(root, "ParticipantsNavigation").Visibility == Visibility.Collapsed,
                    source + "の最新一覧の降格・本人対応解除を反映し、旧Adminの参加者入口とデータを破棄する");
                Check(Find<TextBlock>(root, "LedgerName").Text == "家族の家計簿" &&
                    context.LedgerId == ledgerId && !context.IsDisposed,
                    source + "の降格だけでは同じ家計簿の表示を維持する");
                if (source == "409")
                    Check(choices.Order is { IsConflicted: false, HasOrderChanges: false, Selected: null } &&
                        Find<Button>(order!, "SaveLedgerOrder").IsEnabled,
                        "明示したGETの成功後にだけ、検証済みの順序版で並び順の編集を再開する");
            }
        }
    }
}
