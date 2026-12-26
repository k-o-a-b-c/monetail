using Monetail.Windows.Authentication;
using System.Net;
using System.Reflection;
using Microsoft.UI.Xaml.Controls;
using Monetail.Windows.Client.Transport;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    private async Task CheckStartupBoundaries()
    {
        foreach (var count in new[] { 0, 1, 2 })
        {
            using var fixture = new SyntheticConnection(saved: true) { ChoiceCount = count };
            var root = await OpenSyntheticWindow(fixture);
            await StartSyntheticAsync();
            const string destination = "LedgerChoicePage";
            Check(Visible(root, destination) && Startup(root) is null && fixture.Requests.Take(3).SequenceEqual(
                (string[])["/auth/me", "/ledgers/open-last", "/ledgers"]) &&
                fixture.Requests.Count(path => path == "/ledgers/open-last") == 1 &&
                !fixture.Requests.Any(path => path.EndsWith("/open", StringComparison.Ordinal)),
                $"通常起動の所属{count}件は件数にかかわらず家計簿を自動で開かず、未選択の所属一覧へ進む");
            if (count == 0)
            {
                await StartLedgerAdditionFromListAsync(root);
                await InvokeAsync(() => Find<Button>(root, "CancelLedgerCreation"));
                await Wait(() => Visible(root, "LedgerChoicePage"));
                Check(Find<ListView>(root, "LedgerChoices").Items.Count == 0 && fixture.Requests.Count == 3,
                    "空の一覧から開いた作成を取消しても、その一覧へ通信なしで戻る");
                fixture.ChoiceCount = 1;
                fixture.HasPreviousLedger = true;
                var before = fixture.Requests.Count;
                await InvokeAsync(() => Find<Button>(root, "RefreshLedgerListButton"));
                await Wait(() => Find<ListView>(root, "LedgerChoices").Items.Count == 1);
                Check(Find<ListView>(root, "LedgerChoices").SelectedItem is null &&
                    fixture.Requests.Skip(before).SequenceEqual(new[] { "/ledgers" }),
                    "一覧を更新するとGETの結果を未選択で表示し、最後の家計簿を開かない");
            }
            if (count == 1)
            {
                // 起動中の別Windowで想定外の例外が起きても、このWindowの接続はそのまま使える。
                using var other = new SyntheticConnection(saved: true)
                {
                    ConnectionGate = new(TaskCreationOptions.RunContinuationsAsynchronously)
                };
                var failedWindow = WindowComposition.Open(other.CreateConnection);
                var start = failedWindow.StartAsync();
                await Wait(() => other.Requests.Contains("/auth/me"));
                var failure = new NotSupportedException("合成の起動失敗");
                other.ConnectionGate.SetException(failure);
                try
                {
                    await start;
                    throw new InvalidOperationException("予期しない起動失敗が通知されませんでした。");
                }
                catch (NotSupportedException error) when (ReferenceEquals(error, failure)) { }
                Check(other.HttpWasDisposed(), "非同期起動失敗は元の例外を維持し、失敗したWindowの接続を破棄する");

                var page = Find<Monetail.WinUI.Views.LedgerChoiceView>(root, "LedgerChoicePage");
                var choices = Find<ListView>(page, "LedgerChoices");
                var open = Find<Button>(page, "OpenLedgerButton");
                Check(choices.Items.Count == 1 && choices.SelectedItem is null && !open.IsEnabled &&
                    fixture.Requests.Count == 3 && TransferRuntime("currentLedger") is null,
                    "所属1件も未選択・開く無効で開始し、一覧を表示しただけでは最終選択を変更しない");
                choices.SelectedIndex = 0;
                Check(open.IsEnabled && fixture.Requests.Count == 3,
                    "1件の家計簿を選択しても開くを押すまでは通信しない");
                var displayed = choices.ItemsSource;
                var selected = choices.SelectedItem;
                fixture.ChoiceCount = 2;
                fixture.WrongLedgerListMedia = true;
                await InvokeAsync(() => Find<Button>(root, "RefreshLedgerListButton"));
                await Wait(() => Find<InfoBar>(root, "ErrorNotice").IsOpen && Equals(TransferRuntime("busy"), false));
                Check(ReferenceEquals(choices.ItemsSource, displayed) && ReferenceEquals(choices.SelectedItem, selected) &&
                    open.IsEnabled &&
                    fixture.Requests.Count == 4 && fixture.Requests[^1] == "/ledgers",
                    "一覧更新の成功応答が不正な場合は表示中の一覧・選択・順序版を保持する");
                Check(!Find<Button>(page, "LedgerOrderButton").IsEnabled &&
                    Equals(Find<Button>(page, "RefreshLedgerListButton").Content, "再試行") && fixture.OrderWrites.Count == 0,
                    "取得失敗後は既存選択を閲覧できるが最新全件の確認前に並び順を保存できない");
                var beforeCancel = fixture.Requests.Count;
                await StartLedgerAdditionFromListAsync(root);
                await InvokeAsync(() => Find<Button>(root, "CancelLedgerCreation"));
                await Wait(() => Visible(root, "LedgerChoicePage") && Equals(TransferRuntime("busy"), false));
                page = Find<Monetail.WinUI.Views.LedgerChoiceView>(root, "LedgerChoicePage");
                choices = Find<ListView>(page, "LedgerChoices");
                open = Find<Button>(page, "OpenLedgerButton");
                Check(choices.Items.Count == 1 && !Find<Button>(page, "LedgerOrderButton").IsEnabled &&
                    Equals(Find<Button>(page, "RefreshLedgerListButton").Content, "再試行") &&
                    fixture.Requests.Count == beforeCancel,
                    "一覧取得失敗後の追加・キャンセルでも古い行は閲覧可能、並び順編集と再取得待ちは維持する");
                fixture.WrongLedgerListMedia = false;
                await InvokeAsync(() => Find<Button>(page, "RefreshLedgerListButton"));
                await Wait(() => choices.Items.Count == 2 && Equals(TransferRuntime("busy"), false));
                Check(Find<Button>(page, "LedgerOrderButton").IsEnabled && choices.SelectedIndex == -1,
                    "明示的な再取得が成功した後だけ順序編集を再開する");
                choices.SelectedIndex = 0;
                await InvokeAsync(() => open);
                await Wait(() => Visible(root, "HomePage") && Equals(TransferRuntime("busy"), false));
                Check(fixture.Requests.Count(path => path.EndsWith("/open", StringComparison.Ordinal)) == 1 &&
                    TransferRuntime("currentLedger") is not null,
                    "開くの明示操作で初めて既存APIを1回呼び、家計簿を開く");
            }
        }

        using (var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true })
        {
            var root = await OpenSyntheticWindow(fixture);
            await StartSyntheticAsync();
            var tokens = fixture.Tokens.Current;
            var ledger = TransferRuntime("currentLedger");
            var retry = TransferRuntime("authentication");
            var requests = fixture.Requests.Count;
            var run = typeof(MainWindow).GetMethod("RunAsync", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new InvalidOperationException("共通操作がありません。");
            (Exception Error, string Message)[] failures =
            [
                (new LedgerRequestException(HttpStatusCode.NotFound), "この家計簿は開けません。参加状態を確認してください。"),
                (new LedgerRequestException(HttpStatusCode.Forbidden), "この操作を行う権限がありません。"),
                (new LedgerRequestException(HttpStatusCode.TooManyRequests), "操作回数の上限に達しました。しばらく待って再試行してください。"),
                (new LedgerRequestException(HttpStatusCode.BadRequest), "家計簿の操作を完了できませんでした。内容を確認して再試行してください。"),
                (new CategoryRequestException(HttpStatusCode.BadRequest, "invalid_input", null), "科目一覧を取得できませんでした。参加状態と権限を確認してください。"),
                (new PaymentMethodRequestException(HttpStatusCode.BadRequest, "invalid_input", null), "支払方法一覧を取得できませんでした。参加状態と権限を確認してください。"),
                (new PeopleRequestException(HttpStatusCode.TooManyRequests, null, null), "操作回数の上限に達しました。しばらく待って再試行してください。"),
                (new PeopleRequestException(HttpStatusCode.BadRequest, "invalid_input", null), "人物一覧を取得できませんでした。家計簿への参加状態と権限を確認してください。"),
                (new ApiConnectionException(), "サーバーに接続できませんでした。接続先と通信状態を確認してください。"),
                (new IOException("合成の保存先障害"), "設定・認証情報を読み書きできませんでした。保存先へのアクセスを確認してください。")
            ];
            foreach (var (error, message) in failures)
            {
                Func<Task> action = () => Task.FromException(error);
                await (Task)(run.Invoke(window, [action, null]) ?? throw new InvalidOperationException("操作結果がありません。"));
                var notice = Find<InfoBar>(root, "ErrorNotice");
                Check(notice.IsOpen && notice.Message == message && Visible(root, "HomePage") && FailureScreen(root) is null &&
                    Equals(TransferRuntime("busy"), false) && ReferenceEquals(TransferRuntime("authentication"), retry) &&
                    Equals(TransferRuntime("currentLedger"), ledger) && ReferenceEquals(fixture.Tokens.Current, tokens) &&
                    fixture.Requests.Count == requests,
                    $"通常業務の{error.GetType().Name}/{message}は共有通知だけで、失敗Page・再送・認証削除へ進まない");
            }
        }
    }
}
