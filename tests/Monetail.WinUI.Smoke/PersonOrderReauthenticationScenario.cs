using Monetail.Domain.Ledgers;
using Monetail.Windows.Authentication;
using Monetail.WinUI.Views.Management;
using Monetail.Windows.Presentation.Management;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Monetail.Windows.Client;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    private async Task CheckPersonOrderReauthentication()
    {
        using (var fixture = new SyntheticConnection(saved: true))
        {
            var server = new PeopleServer();
            var root = await RejectPersonOrderSession(fixture, server);
            var rejected = fixture.RejectedPeopleBodies.Single();
            server.ChangeOwnPerson();
            fixture.LedgerPermissionFailure = System.Net.HttpStatusCode.Forbidden;
            fixture.RejectSession = false;
            fixture.CompleteLogin = true;
            await InvokeAsync(() => Find<Button>(root, "LoginButton"));
            await Wait(() => Visible(root, "FailurePage") && Find<Button>(root, "RetryButton").IsEnabled);
            await fixture.CallbackTask!;
            Check(!Visible(root, "ManagementPage") && OrderVisible(root) && server.Writes.Count == 0 && server.Reads == 2 &&
                fixture.Requests.Count(path => path == fixture.LedgerDetailsPath) == 1,
                "権限確認の403は降格や参加解除と断定せず、入力を表示せずに確認の再試行を待つ");
            fixture.LedgerPermissionFailure = null;
            await InvokeAsync(() => Find<Button>(root, "RetryButton"));
            await Wait(() => Visible(root, "ManagementPage") && OrderVisible(root) && Find<Button>(root, "CancelPersonOrderButton").IsEnabled);
            Check(Find<TextBlock>(root, "PersonOrderRestoredNotice").Visibility == Visibility.Visible &&
                ((PersonRow)Find<ListView>(root, "PersonOrderList").Items[0]).Name == "父・認証待ち中の変更（本人）" &&
                server.Writes.Count == 0 && server.Reads == 3,
                "同じ本人の再ログインで未保存順を復元し、表示名だけ最新へ更新して自動保存しない");
            Check(fixture.Requests.Count(path => path == "/ledgers/open-last") == 1 &&
                fixture.Requests.Count(path => path == fixture.LedgerDetailsPath) == 2 &&
                !fixture.Requests.Any(path => path.EndsWith("/open", StringComparison.Ordinal)),
                "並び順の復帰も元の家計簿を直接開き、既存の本人・権限確認を共用");
            await InvokeAsync(() => Find<Button>(root, "SavePersonOrderButton"));
            await Wait(() => !OrderVisible(root));
            Check(server.Writes.Single().Body == rejected, "復元後の明示保存も元の全ID順と全体更新版を維持");
        }

        using (var fixture = new SyntheticConnection(saved: true))
        {
            var server = new PeopleServer();
            var root = await RejectPersonOrderSession(fixture, server);
            server.ChangePeopleAndOrder();
            await LoginAgainPersonOrder(fixture, root);
            var list = Find<ListView>(root, "PersonOrderList");
            Check(list.Items.Cast<PersonRow>().Any(row => row.Name == "母") &&
                !list.Items.Cast<PersonRow>().Any(row => row.Name == "子供") && server.Writes.Count == 0,
                "認証待ちに人物が増減しても未保存のID順を黙って補正しない");
            await InvokeAsync(() => Find<Button>(root, "SavePersonOrderButton"));
            await Wait(() => Find<InfoBar>(root, "PersonOrderNotice").IsOpen);
            Check(list.Items.Cast<PersonRow>().Any(row => row.Name == "母") && !Find<Button>(root, "SavePersonOrderButton").IsEnabled &&
                server.Writes.Single().Body == fixture.RejectedPeopleBodies.Single() && server.Reads == 3,
                "復元した旧版が競合しても未保存順の自動置換はしない");
            await InvokeAsync(() => Find<Button>(root, "ReloadPersonOrderButton"));
            await Wait(() => ((PersonRow)list.Items[0]).Name == "子供" && Find<Button>(root, "SavePersonOrderButton").IsEnabled);
            Check(server.Reads == 4 && server.Writes.Count == 1, "同じ本人・接続先で明示したGETのみが編集を再開する");
        }

        foreach (var removed in new[] { false, true })
        {
            using var fixture = new SyntheticConnection(saved: true);
            var server = new PeopleServer();
            var root = await RejectPersonOrderSession(fixture, server);
            using var rejected = JsonDocument.Parse(fixture.RejectedPeopleBodies.Single());
            var ids = rejected.RootElement.GetProperty("personIds").EnumerateArray().Select(value => value.GetGuid()).ToArray();
            fixture.CannotOpenLedger = removed;
            server.Role = "Viewer";
            fixture.LedgerPermissions = ledger => ledger with { Role = LedgerRole.Viewer, MyPersonId = server.MyPersonId };
            if (removed)
            {
                fixture.RejectSession = false;
                fixture.CompleteLogin = true;
                await InvokeAsync(() => Find<Button>(root, "LoginButton"));
                await Wait(() => Visible(root, "LedgerChoicePage") && Equals(TransferRuntime("busy"), false));
                await fixture.CallbackTask!;
                Check(!OrderVisible(root) && server.Reads == 2 && server.Writes.Count == 0,
                    "参加解除が確定したら未保存順を破棄し、人物一覧を取得しない");
                continue;
            }
            await LoginAgainPersonOrder(fixture, root);
            var list = Find<ListView>(root, "PersonOrderList");
            list.SelectedIndex = 0;
            Check(list.Items.Cast<PersonRow>().Select(row => row.Person.PersonId).SequenceEqual(ids) &&
                !Find<Button>(root, "SavePersonOrderButton").IsEnabled && !Find<Button>(root, "MovePersonDownButton").IsEnabled &&
                server.Writes.Count == 0 && server.Reads == 3, "降格後も最新の人物一覧を取得し、未保存順を保持して保存を禁止する");
        }

        foreach (var changedServer in new[] { false, true })
        {
            using var fixture = new SyntheticConnection(saved: true);
            var server = new PeopleServer();
            var root = await RejectPersonOrderSession(fixture, server);
            var model = ((PeoplePage)ManagementFeature(root)!).ViewModel;
            fixture.RejectSession = false;
            if (changedServer)
            {
                fixture.Settings.Save(ApiEndpoint.Parse("https://other.example.test/"));
                fixture.Tokens.Current = new("synthetic-access", "synthetic-refresh", DateTimeOffset.UtcNow.AddMinutes(10));
                await StartSyntheticAsync(reloadSettings: true);
            }
            else
            {
                fixture.AccountId = Guid.NewGuid();
                fixture.CompleteLogin = true;
                await InvokeAsync(() => Find<Button>(root, "LoginButton"));
                await Wait(() => Visible(root, "HomePage"));
                await fixture.CallbackTask!;
            }
            Check(Visible(root, "HomePage") && !OrderVisible(root) &&
                ManagementFeature(root) is null && model.OrderRows.Count == 0 && !model.IsOrdering && server.Writes.Count == 0,
                changedServer ? "別の接続先へ未保存順を引き継がない" : "別のアカウントへ未保存順を引き継がない");
            var requests = changedServer ? fixture.OtherServerRequests : fixture.Requests;
            Check(!requests.Any(path => path.EndsWith("/open", StringComparison.Ordinal)),
                "本人または接続先が違えば元の並び順の家計簿を自動で開かない");
        }
    }

    private async Task<FrameworkElement> RejectPersonOrderSession(SyntheticConnection fixture, PeopleServer server)
    {
        var root = await OpenPersonOrderWindow(fixture, server);
        Find<ListView>(root, "PersonOrderList").SelectedIndex = 1;
        await InvokeAsync(() => Find<Button>(root, "MovePersonUpButton"));
        fixture.RejectSession = true;
        await InvokeAsync(() => Find<Button>(root, "SavePersonOrderButton"));
        await Wait(() => Visible(root, "LoginPage") && Find<Button>(root, "LoginButton").IsEnabled);
        return root;
    }

    private static async Task LoginAgainPersonOrder(SyntheticConnection fixture, FrameworkElement root)
    {
        fixture.RejectSession = false;
        fixture.CompleteLogin = true;
        await InvokeAsync(() => Find<Button>(root, "LoginButton"));
        await Wait(() => OrderVisible(root) && Find<Button>(root, "CancelPersonOrderButton").IsEnabled);
        await fixture.CallbackTask!;
    }
}
