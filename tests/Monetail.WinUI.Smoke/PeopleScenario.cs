using Monetail.Domain.Ledgers;
using Monetail.Windows.Presentation.Management;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Monetail.WinUI.Input;
using Monetail.Windows.Client.Transport;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    private async Task CheckPeopleFlow(string output, bool capture)
    {
        using (var fixture = new SyntheticConnection(saved: true))
        {
            var server = new PeopleServer();
            fixture.HasPreviousLedger = true;
            fixture.PeopleHandler = server.HandleAsync;
            fixture.LedgerPermissions = ledger => ledger with { Role = Enum.Parse<LedgerRole>(server.Role), MyPersonId = server.MyPersonId };
            var root = await OpenSyntheticWindow(fixture);
            await StartSyntheticAsync();
            await InvokeAsync(() => Find<Button>(root, "SettingsButton"));
            await Wait(() => Find<ListView>(root, "PeopleList").Items.Count == 2);
            var list = Find<ListView>(root, "PeopleList");
            var add = Find<Button>(root, "AddPersonButton");
            var edit = Find<Button>(root, "EditPersonButton");
            Button Save() => Find<Button>(root, "SavePersonButton");
            TextBox name() => Find<TextBox>(root, "PersonName");
            DateInputBox from() => Find<DateInputBox>(root, "PersonValidFrom");
            DateInputBox to() => Find<DateInputBox>(root, "PersonValidTo");
            Button Cancel() => Find<Button>(root, "CancelPersonButton");
            Check(add.IsEnabled && !edit.IsEnabled, "管理者は人物追加可能、未選択なら編集不可");
            var reads = server.Reads;
            var permissionReads = fixture.Requests.Count(path => path == fixture.LedgerDetailsPath);
            await InvokeAsync(() => add);
            await Wait(() => Find<ContentDialog>(root, "PersonDialog").IsLoaded && !EditorClosed(root));
            await Wait(() => FitsHorizontally(name(), Find<ScrollViewer>(root, "PersonEditorContent")));
            Check(FitsHorizontally(to(), Find<ScrollViewer>(root, "PersonEditorContent")), "人物の入力欄がダイアログの表示領域に収まる");
            Check(name().Text == "" && from().Text == "" && to().Text == "" && server.Reads == reads,
                "人物追加は全欄空欄で開き、追加取得しない");
            Check(Find<Grid>(root, "PeopleContent").Visibility == Visibility.Visible &&
                Find<ContentDialog>(root, "PersonDialog").DefaultButton == ContentDialogButton.None,
                "一覧を背後に残すContentDialogで、入力欄のEnterを既定の保存にしない");
            from().Focus(Microsoft.UI.Xaml.FocusState.Keyboard);
            await Settle();
            from().Text = "not-a-date";
            Cancel().Focus(Microsoft.UI.Xaml.FocusState.Keyboard);
            await Settle();
            Check(from().Text == "not-a-date", "標準キャンセルボタンへの移動では日付を補完しない");
            var cancelledFrom = from();
            await InvokeAsync(() => Cancel());
            await Wait(() => EditorClosed(root));
            Check(cancelledFrom.Text == "not-a-date" && server.Writes.Count == 0, "キャンセル時に日付補完・保存を行わない");

            list.SelectedIndex = 0;
            await InvokeAsync(() => add);
            await WaitMasterInputDialogOpened(Find<ContentDialog>(root, "PersonDialog"));
            name().Text = new string('あ', 101);
            await InvokeAsync(() => Save());
            await Wait(() => Find<TextBlock>(root, "PersonNameError").Visibility == Visibility.Visible);
            Check(name().Text.Length == 101 && server.Writes.Count == 0, "人物名100文字超のエラーは欄の近くへ表示し入力保持");
            name().Text = "  新しい人物  ";
            from().Text = "261001";
            to().Text = "260930";
            await InvokeAsync(() => Save());
            await Wait(() => Find<TextBlock>(root, "PersonPeriodError").Visibility == Visibility.Visible);
            Check(from().Text == "2026/10/01" && to().Text == "2026/09/30" && server.Writes.Count == 0,
                "期間の前後関係は保存前に確認し入力保持");
            await CheckMasterPeriod(root, "PersonValid", Save, () => fixture.Requests.Count);
            Check(Find<TextBlock>(root, "PersonPeriodError").Visibility == Visibility.Visible, "人物：形式修正は既存の期間前後エラーを消さない");
            from().Text = "２０２６０４０１";
            await InvokeAsync(() => Save());
            await Wait(() => list.Items.Count == 3 && EditorClosed(root));
            using (var body = JsonDocument.Parse(server.Writes[^1].Body))
            {
                Check(body.RootElement.GetProperty("name").GetString() == "新しい人物" &&
                    body.RootElement.GetProperty("validFrom").GetString() == "2026-04-01" &&
                    body.RootElement.GetProperty("validTo").ValueKind == JsonValueKind.Null && list.SelectedItem is null && server.Reads == reads,
                    "追加は前後空白除去と日付補完を行い、1応答から一覧へ戻る");
            }

            Check(fixture.Requests.Count(path => path == fixture.LedgerDetailsPath) == permissionReads && add.IsEnabled,
                "人物の追加成功は確認済みの管理権限を維持し、家計簿の再取得を追加しない");

            await InvokeAsync(() => add);
            await Settle();
            name().Text = "再試行の人物";
            server.FailNextSave = true;
            await InvokeAsync(() => Save());
            await Wait(() => Find<InfoBar>(root, "PersonSaveError").IsOpen);
            Check(name().Text == "再試行の人物" && Find<ScrollViewer>(root, "PersonEditorContent").Visibility == Visibility.Visible,
                "人物追加の通信失敗で入力と編集画面を保持");
            var failed = server.Writes[^1].Body;
            server.RateLimitNext = true;
            await InvokeAsync(() => Save());
            var unknown = Find<InfoBar>(root, "PersonSaveError");
            await Wait(() => unknown.IsOpen && unknown.Message.Contains("上限") && Save().IsEnabled);
            Check(unknown.Message.Contains("保存結果を確認できませんでした") && name().IsReadOnly &&
                unknown.ActionButton is null && server.Writes[^1].Body == failed,
                "人物の再送429は結果不明と回数制限を同じInfoBarに示し、固定要求以外を送らない");
            await InvokeAsync(() => Save());
            await Wait(() => list.Items.Count == 4 && EditorClosed(root));
            Check(failed == server.Writes[^1].Body && server.Reads == reads, "人物追加の再送は同じ要求IDと内容を再利用");

            list.SelectedIndex = 0;
            await InvokeAsync(() => edit);
            await WaitMasterInputDialogOpened(Find<ContentDialog>(root, "PersonDialog"));
            Check(name().Text == "父" && server.Reads == reads, "人物編集は一覧の名前・期間・版を使い追加取得しない");
            await Wait(() => ReferenceEquals(Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(root.XamlRoot), name()));
            await CheckMasterPeriod(root, "PersonValid", Save, () => fixture.Requests.Count);
            name().Text = "父・編集中";
            server.ConflictNextSave = true;
            await InvokeAsync(() => Save());
            await Wait(() => Find<InfoBar>(root, "PersonConflict").IsOpen);
            Check(name().Text == "父・編集中" && !Save().IsEnabled && server.Reads == reads, "競合は入力を保持し、再取得も保存もしない");
            if (capture) { await Settle(); await Capture(Find<ContentDialog>(root, "PersonDialog"), output, "10-person-conflict"); }
            Button reload() => (Button)Find<InfoBar>(root, "PersonConflict").ActionButton;
            var writesAtConflict = server.Writes.Count;
            server.FailNextRead = true;
            await InvokeAsync(reload);
            await Wait(() => server.Reads == reads + 1 && reload().IsEnabled);
            reads++;
            Check(name().Text == "父・編集中" && !Save().IsEnabled && server.Writes.Count == writesAtConflict, "再読込失敗後も元の入力を保持し、古い版の書込を禁止");
            server.ChangeOwnPerson("父・再読込時");
            await InvokeAsync(reload);
            await Wait(() => name().Text == "父・再読込時" && Save().IsEnabled);
            reads++;
            Check(server.Reads == reads && server.Writes.Count == writesAtConflict && from().Text == "2020/01/01",
                "確認を重ねず通常GETで開き直し、409受信後の変更を含む値・版へ更新");
            name().Text = "父・保存後";
            await InvokeAsync(() => Save());
            await Wait(() => EditorClosed(root));
            Check(list.SelectedItem is null && ((PersonRow)list.Items[0]).Name == "父・保存後（本人）" && server.Reads == reads,
                "人物編集は新しい版で保存し、成功応答の一覧を表示");

            list.SelectedIndex = 0;
            await InvokeAsync(() => edit);
            await Settle();
            name().Text = "重複する名前";
            server.DuplicateNextSave = true;
            await InvokeAsync(() => Save());
            await Wait(() => Find<TextBlock>(root, "PersonNameError").Visibility == Visibility.Visible);
            Check(name().Text == "重複する名前" && !Find<InfoBar>(root, "PersonConflict").IsOpen && server.Reads == reads,
                "同名エラーは競合と分けて表示し、入力と通信回数を維持");

            server.Role = "Viewer";
            name().Text = "降格後の未保存入力";
            await InvokeAsync(() => Save());
            await Wait(() => Find<InfoBar>(root, "PersonSaveError").IsOpen);
            Check(name().Text == "降格後の未保存入力" && !Save().IsEnabled && server.Reads == reads,
                "権限喪失は同じ画面に入力を残し、再取得も自動遷移もしない");
            await InvokeAsync(() => Cancel());
            await Settle();
            Check(!add.IsEnabled, "権限エラーの応答だけで閉じた後の追加を禁止");
            list.SelectedIndex = 1;
            await Settle();
            Check(!edit.IsEnabled, "降格後は他人の人物編集へ再入場させない");
            list.SelectedIndex = 0;
            await InvokeAsync(() => edit);
            await Settle();
            Check(from().IsReadOnly && to().IsReadOnly && !from().IsTabStop && Save().IsEnabled,
                "降格後も本人の名前は編集可能で期間は読み取り専用");
            name().Text = "本人の名前変更";
            await InvokeAsync(() => Save());
            await Wait(() => EditorClosed(root));
            using (var body = JsonDocument.Parse(server.Writes[^1].Body))
                Check(!body.RootElement.TryGetProperty("validFrom", out _) && !body.RootElement.TryGetProperty("validTo", out _),
                    "本人の名前変更は有効期間の項目を送信しない");

            list.SelectedIndex = 0;
            await InvokeAsync(() => edit);
            await Settle();
            name().Text = "除外後の入力";
            server.Joined = false;
            fixture.CannotOpenLedger = fixture.MalformedLedgerNotFound = true;
            await InvokeAsync(() => Save());
            await Wait(() => Find<ContentDialog>(root, "PersonDialog").PrimaryButtonText == "再試行" && Save().IsEnabled);
            var deniedWrites = server.Writes.Count;
            Check(!EditorClosed(root) && name().Text == "除外後の入力" && ManagementFeature(root) is not null &&
                fixture.Requests.Count(path => path == fixture.LedgerDetailsPath) == 2,
                "個別GETのHTTP404と本文status409の不一致では参加解除を確定せず未保存入力を保持する");
            fixture.MalformedLedgerNotFound = false;
            await InvokeAsync(() => Save());
            await Wait(() => Visible(root, "LedgerChoicePage") && Equals(TransferRuntime("busy"), false));
            Check(EditorClosed(root) && ManagementFeature(root) is null && server.Reads == reads && server.Writes.Count == deniedWrites &&
                fixture.Requests.Count(path => path == fixture.LedgerDetailsPath) == 3,
                "降格と参加解除を個別GETで確認し、参加解除時は未保存入力を破棄して所属一覧へ戻る");
        }

        using (var fixture = new SyntheticConnection(saved: true))
        {
            var server = new PeopleServer();
            fixture.HasPreviousLedger = true;
            fixture.PeopleHandler = server.HandleAsync;
            fixture.LedgerPermissions = ledger => ledger with { Role = Enum.Parse<LedgerRole>(server.Role), MyPersonId = server.MyPersonId };
            var root = await OpenSyntheticWindow(fixture);
            await StartSyntheticAsync();
            await InvokeAsync(() => Find<Button>(root, "SettingsButton"));
            await Wait(() => Find<ListView>(root, "PeopleList").Items.Count == 2);
            await InvokeAsync(() => Find<Button>(root, "AddPersonButton"));
            await Settle();
            Find<TextBox>(root, "PersonName").Text = "破棄する編集";
            var navigation = Find<NavigationView>(root, "ManagementNavigation");
            await InvokeAsync(() => Find<Button>(root, "RecordButton"));
            await Settle();
            Check(!EditorClosed(root) && Find<TextBox>(root, "PersonName").Text == "破棄する編集" &&
                Find<FrameworkElement>(root, "ManagementPage").Visibility == Visibility.Visible && server.Reads == 2,
                "人物ダイアログを開いている間は背後の移動で入力を破棄しない");
            await InvokeAsync(() => Find<Button>(root, "CancelPersonButton"));
            await Wait(() => EditorClosed(root));
            navigation.SelectedItem = Find<NavigationViewItem>(root, "AccountNavigation");
            await Settle();
            navigation.SelectedItem = Find<NavigationViewItem>(root, "PeopleNavigation");
            await Wait(() => server.Reads == 3);
            await InvokeAsync(() => Find<Button>(root, "AddPersonButton"));
            await Settle();
            Check(Find<TextBox>(root, "PersonName").Text == "" && server.Writes.Count == 0,
                "キャンセル後は通常の画面移動ができ、人物追加は空欄から再開");
            if (capture)
            {
                await Wait(() => FitsHorizontally(Find<TextBox>(root, "PersonName"), Find<ScrollViewer>(root, "PersonEditorContent")));
                await Settle();
                await Capture(Find<ContentDialog>(root, "PersonDialog"), output, "11-person-editor");
            }
        }
    }

    private static bool FitsHorizontally(FrameworkElement element, FrameworkElement viewport)
    {
        var position = element.TransformToVisual(viewport).TransformPoint(new(0, 0));
        return element.ActualWidth > 0 && position.X >= -0.5 && position.X + element.ActualWidth <= viewport.ActualWidth + 0.5;
    }

    private sealed class PeopleServer
    {
        private readonly Guid mine = Guid.NewGuid();
        private readonly List<PersonInfo> people;
        private readonly Dictionary<Guid, Guid> requests = [];
        private Guid orderRevision = Guid.NewGuid();
        internal readonly List<(HttpMethod Method, string Body)> Writes = [];
        internal int Reads;
        internal string Role = "Admin";
        internal Guid MyPersonId => mine;
        internal bool Joined = true, FailNextRead, FailNextSave, RateLimitNext, ConflictNextSave, DuplicateNextSave;
        internal bool LoseDeleteResponse, ConflictNextOrder, LoseOrderResponse;
        internal TaskCompletionSource? OrderStarted, ReleaseOrder;
        internal TaskCompletionSource? DeleteStarted, ReleaseDelete;

        internal PeopleServer() => people =
        [
            new(Guid.NewGuid(), "母", new(2026, 4, 1), null, Guid.NewGuid()),
            new(mine, "父", null, null, Guid.NewGuid())
        ];

        internal void ChangeOwnPerson(string name = "父・認証待ち中の変更")
        {
            var position = people.FindIndex(person => person.PersonId == mine);
            people[position] = people[position] with { Name = name, Revision = Guid.NewGuid() };
        }

        internal void ChangePeopleAndOrder()
        {
            people.RemoveAll(person => person.PersonId != mine);
            people.Insert(0, new(Guid.NewGuid(), "子供", null, null, Guid.NewGuid()));
            orderRevision = Guid.NewGuid();
        }

        internal async Task<HttpResponseMessage> HandleAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.Method == HttpMethod.Get)
            {
                Reads++;
                if (FailNextRead)
                {
                    FailNextRead = false;
                    return new(HttpStatusCode.InternalServerError);
                }
                return Json(Result());
            }
            var body = request.Method == HttpMethod.Delete
                ? WriteRequestCapture.Read(request)
                : request.Method == HttpMethod.Post ? await WriteRequestCapture.ReadReplayBodyAsync(request, token)
                : await request.Content!.ReadAsStringAsync(token);
            Writes.Add((request.Method, body));
            if (request.Method == HttpMethod.Delete)
            {
                DeleteStarted?.TrySetResult();
                if (ReleaseDelete is not null) await ReleaseDelete.Task.WaitAsync(token);
            }
            if (request.Method == HttpMethod.Put)
            {
                OrderStarted?.TrySetResult();
                if (ReleaseOrder is not null) await ReleaseOrder.Task.WaitAsync(token);
            }
            if (!Joined) return Denied(HttpStatusCode.NotFound);
            if (RateLimitNext) { RateLimitNext = false; return new(HttpStatusCode.TooManyRequests); }
            if (FailNextSave) { FailNextSave = false; return new(HttpStatusCode.ServiceUnavailable); }
            using var document = JsonDocument.Parse(body);
            var input = document.RootElement;
            if (request.Method == HttpMethod.Post)
            {
                if (Role != "Admin") return Denied(HttpStatusCode.Forbidden);
                var id = input.GetProperty("requestId").GetGuid();
                if (!requests.ContainsKey(id))
                {
                    var created = Guid.NewGuid();
                    requests.Add(id, created);
                    orderRevision = Guid.NewGuid();
                    people.Add(new(created, input.GetProperty("name").GetString()!, Date(input, "validFrom"), Date(input, "validTo"), Guid.NewGuid()));
                }
                return Json(Result());
            }
            if (request.Method == HttpMethod.Put)
            {
                if (Role != "Admin") return Denied(HttpStatusCode.Forbidden);
                if (ConflictNextOrder)
                {
                    ConflictNextOrder = false;
                    ChangePeopleAndOrder();
                }
                if (input.GetProperty("revision").GetGuid() != orderRevision)
                    return RevisionProblem();
                var ids = input.GetProperty("personIds").EnumerateArray().Select(value => value.GetGuid()).ToArray();
                if (ids.Length != people.Count || ids.Distinct().Count() != ids.Length ||
                    !ids.ToHashSet().SetEquals(people.Select(person => person.PersonId)))
                    return new HttpResponseMessage(HttpStatusCode.BadRequest)
                {
                    Content = new StringContent("""{"type":"https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#invalid_input","title":"入力不正","status":400,"detail":"確認してください。","errors":{"personIds":["不正です。"]}}""", System.Text.Encoding.UTF8, "application/problem+json")
                };
                var ordered = ids.Select(id => people.Single(row => row.PersonId == id)).ToArray();
                people.Clear();
                people.AddRange(ordered);
                orderRevision = Guid.NewGuid();
                if (LoseOrderResponse) { LoseOrderResponse = false; return new(HttpStatusCode.ServiceUnavailable); }
                return Json(Result());
            }
            var target = Guid.Parse(request.RequestUri!.Segments[^1]);
            if (Role != "Admin" && (request.Method == HttpMethod.Delete || target != mine || input.TryGetProperty("validFrom", out _) || input.TryGetProperty("validTo", out _)))
                return Denied(HttpStatusCode.Forbidden);
            var position = people.FindIndex(row => row.PersonId == target);
            if (position < 0) return Denied(HttpStatusCode.NotFound);
            if (ConflictNextSave)
            {
                ConflictNextSave = false;
                people[position] = people[position] with { Name = people[position].Name + "・最新", ValidFrom = new(2020, 1, 1), ValidTo = new(2030, 12, 31), Revision = Guid.NewGuid() };
            }
            if (people[position].Revision != input.GetProperty("revision").GetGuid())
                return RevisionProblem();
            if (request.Method == HttpMethod.Delete)
            {
                if (target == mine)
                {
                    return new HttpResponseMessage(HttpStatusCode.Conflict)
                    {
                        Content = new StringContent("""{"type":"https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#referenced","title":"参照が残っています。","status":409,"detail":"参照箇所を確認してください。"}""", System.Text.Encoding.UTF8, "application/problem+json")
                    };
                }
                people.RemoveAt(position);
                orderRevision = Guid.NewGuid();
                if (LoseDeleteResponse) { LoseDeleteResponse = false; return new(HttpStatusCode.ServiceUnavailable); }
                return Json(Result());
            }
            if (DuplicateNextSave)
            {
                DuplicateNextSave = false;
                return new HttpResponseMessage(HttpStatusCode.Conflict)
                {
                    Content = new StringContent("""{"type":"https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#duplicate_name","title":"同じ名前","status":409,"detail":"名前を確認してください。","field":"name"}""", System.Text.Encoding.UTF8, "application/problem+json")
                };
            }
            people[position] = people[position] with
            {
                Name = input.GetProperty("name").GetString()!, Revision = Guid.NewGuid(),
                ValidFrom = input.TryGetProperty("validFrom", out _) ? Date(input, "validFrom") : people[position].ValidFrom,
                ValidTo = input.TryGetProperty("validTo", out _) ? Date(input, "validTo") : people[position].ValidTo
            };
            return Json(Result());
        }

        private PeopleInfo Result() => new(people.ToArray(), orderRevision);
        private static DateOnly? Date(JsonElement input, string name) => input.GetProperty(name).ValueKind == JsonValueKind.Null ? null :
            DateOnly.ParseExact(input.GetProperty(name).GetString()!, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        private static HttpResponseMessage Denied(HttpStatusCode status) =>
            status == HttpStatusCode.NotFound ? NotFoundProblem() :
                ForbiddenProblem();
        private static HttpResponseMessage Json(object value, HttpStatusCode status = HttpStatusCode.OK) => new(status) { Content = JsonContent.Create(value, options: BusinessJson) };
    }
}
