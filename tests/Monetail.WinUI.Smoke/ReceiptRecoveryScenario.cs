using Microsoft.UI.Dispatching;
using Monetail.Windows.Authentication;
using Monetail.Windows.Presentation.Management;
using Monetail.Windows.Presentation.Receipts;
using System.Net;
using System.Reflection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Monetail.WinUI.Input;
using Monetail.Windows.Client;
using Monetail.Windows.Client.Receipts;
using Monetail.Windows.Client.Transport;
using Windows.Graphics;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    private async Task ExpireReceiptLogin(SyntheticConnection fixture)
    {
        var retainedPage = ((FrameworkElement)window!.Content).FindName("WorkspaceHost") is Frame host ? host.Content : null;
        fixture.RejectSession = fixture.RejectAuthentication = true;
        var connection = (ClientConnection)(TransferRuntime("connection") ?? throw new InvalidOperationException("接続がありません。"));
        // 保存APIは未接続。実HTTPの401を共通RunAsyncへ渡し、製品の認証退避入口から検証する。
        var ledger = ((Guid LedgerId, string Name))(TransferRuntime("currentLedger") ?? throw new InvalidOperationException("家計簿がありません。"));
        Func<Task> action = async () => { await connection.Api.ListPeopleAsync(ledger.LedgerId); };
        var run = typeof(MainWindow).GetMethod("RunAsync", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("共通操作がありません。");
        await (Task)(run.Invoke(window, [action, null]) ?? throw new InvalidOperationException("操作がありません。"));
        if (ReceiptEditing is not null || TransferEditing is not null)
            Check(ReferenceEquals(retainedPage, ((Frame)((FrameworkElement)window!.Content).FindName("WorkspaceHost")).Content), "401退避は入力中の記録Pageそのものを再生成せず保持する");
    }
    private async Task CompleteReceiptLogin(SyntheticConnection fixture, FrameworkElement root, bool expiresAgain = false, bool editorRetained = true)
    {
        fixture.RejectSession = fixture.RejectAuthentication = false;
        fixture.CompleteLogin = true;
        var browser = fixture.BrowserOpens;
        await InvokeAsync(() => Find<Button>(root, "LoginButton"));
        await Wait(() => fixture.BrowserOpens > browser && Equals(TransferRuntime("busy"), false) && (expiresAgain
            ? Visible(root, "LoginPage")
            : Visible(root, editorRetained ? "ReceiptEditorPage" : "HomePage") && ReceiptRecoveryMessage != "マスタ情報を読み込み中…"));
        if (fixture.CallbackTask is { } callback)
            await callback;
    }
    private async Task CheckReceiptReauthentication()
    {
        foreach (var existing in new[] { false, true })
        {
            using var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true };
            var server = new ReceiptRecoveryServer(fixture);
            var root = await OpenSyntheticWindow(fixture);
            await StartSyntheticAsync();
            await window!.OpenReceiptEditorAsync(existing ? server.Id : null);
            var originalWindow = window ?? throw new InvalidOperationException();
            var editor = ReceiptEditing ?? throw new InvalidOperationException("レシート編集がありません。");
            if (!existing)
            {
                Find<ComboBox>(root, "ReceiptCategoryChoice").SelectedIndex = 0;
                await InvokeAsync(() => Find<Button>(root, "ReceiptCategoryAdd"));
            }
            else
            {
                ReceiptView.ActivateReceiptCategory(editor.Groups[0].Key);
                Find<ListView>(root, "ReceiptDetailsList").SelectedIndex = 0;
                await Wait(() => editor.SelectedDetailKey is not null);
            }
            var editorModel = ReceiptView.ViewModel;
            var draft = editor.Draft;
            var parent = editorModel?.ParentInput;
            var input = ReceiptView.ViewModel?.DetailInput;
            var groupKey = editor.SelectedGroupKey;
            var detailKey = editor.SelectedDetailKey;
            var revision = editor.Revision;
            var price = Find<TextBox>(root, "ReceiptItemPrice");
            await ActivateReceiptInputWindowAsync();
            // Frameの初回フォーカスが確定してから未確定入力を設定する。
            await Settle();
            await FocusTransferControl(price);
            price.Text = "12x";
            price.Select(1, 2);
            var peoplePanel = Find<StackPanel>(root, "ReceiptDetailPeople");
            var people = peoplePanel.Children.OfType<CheckBox>().ToArray();
            Check(people.Length == server.Payments.People().People.Length, "確定日の人物候補をすべて表示する");
            // 未確定の日付では未選択の人物は候補外。認証による再生成と候補の脱落を混同しないよう全員を選ぶ。
            foreach (var person in people)
                person.IsChecked = true;
            var date = Find<DateInputBox>(root, "ReceiptDate");
            var focusChanges = new List<string>();
            date.LosingFocus += (_, args) => focusChanges.Add($"losing:suppress={date.SuppressCompletion},readonly={date.IsReadOnly},enabled={date.IsEnabled},target={args.NewFocusedElement?.GetType().Name}");
            date.LostFocus += (_, _) => focusChanges.Add($"lost:preserved={date.Text == "2026/"}");
            date.Text = "2026/";
            Find<TimeInputBox>(root, "ReceiptTime").Text = "9:";
            Find<TextBox>(root, "ReceiptInterval").Text = "2x";
            Find<TextBox>(root, "ReceiptItemMemo").Text = "未反映メモ";
            var tax = editor.Draft?.Tax;
            await Wait(() => editorModel!.ConfirmedDate is null &&
                input!.Values.PersonIds.Count == people.Length && people.All(p => p.IsChecked == true && peoplePanel.Children.Contains(p)));
            var scroller = Find<ScrollViewer>(root, "ReceiptInputScroller");
            scroller.UpdateLayout();
            scroller.ChangeView(null, Math.Min(150, scroller.ScrollableHeight), null, true);
            await Settle();
            var offset = scroller.VerticalOffset;
            var dirty = editor.NeedsLeaveConfirmation;
            var reads = server.Details;
            Check(price.Text == "12x" && date.Text == "2026/", "認証退避前に未確定の単価/日付を保持する: " + string.Join(";", focusChanges));
            await ExpireReceiptLogin(fixture);
            await Wait(() => Visible(root, "LoginPage"));
            var context = ReceiptRecoveryPosition;
            string RetentionDiagnostic() => $"positionPresent={context is not null}; samePosition={ReferenceEquals(context, ReceiptRecoveryPosition)}; pricePreserved={price.Text == "12x"}; datePreserved={date.Text == "2026/"}; recovery={ReceiptRecoveryMessage}; suppress={date.SuppressCompletion}; focusChanges={string.Join(";", focusChanges)}";
            Check(context is not null && price.Text == "12x" && date.Text == "2026/", "401直後の未確定入力と最初の編集位置を保持する: " + RetentionDiagnostic());
            Check(ReferenceEquals(editor, ReceiptEditing) && ReferenceEquals(draft, editor.Draft) && ReferenceEquals(editorModel, ReceiptView.ViewModel) && ReferenceEquals(parent, ReceiptView.ViewModel?.ParentInput) &&
                ReferenceEquals(input, ReceiptView.ViewModel?.DetailInput) && !VisibleAncestors(Find<Monetail.WinUI.Views.Receipts.ReceiptEditorPage>(root, "ReceiptEditorPage")), "レシート401は元の編集/親入力/未反映下書き/コントロールを保持して非表示にする");
            await InvokeAsync(() => Find<Button>(root, "LoginButton"));
            await Wait(() => BrowserLoginWaiting(root));
            await InvokeAsync(() => Find<Button>(root, "CancelLoginButton"));
            await Wait(() => Visible(root, "LoginPage") && Equals(TransferRuntime("busy"), false));
            Check(ReferenceEquals(context, ReceiptRecoveryPosition) && price.Text == "12x" && date.Text == "2026/", "ログイン取消は最初の復帰情報と未確定入力を保持してログイン画面に留まる: " + RetentionDiagnostic());
            server.ExpireAt = "taxes";
            await CompleteReceiptLogin(fixture, root, expiresAgain: true);
            Check(ReferenceEquals(context, ReceiptRecoveryPosition) && ReferenceEquals(editor, ReceiptEditing) && ReferenceEquals(input, ReceiptView.ViewModel?.DetailInput),
                "税率再取得中の連続401でも最初の編集位置と同じモデル/下書きを再利用する");
            var taxReads = fixture.TaxRatesRequests;
            await CompleteReceiptLogin(fixture, root);
            try
            {
                await Wait(() => ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), price) && price.SelectionStart == 1 && price.SelectionLength == 2 && Math.Abs(scroller.VerticalOffset - offset) < 1);
            }
            catch (TaskCanceledException error)
            {
                var view = context?.GetType();
                var positions = view?.GetProperty("Scrolls")?.GetValue(context) as (ScrollViewer Viewer, double X, double Y)[];
                var captured = positions?.FirstOrDefault(position => ReferenceEquals(position.Viewer, scroller));
                throw new InvalidOperationException($"レシート復帰位置: focus={(FocusManager.GetFocusedElement(root.XamlRoot) as FrameworkElement)?.Name}; selection={price.SelectionStart},{price.SelectionLength}; offset={scroller.VerticalOffset}/{offset}; capturedOffset={captured?.Y}; capturedFocus={(view?.GetProperty("Focus")?.GetValue(context) as FrameworkElement)?.Name}; capturedSelection={view?.GetProperty("SelectionStart")?.GetValue(context)},{view?.GetProperty("SelectionLength")?.GetValue(context)}; recovery={ReceiptRecoveryMessage}; loaded={price.IsLoaded}; readonly={price.IsReadOnly}", error);
            }
            var sameWindow = ReferenceEquals(originalWindow, window);
            var sameEditor = ReferenceEquals(editor, ReceiptEditing);
            var sameDraft = ReferenceEquals(draft, editor.Draft);
            var samePrice = ReferenceEquals(price, Find<TextBox>(root, "ReceiptItemPrice"));
            var restoredPeople = Find<StackPanel>(root, "ReceiptDetailPeople").Children.OfType<CheckBox>().ToArray();
            Check(sameWindow && sameEditor && sameDraft && samePrice && people.SequenceEqual(restoredPeople) && restoredPeople.All(p => p.IsChecked == true),
                $"同じ本人への復帰は元のWindow/モデル/フォーム/人物チェックボックスとチェックを再利用する: existing={existing}; " +
                $"window={sameWindow}; editor={sameEditor}; draft={sameDraft}; price={samePrice}; " +
                $"people(original/restored)={people.Length}/{restoredPeople.Length}; " +
                string.Join(",", people.Select(p => $"{p.Tag}:same={restoredPeople.Contains(p)}:checked={p.IsChecked}")));
            Check(price.Text == "12x" && date.Text == "2026/" && Find<TimeInputBox>(root, "ReceiptTime").Text == "9:" && Find<TextBox>(root, "ReceiptInterval").Text == "2x" &&
                Find<TextBox>(root, "ReceiptItemMemo").Text == "未反映メモ" && editor.Draft?.Tax == tax && editor.Revision == revision &&
                editor.SelectedGroupKey == groupKey && editor.SelectedDetailKey == detailKey && editor.NeedsLeaveConfirmation == dirty,
                "未確定日時/数値/メモ・実税率・旧版・科目/明細選択・未保存判定を復帰で書き換えない");
            Check(fixture.TaxRatesRequests == taxReads + 1 && server.Details == reads && server.Writes == 0 && !price.IsReadOnly &&
                !Find<Button>(root, "ReceiptRegister").IsEnabled && !Find<Button>(root, "ReceiptUpdate").IsEnabled,
                "復帰はマスタ/税率を再取得するだけで詳細GET・自動書込・保存有効化を行わない");
            await PressReceiptKey(0x0D, 0x11);
            await Settle();
            Check(server.Writes == 0, "Ctrl+Enterも復帰後に保存を実行しない");
        }
        await CheckReceiptMasterRetry();
        await CheckReceiptRecoveryIdentity();
        await CheckReceiptRecoveryPermissions();
        await CheckReceiptProvisionalPositionAfterPermissionLoss();
        await CheckReceiptRecoveryCancellation();
        await CheckQueuedEditorPositionRecovery(receipt: true);
    }
    private async Task CheckReceiptMasterRetry()
    {
        using var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true };
        var server = new ReceiptRecoveryServer(fixture);
        var root = await OpenSyntheticWindow(fixture);
        await StartSyntheticAsync();
        await window!.OpenReceiptEditorAsync(server.Id);
        var editor = ReceiptEditing ?? throw new InvalidOperationException("編集がありません。");
        ReceiptView.ActivateReceiptCategory(editor.Groups[0].Key);
        Find<ListView>(root, "ReceiptDetailsList").SelectedIndex = 0;
        await Wait(() => editor.SelectedDetailKey is not null);
        var price = Find<TextBox>(root, "ReceiptItemPrice");
        price.Text = "123x";
        var groupRow = Find<ListView>(root, "ReceiptCategories").Items.OfType<ReceiptCategoryRow>().First();
        var input = ReceiptView.ViewModel?.DetailInput;
        var revision = editor.Revision;
        await ExpireReceiptLogin(fixture);
        server.FailAt = "categories";
        await CompleteReceiptLogin(fixture, root);
        Check(price.IsReadOnly && price.IsEnabled && ReferenceEquals(editor, ReceiptEditing) && ReferenceEquals(input, ReceiptView.ViewModel?.DetailInput) && input is ReceiptDetailInput { HasChanges: true } &&
            Find<InfoBar>(root, "ReceiptRecoveryNotice").Message == "マスタ情報を取得できませんでした" && Find<Button>(root, "ReceiptMasterRetry").Visibility == Visibility.Visible,
            $"マスタ失敗は空データに置き換えず入力をコピー可能なreadonlyで保持し手動再試行を示す: recovery={ReceiptRecoveryMessage}; readonly={price.IsReadOnly}; enabled={price.IsEnabled}; sameEditor={ReferenceEquals(editor, ReceiptEditing)}; sameInput={ReferenceEquals(input, ReceiptView.ViewModel?.DetailInput)}; notice={Find<InfoBar>(root, "ReceiptRecoveryNotice").Message}; retry={Find<Button>(root, "ReceiptMasterRetry").Visibility}");
        Check(Find<ListView>(root, "ReceiptCategories").Items.OfType<ReceiptCategoryRow>()
                .Any(row => row.CategoryId == server.Categories.Rows[0].CategoryId && !row.Name.Contains("要修正")) &&
            editor.SelectedGroup?.CategoryId == server.Categories.Rows[0].CategoryId &&
            editor.SelectedGroup?.Details.Single().Values.PersonIds.SequenceEqual(new[] { server.Payments.Mine }) == true &&
            editor.Header.PaymentMethodId == server.Payments.ActiveId && server.Writes == 0,
            "科目の再取得失敗を削除や期間外とみなさず、元の科目・明細人物・支払方法を保持する");
        var before = editor.SelectedGroup?.Details.Count;
        global::Windows.ApplicationModel.DataTransfer.Clipboard.Clear();
        await FocusTransferControl(price);
        price.SelectAll();
        await PressReceiptKey(0x43, 0x11);
        await Settle();
        try
        {
            Check(await global::Windows.ApplicationModel.DataTransfer.Clipboard.GetContent().GetTextAsync() == "123x", "readonlyでも入力文字列をCtrl+Cでコピーできる");
        }
        finally { global::Windows.ApplicationModel.DataTransfer.Clipboard.Clear(); }
        await PressReceiptKey(0x0D, 0x12);
        Check(editor.SelectedGroup?.Details.Count == before && price.Text == "123x", "readonlyではAlt+Enterで下書きを反映しない");
        await InvokeAsync(() => Find<Button>(root, "ReceiptBack"));
        await ConfirmReceipt(root, false);
        Check(ReferenceEquals(editor, ReceiptEditing) && price.Text == "123x", "マスタ失敗中の離脱取消も入力を保持する");
        server.FailAt = null;
        server.Rate = "1";
        var category = server.Categories.Rows[0];
        server.Categories.Rows[0] = category with
        {
            Name = "更新後科目"
        };
        await InvokeAsync(() => Find<Button>(root, "ReceiptMasterRetry"));
        await Wait(() => CurrentReceiptPage?.ViewModel is { IsReadOnly: false, ShowRetryMasters: false });
        Check(!price.IsReadOnly && price.Text == "123x" && ReferenceEquals(input, ReceiptView.ViewModel?.DetailInput) && editor.Revision == revision &&
            ReferenceEquals(groupRow, Find<ListView>(root, "ReceiptCategories").Items[0]) && groupRow.Name == "更新後科目" &&
            Find<TextBlock>(root, "ReceiptItemTaxWarning").Visibility == Visibility.Visible,
            "再試行成功は同じ入力と旧版/実税率を保ち、名称/候補だけ更新して税率不一致を示す");
        var detailId = editor.SelectedGroup?.Details[0].DetailId;
        price.Text = "123";
        SelectReceiptTax(Find<ComboBox>(root, "ReceiptItemTax"), 1);
        await InvokeAsync(() => Find<Button>(root, "ReceiptDetailApply"));
        Check(editor.Draft?.Tax == ReceiptTaxSelection.Taxed(1) && editor.SelectedGroup?.Details[0].DetailId == detailId,
            "利用者が明細を反映した後の新規税率も再取得した履歴を使い、既存明細IDは維持する");
        Check(server.Details == 1 && server.Writes == 0, "マスタ再試行でもレシート詳細GET・書込を追加しない");
    }
    private async Task CheckReceiptRecoveryIdentity()
    {
        foreach (var endpoint in new[] { false, true })
        {
            using var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true };
            var server = new ReceiptRecoveryServer(fixture);
            var root = await OpenSyntheticWindow(fixture);
            await StartSyntheticAsync();
            await window!.OpenReceiptEditorAsync(null);
            var oldPage = ReceiptView;
            var oldMemo = Find<TextBox>(root, "ReceiptMemo");
            oldMemo.Text = "別本人へ渡さない";
            await ExpireReceiptLogin(fixture);
            if (endpoint)
            {
                fixture.RejectSession = fixture.RejectAuthentication = false;
                var connect = typeof(MainWindow).GetMethod("ConnectAsync", BindingFlags.NonPublic | BindingFlags.Instance) ?? throw new InvalidOperationException();
                await (Task)(connect.Invoke(window, [ApiEndpoint.Parse("https://other.invalid"), CancellationToken.None]) ?? throw new InvalidOperationException());
            }
            else
            {
                fixture.AccountId = Guid.NewGuid();
                await CompleteReceiptLogin(fixture, root, editorRetained: false);
            }
            Check(ReceiptEditing is null && ReceiptRecoveryPosition is null && oldMemo.Text == "" && oldPage.ViewModel is null && server.Writes == 0,
                "別本人/接続先では元の編集とコントロール上の入力を破棄して通常のログイン遷移へ進む");
        }
    }
    private async Task CheckReceiptRecoveryPermissions()
    {
        foreach (var role in new[] { "Viewer", "unmapped", "other-owner", "removed", "removed-then-401", "removed-during-masters", "Editor" })
        {
            using var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true };
            var server = new ReceiptRecoveryServer(fixture);
            var root = await OpenSyntheticWindow(fixture); await StartSyntheticAsync(); await window!.OpenReceiptEditorAsync(server.Id);
            var editor = ReceiptEditing ?? throw new InvalidOperationException();
            Find<TextBox>(root, "ReceiptMemo").Text = "権限確認後も保持";
            // 元の支払方法が他人物所有の場合、現在値を本人所有へ変えても旧側の権限を省略できない。
            var currentId = role == "Editor" ? server.Payments.ActiveId : server.Payments.OtherActiveId;
            var methodBox = Find<ComboBox>(root, "ReceiptEditorPayment");
            methodBox.SelectedItem = methodBox.Items.OfType<Monetail.Windows.Presentation.Receipts.ReceiptPaymentChoice>().Single(p => p.Id == currentId);
            await ExpireReceiptLogin(fixture);
            server.Payments.Role = role == "Viewer" ? "Viewer" : "Editor";
            if (role == "unmapped") server.Payments.Mapped = false;
            if (role == "other-owner")
            {
                var payment = server.Payments.Rows.First(p => p.PaymentMethodId == editor.SavedPaymentMethodId);
                server.Payments.Rows[server.Payments.Rows.IndexOf(payment)] = payment with { OwnerPersonId = server.Payments.Other };
                var current = server.Payments.Rows.First(p => p.PaymentMethodId == editor.Header.PaymentMethodId);
                server.Payments.Rows[server.Payments.Rows.IndexOf(current)] = current with { OwnerPersonId = server.Payments.Mine };
            }
            fixture.CannotOpenLedger = role is "removed" or "removed-then-401";
            fixture.RejectMembershipAfterRemoval = role == "removed-then-401";
            if (role == "removed-during-masters")
            {
                fixture.PeopleHandler = (_, _) =>
                {
                    fixture.CannotOpenLedger = true;
                    return Task.FromResult(NotFoundProblem());
                };
            }

            if (fixture.CannotOpenLedger || role == "removed-during-masters")
            {
                var page = ((Frame)root.FindName("WorkspaceHost")).Content as Monetail.WinUI.Views.Receipts.ReceiptEditorPage;
                fixture.RejectSession = fixture.RejectAuthentication = false;
                fixture.CompleteLogin = true;
                await InvokeAsync(() => Find<Button>(root, "LoginButton"));
                var destination = fixture.RejectMembershipAfterRemoval ? "LoginPage" : "LedgerChoicePage";
                await Wait(() => fixture.Requests.Contains("/ledgers") && Visible(root, destination) && Equals(TransferRuntime("busy"), false));
                await fixture.CallbackTask!;
                Check(ReceiptEditing is null && page?.ViewModel is null && server.Writes == 0 && server.Details == 1 &&
                    fixture.Requests.Count(path => path == fixture.LedgerDetailsPath) == (role == "removed-during-masters" ? 2 : 1),
                    "参加解除で入力を破棄する。所属一覧の取得で再度401になっても元の入力を復元しない");
                continue;
            }
            await CompleteReceiptLogin(fixture, root);
            var ledger = ((Guid LedgerId, string Name))TransferRuntime("currentLedger")!;
            var permissions = ((ClientConnection)TransferRuntime("connection")!).Api.LedgerPermissions(ledger.LedgerId);
            Check(permissions?.CurrentRole?.ToString() == server.Payments.Role && permissions?.MyPersonId == (server.Payments.Mapped ? server.Payments.Mine : (Guid?)null),
                "復帰後の権限は個別GETで確認した組を使う");
            Check(ReferenceEquals(editor, ReceiptEditing) && Find<TextBox>(root, "ReceiptMemo").IsReadOnly == (role != "Editor") &&
                editor.Header.PaymentMethodId == currentId && Find<TextBox>(root, "ReceiptMemo").Text == "権限確認後も保持" && server.Writes == 0 && server.Details == 1 && Find<Button>(root, "ReceiptMasterRetry").Visibility == Visibility.Collapsed,
                "本人所有のEditorは編集再開、Viewer/人物未対応/保存済み所有権喪失は入力を保持し書込禁止、詳細GETなし");
        }
    }
    private async Task CheckReceiptProvisionalPositionAfterPermissionLoss()
    {
        using var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true };
        var server = new ReceiptRecoveryServer(fixture);
        var root = await OpenSyntheticWindow(fixture);
        await StartSyntheticAsync();
        await window!.OpenReceiptEditorAsync(null);
        var page = ReceiptView;
        var model = page.ViewModel ?? throw new InvalidOperationException("レシートの編集状態がありません。");
        var context = model.Context ?? throw new InvalidOperationException("レシートの接続がありません。");
        var cleanup = page.RememberProvisionalPosition() ?? throw new InvalidOperationException("仮の位置を記録できません。");

        server.Payments.Role = "Viewer";
        await context.Api.GetLedgerAsync(context.LedgerId);
        page.MastersChanged();
        Check(model.IsReadOnly && !model.AwaitingLogin && Visible(root, "ReceiptEditorPage") && ReceiptRecoveryPosition is not null,
            "通常操作で閲覧者へ降格した場合は認証退避せず読み取り専用になる");

        cleanup();
        Check(ReceiptRecoveryPosition is null, "認証退避していない仮の表示位置は読み取り専用になっても操作終了時に破棄する");
    }
    private async Task CheckReceiptRecoveryCancellation()
    {
        using var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true };
        var server = new ReceiptRecoveryServer(fixture);
        var root = await OpenSyntheticWindow(fixture);
        await StartSyntheticAsync();
        await window!.OpenReceiptEditorAsync(null);
        var original = window;
        var editor = ReceiptEditing;
        Find<TextBox>(root, "ReceiptMemo").Text = "終了まで保持";
        await ExpireReceiptLogin(fixture);
        var context = ReceiptRecoveryPosition;
        var handler = fixture.TaxRatesHandler ?? throw new InvalidOperationException();
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = false;
        fixture.TaxRatesHandler = async (r, t) => { entered = true; await gate.Task; return await handler(r, t); };
        fixture.RejectSession = fixture.RejectAuthentication = false;
        fixture.CompleteLogin = true;
        await InvokeAsync(() => Find<Button>(root, "LoginButton"));
        await Wait(() => entered);
        // 取得中に再度認証退避し、キャンセルを無視した遅延応答が元の画面へ適用されないことを確認。
        var navigate = typeof(MainWindow).GetMethod("NavigateToLogin", BindingFlags.NonPublic | BindingFlags.Instance) ?? throw new InvalidOperationException();
        navigate.Invoke(window, ["再認証が必要です"]);
        gate.SetResult(true);
        await Wait(() => Equals(TransferRuntime("busy"), false));
        Check(Visible(root, "LoginPage") && ReferenceEquals(context, ReceiptRecoveryPosition) &&
            ReferenceEquals(editor, ReceiptEditing) && ReceiptView.ViewModel?.TaxHistory is null && Find<TextBox>(root, "ReceiptMemo").Text == "終了まで保持",
            "再退避で取得を中断し、遅延税率応答を適用せず最初の復帰情報/入力を保持する");
        var closingModel = ReceiptView.ViewModel ?? throw new InvalidOperationException("終了前の編集モデルがありません。");
        using var next = new SyntheticConnection();
        await OpenSyntheticWindow(next);
        object? State(string name) => typeof(MainWindow).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(original);
        Check(State("receiptEditor") is null && closingModel.Context is null && closingModel.DetailInput is null && Equals(State("closed"), true) && server.Writes == 0,
            "再認証中の終了は編集・未反映下書き・復帰情報を破棄し、自動保存しない");
    }

    private async Task CheckQueuedEditorPositionRecovery(bool receipt)
    {
        using var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true };
        var server = new ReceiptRecoveryServer(fixture);
        var root = await OpenSyntheticWindow(fixture);
        await StartSyntheticAsync();
        var currentWindow = window ?? throw new InvalidOperationException("編集Windowがありません。");
        if (receipt)
            await currentWindow.OpenReceiptEditorAsync(null);
        else
            await currentWindow.OpenTransferEditorAsync(null);
        var page = receipt ? (Page?)CurrentReceiptPage : CurrentTransferPage;
        if (page is null)
            throw new InvalidOperationException("入力Pageがありません。");
        object? SavedPosition() => page.GetType().GetField("position", BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(page);
        Task LoginAsync() => receipt ? CompleteReceiptLogin(fixture, root) : CompleteTransferLogin(fixture, root);
        var memo = Find<TextBox>(root, receipt ? "ReceiptMemo" : "TransferMemo");
        var scroll = Find<ScrollViewer>(root, receipt ? "ReceiptInputScroller" : "TransferInputScroller");
        memo.Text = "入力と文字選択を保持する";
        var input = receipt ? ReceiptHistoryInput(root, "ReceiptShopName") : Find<TextBox>(root, "TransferAmount");
        if (receipt)
            await EnterReceiptHistoryText(root, "ReceiptShopName", "入力する店名");
        else
            input.Text = "123456";
        var provisional = receipt ? Find<CheckBox>(root, "ReceiptProvisional") : null;
        if (provisional is not null)
        {
            Check(provisional.IsChecked == false, "新規レシートの仮登録は未チェック");
            provisional.IsChecked = true;
            await Wait(() => ReceiptEditing?.Header.IsProvisional == true);
            currentWindow.AppWindow.Resize(new SizeInt32(700, 560));
            await Wait(() => scroll.ScrollableHeight > 20 && Grid.GetRow(provisional) == 2);
            Check(Grid.GetRow(Find<FrameworkElement>(root, "ReceiptTime")) == 1 &&
                ((Grid)provisional.Parent).RowDefinitions.Count == 3,
                "狭幅では時刻と仮登録を別の行に表示する");
        }
        await ActivateReceiptInputWindowAsync();
        if (receipt)
        {
            await Settle();
            await FocusTransferControl(input);
            scroll.UpdateLayout();
            input.Select(2, 3);
        }
        else
        {
            // 振替欄が収まる既定サイズではなく、金額欄へ移動する実スクロールがある配置で試す。
            currentWindow.AppWindow.ResizeClient(new SizeInt32(700, 480));
            await Wait(() => root.ActualHeight > 100 && root.ActualHeight * root.XamlRoot.RasterizationScale <= 481 &&
                scroll.ViewportHeight > 0 && scroll.ScrollableHeight > 50);
            double Top() => input.TransformToVisual(scroll).TransformPoint(new(0, 0)).Y;
            bool EntireInputVisible() => Top() >= -1 && Top() + input.ActualHeight <= scroll.ViewportHeight + 1;
            var needsFocusScroll = !EntireInputVisible();
            var settled = false;
            void Changed(object _, ScrollViewerViewChangedEventArgs args) => settled = !args.IsIntermediate;
            scroll.ViewChanged += Changed;
            try
            {
                await FocusTransferControl(input);
                input.Select(2, 3);
                scroll.UpdateLayout();
                await Wait(() => (!needsFocusScroll || settled) && EntireInputVisible() && input.SelectedText == "345");
                // フォーカス/文字選択による自動スクロールの後に、欄が完全に見えたままの別の位置へ動かす。
                var top = scroll.VerticalOffset + Top();
                var min = Math.Max(2, top + input.ActualHeight - scroll.ViewportHeight + 4);
                var max = Math.Min(scroll.ScrollableHeight - 1, top - 4);
                if (max - min < 8)
                    throw new InvalidOperationException($"金額欄を保持できるスクロール範囲が不足: {min}..{max}, viewport={scroll.ViewportHeight}");
                var target = Math.Round(scroll.VerticalOffset < (min + max) / 2 ? max : min);
                settled = false;
                scroll.ChangeView(null, target, null, true);
                await Wait(() => settled && Math.Abs(target - scroll.VerticalOffset) < 1 && EntireInputVisible());
            }
            finally { scroll.ViewChanged -= Changed; }
        }
        var offset = scroll.VerticalOffset;

        await ExpireReceiptLogin(fixture);
        if (provisional is not null)
            Check(!provisional.IsEnabled && provisional.IsChecked == true, "認証退避中は仮登録を保持して操作を停止する");
        var original = SavedPosition() ?? throw new InvalidOperationException("初回の位置が保持されていません。");
        object? Captured(string property) => original.GetType().GetProperty(property)?.GetValue(original);
        Check(ReferenceEquals(Captured("Focus"), input) && Equals(Captured("SelectionStart"), 2) && Equals(Captured("SelectionLength"), 3),
            $"最初の退避で操作対象のフォーカスと選択を記録する: focus={(Captured("Focus") as FrameworkElement)?.Name}; selection={Captured("SelectionStart")},{Captured("SelectionLength")}");
        var savedOffset = receipt && Captured("Scrolls") is (ScrollViewer Viewer, double X, double Y)[] positions
            ? positions.Single(item => ReferenceEquals(item.Viewer, scroll)).Y
            : Captured("ScrollOffset") as double?;
        Check(savedOffset is { } captured && Math.Abs(captured - offset) < 1,
            $"初回退避でスクロール位置を記録する: offset={savedOffset}/{offset}");
        server.FailAt = "people";
        await LoginAsync();
        await Settle();
        Check(ReferenceEquals(original, SavedPosition()), "再取得失敗時は表示できても初回の保持位置を残す");
        server.FailAt = null;

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var people = fixture.PeopleHandler ?? throw new InvalidOperationException("人物応答がありません。");
        fixture.PeopleHandler = async (request, token) =>
        {
            entered.TrySetResult();
            await release.Task;
            return await people(request, token);
        };

        DispatcherQueueHandler? pending = null;
        var resume = receipt ? CurrentReceiptPage!.ResumeAsync(default, restore => pending = restore)
            : CurrentTransferPage!.ResumeAsync(default, restore => pending = restore);
        await Wait(() => entered.Task.IsCompleted);
        Check(pending is null && ReferenceEquals(original, SavedPosition()), "マスタの応答前には表示復元を予約しない");
        release.SetResult();
        await resume;
        fixture.PeopleHandler = people;
        var oldRestore = pending ?? throw new InvalidOperationException("表示復元が予約されていません。");
        Check(ReferenceEquals(original, SavedPosition()), "Dispatcherの復元予約だけでは保持位置を破棄しない");

        input.Select(0, 1);
        await ExpireReceiptLogin(fixture);
        var selection = (input.SelectionStart, input.SelectionLength);
        var staleOffset = scroll.VerticalOffset;
        var drained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!page.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            try { oldRestore(); }
            finally { drained.SetResult(); }
        }))
            throw new InvalidOperationException("旧復元をDispatcherへ投入できません。");
        await drained.Task;
        Check(Visible(root, "LoginPage") && ReferenceEquals(original, SavedPosition()) &&
            (input.SelectionStart, input.SelectionLength) == selection && scroll.VerticalOffset == staleOffset,
            "二度目の401後に旧Dispatcher処理が動いても、表示を変更せず初回位置を保持する");

        await CheckSettledEditorPositionAsync(root, input, scroll, receipt, offset, SavedPosition, LoginAsync);
        if (provisional is not null)
            Check(provisional.IsEnabled && provisional.IsChecked == true && ReceiptEditing?.Header.IsProvisional == true,
                "再認証後も未保存の仮登録を復元する");
        Check(memo.Text == "入力と文字選択を保持する" && server.Writes == 0,
            "現在の試行が最初の位置を復元してから保持を終了し、入力や保存状態を変えない");
    }

    private async Task CheckSettledEditorPositionAsync(FrameworkElement root, TextBox input, ScrollViewer scroll,
        bool receipt, double offset, Func<object?> savedPosition, Func<Task> login)
    {
        var trace = new Queue<string>();
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        var content = scroll.Content as FrameworkElement;

        bool Matches() => ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), input) &&
            input.SelectionStart == 2 && input.SelectionLength == 3 && (receipt || input.Text == "123456" && input.SelectedText == "345") &&
            Math.Abs(offset - scroll.VerticalOffset) < 1;

        void Record(string reason)
        {
            if (trace.Count == 24)
                trace.Dequeue();
            var focus = FocusManager.GetFocusedElement(root.XamlRoot) as FrameworkElement;
            trace.Enqueue($"{elapsed.ElapsedMilliseconds}ms {reason}: retained={savedPosition() is not null}, focus={focus?.Name}, " +
                $"selection={input.SelectionStart},{input.SelectionLength}, offset={scroll.VerticalOffset}/{offset}, " +
                $"height={scroll.ScrollableHeight}, viewport={scroll.ViewportHeight}, extent={scroll.ExtentHeight}");
        }

        void FocusChanged(object sender, RoutedEventArgs args) => Record($"focus {(args.OriginalSource as FrameworkElement)?.Name}");
        void SelectionChanged(object sender, RoutedEventArgs args) => Record("selection");
        void ViewChanged(object sender, ScrollViewerViewChangedEventArgs args) => Record($"view interim={args.IsIntermediate}");
        void SizeChanged(object sender, SizeChangedEventArgs args) => Record(ReferenceEquals(sender, scroll) ? "viewport size" : "content size");
        void BringIntoView(UIElement sender, BringIntoViewRequestedEventArgs args) =>
            Record($"bring {(args.OriginalSource as FrameworkElement)?.Name} target={(args.TargetElement as FrameworkElement)?.Name} rect={args.TargetRect}");

        root.GotFocus += FocusChanged;
        input.SelectionChanged += SelectionChanged;
        scroll.ViewChanged += ViewChanged;
        scroll.SizeChanged += SizeChanged;
        if (content is not null)
        {
            content.SizeChanged += SizeChanged;
            content.BringIntoViewRequested += BringIntoView;
        }
        try
        {
            Record("before login");
            await login();
            Record("login completed");
            await Wait(() => savedPosition() is null && Matches());
            Record("first match");
            await Settle();
            Record("after settle");
            Check(Matches(), "復元完了後の表示更新でもフォーカス、文字選択、スクロール位置を維持する");
        }
        catch (Exception error) when (error is TaskCanceledException or InvalidOperationException)
        {
            Record("failure");
            throw new InvalidOperationException($"現在の試行の位置復元: receipt={receipt}; loaded={input.IsLoaded}\n{string.Join("\n", trace)}", error);
        }
        finally
        {
            root.GotFocus -= FocusChanged;
            input.SelectionChanged -= SelectionChanged;
            scroll.ViewChanged -= ViewChanged;
            scroll.SizeChanged -= SizeChanged;
            if (content is not null)
            {
                content.SizeChanged -= SizeChanged;
                content.BringIntoViewRequested -= BringIntoView;
            }
        }
    }

    private sealed class ReceiptRecoveryServer
    {
        internal readonly PaymentServer Payments = new();
        internal readonly CategoryServer Categories = new();
        internal readonly Guid Id = Guid.NewGuid(), Revision = Guid.NewGuid();
        internal int Details, Writes;
        internal string? FailAt, ExpireAt;
        internal string Rate = "10";
        internal ReceiptRecoveryServer(SyntheticConnection fixture)
        {
            HttpResponseMessage? Failure(string at)
            {
                if (ExpireAt == at) { ExpireAt = null; fixture.RejectAuthentication = true; return new(HttpStatusCode.Unauthorized); }
                return FailAt == at ? new(HttpStatusCode.ServiceUnavailable) : null;
            }
            fixture.PeopleHandler = (_, _) => Task.FromResult(Failure("people") ?? PaymentServer.Json(Payments.People()));
            fixture.UsePaymentPermissions(Payments);
            fixture.PaymentsHandler = (r, t) => Failure("payments") is { } error ? Task.FromResult(error) : Payments.HandleAsync(r, t);
            fixture.CategoriesHandler = (request, token) =>
            {
                Categories.Role = Payments.Role;
                return Failure("categories") is { } error ? Task.FromResult(error) : Categories.HandleAsync(request, token);
            };
            fixture.TaxRatesHandler = (_, _) => Task.FromResult(Failure("taxes") ?? PaymentServer.Json(new { rates = new[] {
                new { taxCategoryCode = "Standard", validFrom = "0001-01-01", validTo = (string?)null, rate = Rate }
            } }));
            fixture.ReceiptsHandler = (request, _) =>
            {
                if (request.Method != HttpMethod.Get) { Writes++; throw new InvalidOperationException("保存は未接続"); }
                if (request.RequestUri!.AbsolutePath.EndsWith("/receipts")) return Task.FromResult(PaymentServer.Json(new { receipts = Array.Empty<object>(), nextCursor = (string?)null }));
                Details++;
                return Task.FromResult(PaymentServer.Json(Detail()));
            };
        }

        internal object Detail(bool provisional = false) => new
        {
            receiptId = Id, revision = Revision, transactionAt = DateTime.Today.ToString("yyyy-MM-dd") + "T00:00:00", shopName = "既存", isProvisional = provisional, shopLocation = (string?)null,
            paymentMethodId = Payments.ActiveId, taxInclusionMode = "Inclusive", taxRoundingMode = "Floor", recurrenceInterval = (int?)null, recurrenceUnit = (string?)null, memo = (string?)null,
            groups = new[] { new { groupId = Guid.NewGuid(), categoryId = Categories.Rows[0].CategoryId, memo = (string?)null, details = new[] {
                new { detailId = Guid.NewGuid(), displayOrder = 0, name = "保存済み明細", unitPrice = 100, quantity = 1, discountAmount = 0, discountRate = "0", taxRate = "10",
                    expenseType = "Variable", occurrenceType = "Irregular", memo = (string?)null, personIds = new[] { Payments.Mine } }
            } } }
        };
    }
}
