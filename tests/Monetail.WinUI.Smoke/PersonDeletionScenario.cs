using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    private async Task CheckPersonDeletion()
    {
        using (var fixture = new SyntheticConnection(saved: true))
        {
            var server = new PeopleServer();
            var root = await OpenPersonWindow(fixture, server);
            var list = Find<ListView>(root, "PeopleList");
            var delete = Find<Button>(root, "DeletePersonButton");
            Check(!delete.IsEnabled, "人物未選択では削除できない");
            list.SelectedIndex = 1;
            Check(delete.IsEnabled, "管理者は選択した人物の削除確認を開ける");
            await InvokeAsync(() => delete);
            await WaitPersonEditorReady(root);
            var dialog = Find<ContentDialog>(root, "PersonDialog");
            Check(dialog.Title.ToString() == "人物の削除" && dialog.PrimaryButtonText == "削除" &&
                dialog.DefaultButton == ContentDialogButton.Close &&
                Find<TextBlock>(root, "PersonDeleteNotice").Text.Contains("母") &&
                Find<StackPanel>(root, "PersonFields").Visibility == Visibility.Collapsed,
                "人物名を含む削除確認で、既定操作はキャンセル、編集欄は表示しない");
            await InvokeAsync(() => Find<Button>(root, "CancelPersonButton"));
            await Wait(() => EditorClosed(root));
            Check(server.Writes.Count == 0 && server.Reads == 2, "削除のキャンセルは通信を増やさない");

            list.SelectedIndex = 0;
            await InvokeAsync(() => delete);
            await WaitPersonEditorReady(root);
            await InvokeAsync(() => Find<Button>(root, "SavePersonButton"));
            await Wait(() => Find<TextBlock>(root, "PersonSaveError").Visibility == Visibility.Visible);
            Check(Find<TextBlock>(root, "PersonSaveError").Text.Contains("参照") && list.Items.Count == 2,
                "参加者と対応する本人も参照が残っていれば削除せず理由を表示");
            await InvokeAsync(() => Find<Button>(root, "CancelPersonButton"));
            await Wait(() => EditorClosed(root));

            list.SelectedIndex = 1;
            await InvokeAsync(() => delete);
            await WaitPersonEditorReady(root);
            server.ConflictNextSave = true;
            await InvokeAsync(() => Find<Button>(root, "SavePersonButton"));
            await Wait(() => Find<InfoBar>(root, "PersonConflict").IsOpen);
            Check(Equals(((Button)Find<InfoBar>(root, "PersonConflict").ActionButton).Content, "入力を破棄して再読込") &&
                !Find<Button>(root, "SavePersonButton").IsEnabled && server.Reads == 2, "削除競合は再取得せず、古い版での削除を禁止");
            var oldBody = server.Writes[^1].Body;
            await InvokeAsync(() => (Button)Find<InfoBar>(root, "PersonConflict").ActionButton);
            await Wait(() => server.Reads == 3 && Find<Button>(root, "SavePersonButton").IsEnabled);
            Check(Find<TextBlock>(root, "PersonDeleteNotice").Text.Contains("母・最新") &&
                Find<Button>(root, "SavePersonButton").IsEnabled && server.Writes.Count == 2,
                "明示的な切り替えで削除確認を最新の人物名へ更新し、自動削除しない");

            server.DeleteStarted = new();
            server.ReleaseDelete = new();
            await InvokeAsync(() => Find<Button>(root, "SavePersonButton"));
            await Wait(() => server.DeleteStarted.Task.IsCompleted);
            Check(!Find<ContentDialog>(root, "PersonDialog").IsEnabled && !Find<Button>(root, "SavePersonButton").IsEnabled &&
                !Find<Button>(root, "CancelPersonButton").IsEnabled,
                "削除中は確認・キャンセルを無効にして重複操作を止める");
            server.ReleaseDelete.SetResult();
            await Wait(() => EditorClosed(root));
            using var previous = JsonDocument.Parse(oldBody);
            using var sent = JsonDocument.Parse(server.Writes[^1].Body);
            Check(server.Writes[^1].Method == HttpMethod.Delete &&
                sent.RootElement.GetProperty("revision").GetGuid() != previous.RootElement.GetProperty("revision").GetGuid() &&
                list.Items.Count == 1 && list.SelectedItem is null && server.Reads == 3,
                "確認した新しい版で削除し、成功応答だけから一覧を更新");
        }

        using (var fixture = new SyntheticConnection(saved: true))
        {
            var server = new PeopleServer();
            var root = await OpenDeletionConfirmation(fixture, server);
            server.FailNextSave = true;
            await InvokeAsync(() => Find<Button>(root, "SavePersonButton"));
            await Wait(() => Find<TextBlock>(root, "PersonSaveError").Visibility == Visibility.Visible);
            var failedBody = server.Writes.Single().Body;
            Check(!EditorClosed(root) && server.Reads == 2, "削除の通信失敗は確認対象を残し再取得しない");
            await InvokeAsync(() => Find<Button>(root, "SavePersonButton"));
            await Wait(() => EditorClosed(root));
            Check(server.Writes[^1].Body == failedBody && Find<ListView>(root, "PeopleList").Items.Count == 1 && server.Reads == 2,
                "削除の再試行は同じ人物と更新版を送り、応答の一覧へ戻る");
        }

        using (var fixture = new SyntheticConnection(saved: true))
        {
            var server = new PeopleServer();
            var root = await OpenDeletionConfirmation(fixture, server);
            server.LoseDeleteResponse = true;
            await InvokeAsync(() => Find<Button>(root, "SavePersonButton"));
            await Wait(() => Find<TextBlock>(root, "PersonSaveError").Visibility == Visibility.Visible);
            Check(Find<ListView>(root, "PeopleList").Items.Count == 2 && server.Reads == 2,
                "削除の応答喪失では一覧から勝手に消さず確認対象を保持");
            await InvokeAsync(() => Find<Button>(root, "SavePersonButton"));
            await Wait(() => !Find<Button>(root, "SavePersonButton").IsEnabled);
            var list = Find<ListView>(root, "PeopleList");
            await Wait(() => list.Items.Count == 1 && Find<TextBlock>(root, "PersonSaveError").Visibility == Visibility.Visible);
            Check(list.SelectedItem is null && Find<TextBlock>(root, "PersonDeleteNotice").Text.Contains("母") &&
                fixture.Requests.Count(path => path == fixture.LedgerDetailsPath) == 1 && server.Reads == 3 && server.Writes.Count == 2,
                "再送の404では家計簿権限と一覧を確認し、消えた人物の選択を解除。削除確認対象は保持し自動DELETEなし");
            await InvokeAsync(() => Find<Button>(root, "CancelPersonButton"));
            await Wait(() => EditorClosed(root));
            Check(!Find<Button>(root, "DeletePersonButton").IsEnabled && server.Reads == 3,
                "確認を閉じても一覧を重複取得せず、旧対象への削除を再開しない");
            await InvokeAsync(() => Find<Button>(root, "RecordButton"));
            await InvokeAsync(() => Find<Button>(root, "SettingsButton"));
            await Wait(() => server.Reads == 4 && Find<ListView>(root, "PeopleList").Items.Count == 1);
            Check(server.Writes.Count == 2, "明示的な再入場でも追加の削除は送らない");
        }

        using (var fixture = new SyntheticConnection(saved: true))
        {
            var server = new PeopleServer();
            var root = await OpenDeletionConfirmation(fixture, server);
            var dialog = Find<ContentDialog>(root, "PersonDialog");
            var button = Find<Button>(root, "SavePersonButton");
            server.Role = "Viewer";
            fixture.LedgerPermissionFailure = System.Net.HttpStatusCode.ServiceUnavailable;
            await InvokeAsync(() => button);
            await Wait(() => dialog.PrimaryButtonText == "再試行" && button.IsEnabled);

            fixture.LedgerPermissionFailure = null;
            server.Role = "Admin";
            await InvokeAsync(() => button);
            await Wait(() => dialog.PrimaryButtonText == "削除" && button.IsEnabled);
            Check(!EditorClosed(root) && server.Writes.Count == 1 &&
                fixture.Requests.Count(path => path == fixture.LedgerDetailsPath) == 2,
                "権限確認の失敗は削除確認を保持し、再試行では個別GETだけを送る");
            await InvokeAsync(() => Find<Button>(root, "CancelPersonButton"));
            await Wait(() => EditorClosed(root));
        }

        foreach (var removed in new[] { false, true })
        {
            using var fixture = new SyntheticConnection(saved: true);
            var server = new PeopleServer();
            var root = await OpenDeletionConfirmation(fixture, server);
            var deleteButton = Find<Button>(root, "DeletePersonButton");
            var addButton = Find<Button>(root, "AddPersonButton");
            if (removed)
            {
                server.Joined = false;
                fixture.CannotOpenLedger = true;
            }
            else server.Role = "Viewer";
            await InvokeAsync(() => Find<Button>(root, "SavePersonButton"));
            if (removed)
            {
                await Wait(() => Visible(root, "LedgerChoicePage") && Equals(TransferRuntime("busy"), false));
                Check(ManagementFeature(root) is null && server.Reads == 2 &&
                    fixture.Requests.Count(path => path == fixture.LedgerDetailsPath) == 1,
                    "個別GETで参加解除を確認したら削除確認を破棄し、人物を再取得せず所属一覧へ戻る");
                continue;
            }
            await Wait(() => Find<TextBlock>(root, "PersonSaveError").Visibility == Visibility.Visible);
            Check(!Find<Button>(root, "SavePersonButton").IsEnabled && server.Reads == 2 && !EditorClosed(root) &&
                fixture.Requests.Count(path => path == fixture.LedgerDetailsPath) == 1,
                "降格は個別GETで確認し、人物を再取得せず削除を拒否する");
            await InvokeAsync(() => Find<Button>(root, "CancelPersonButton"));
            await Wait(() => EditorClosed(root));
            Check(!deleteButton.IsEnabled && !addButton.IsEnabled,
                "削除拒否の現在権限を閉じた後のボタンにも反映");
            Find<ListView>(root, "PeopleList").SelectedIndex = 0;
            Check(!Find<Button>(root, "DeletePersonButton").IsEnabled && Find<Button>(root, "EditPersonButton").IsEnabled,
                "降格後も本人の名前編集は保ち、本人の削除は許可しない");
        }

        using (var fixture = new SyntheticConnection(saved: true))
        {
            var server = new PeopleServer();
            var root = await OpenDeletionConfirmation(fixture, server);
            fixture.RejectSession = true;
            await InvokeAsync(() => Find<Button>(root, "SavePersonButton"));
            await Wait(() => Visible(root, "LoginPage") && EditorClosed(root));
            fixture.RejectSession = false;
            fixture.CompleteLogin = true;
            await InvokeAsync(() => Find<Button>(root, "LoginButton"));
            await Wait(() => Visible(root, "HomePage"));
            await fixture.CallbackTask!;
            Check(server.Writes.Count == 0 && EditorClosed(root), "削除中の認証失効は共通ログインへ戻り、再認証後に自動削除しない");
        }
    }

    private async Task<FrameworkElement> OpenDeletionConfirmation(SyntheticConnection fixture, PeopleServer server)
    {
        var root = await OpenPersonWindow(fixture, server);
        Find<ListView>(root, "PeopleList").SelectedIndex = 1;
        await InvokeAsync(() => Find<Button>(root, "DeletePersonButton"));
        await WaitPersonEditorReady(root);
        return root;
    }
}
