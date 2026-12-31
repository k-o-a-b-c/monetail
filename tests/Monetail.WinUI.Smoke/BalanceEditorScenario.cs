using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Monetail.Windows.Presentation.Balances;
using Monetail.WinUI.Views.Balances;
using Windows.System;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    private async Task CheckBalanceEditor()
    {
        using var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true };
        var masters = new PaymentServer();
        var mine = masters.Rows.FindIndex(r => r.PaymentMethodId == masters.ActiveId);
        masters.Rows[mine] = masters.Rows[mine] with { HasValuation = true };
        fixture.PeopleHandler = (_, _) => Task.FromResult(PaymentServer.Json(masters.People()));
        fixture.UsePaymentPermissions(masters);
        fixture.PaymentsHandler = masters.HandleAsync;
        var today = masters.Today;
        var dayReads = 0;
        var dayGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var estimateReads = 0;
        var failDetail = false;
        var estimateFailure = true;
        var writes = new List<string>();
        var existing = false;
        var id = Guid.NewGuid();
        var revision = Guid.NewGuid();
        var storedAmount = "4321";
        fixture.BalancesHandler = async (request, token) =>
        {
            var uri = request.RequestUri!;
            if (uri.AbsolutePath.EndsWith("/estimates", StringComparison.Ordinal))
            {
                estimateReads++;
                return estimateFailure ? new(HttpStatusCode.ServiceUnavailable) : PaymentServer.Json(new
                {
                    date = today, estimates = new[] {
                        new { paymentMethodId = masters.OtherActiveId, status = "no_data", amount = (string?)null },
                        new { paymentMethodId = masters.ActiveId, status = "calculated", amount = (string?)"1234" }
                    }
                });
            }
            if (request.Method == HttpMethod.Patch)
            {
                var body = await WriteRequestCapture.ReadReplayBodyAsync(request, token);
                writes.Add(body);
                if (!existing)
                {
                    existing = true;
                    return new(HttpStatusCode.NoContent);
                }
                revision = Guid.NewGuid();
                storedAmount = "-9000";
                return new(HttpStatusCode.Conflict) { Content = JsonContent.Create(new {
                    type = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#duplicate_balance",
                    title = "残高が重複しています。", detail = "最新の内容を確認してください。", status = 409, field = "balances[0]"
                }, mediaType: new("application/problem+json")) };
            }
            if (TransferQueryValues(uri).ContainsKey("date"))
            {
                if (++dayReads == 1) await dayGate.Task.WaitAsync(token);
                if (failDetail) return new(HttpStatusCode.ServiceUnavailable);
            }
            var rows = existing ? new object[] { new { balanceId = id, date = today, paymentMethodId = masters.ActiveId,
                balance = storedAmount, valuationAmount = (string?)null, memo = "手入力", revision } } : [];
            return PaymentServer.Json(new { balances = rows, nextCursor = (string?)null });
        };
        var root = await OpenSyntheticWindow(fixture);
        await StartSyntheticAsync();
        BalanceEditorPage? Page() => (root.FindName("WorkspaceHost") as Frame)?.Content as BalanceEditorPage;
        await InvokeAsync(() => Find<Button>(root, "BalanceRegister"));
        await Wait(() => dayReads == 1 && Page()?.ViewModel is not null && Find<ListView>(root, "BalanceRows").ContainerFromIndex(1) is not null);
        var page = Page()!;
        var model = page.ViewModel!;
        var list = Find<ListView>(root, "BalanceRows");
        T Field<T>(Guid payment, string field) where T : Control => All(list.ContainerFromItem(model.Rows.Single(r => r.PaymentMethodId == payment)))
            .OfType<T>().Single(c => AutomationProperties.GetAutomationId(c) == field);
        var amount = Field<TextBox>(masters.ActiveId, "BalanceAmount");
        var memo = Field<TextBox>(masters.ActiveId, "BalanceMemo");
        var apply = Field<Button>(masters.ActiveId, "BalanceApply");
        Check(model.OriginalDate is null && !model.IsDirty && list.ItemsPanelRoot is ItemsStackPanel &&
            Field<TextBox>(masters.ActiveId, "BalanceValuation").Visibility == Visibility.Visible &&
            Field<TextBox>(masters.OtherActiveId, "BalanceValuation").Visibility == Visibility.Collapsed &&
            AutomationProperties.GetName(amount).Contains("本日有効") && !apply.IsEnabled,
            "R07は専用Pageと標準の仮想化入力表。支払方法名を読み上げ、評価額の対象外行を区別");
        memo.Text = "手入力";
        amount.Text = "-11";
        await ActivateReceiptInputWindowAsync();
        await FocusTransferControl(amount);
        Check(!model.CanSave && !Find<Button>(root, "BalanceSave").IsEnabled && model.DayMessage is not null,
            "登録日の確認中は有効な手入力があっても保存ボタンを無効にする");
        // ネイティブキーがページへ届く前にGETを解放しない。固定時間の待機に依存しない。
        var enterReleased = false;
        KeyEventHandler onKeyUp = (_, args) =>
        {
            if (args.Key == VirtualKey.Enter) enterReleased = true;
        };
        page.AddHandler(UIElement.KeyUpEvent, onKeyUp, true);
        try
        {
            await PressReceiptKey(0x0D, 0x11);
            await Wait(() => enterReleased);
            amount.Text = "-12";
            await Wait(() => model.Rows.Single(r => r.PaymentMethodId == masters.ActiveId).BalanceText == "-12");
        }
        finally
        {
            page.RemoveHandler(UIElement.KeyUpEvent, onKeyUp);
            dayGate.TrySetResult();
        }
        await Wait(() => writes.Count != 0 || model.CanRetryEstimate && Find<Button>(root, "BalanceSave").IsEnabled);
        Check(writes.Count == 0 && ReferenceEquals(page, Page()) && amount.Text == "-12",
            "確認GET中のCtrl+Enterは保存を予約せず、確認後もPATCHせずに変更後の入力を保持する");
        Check(Find<InfoBar>(root, "BalanceEstimateNotice").IsOpen && dayReads == 1 && estimateReads == 1,
            "日付確認と推算取得は独立し、推算取得だけ失敗しても手入力で登録可能");
        await InvokeAsync(() => Find<Button>(root, "BalanceBack"));
        await Wait(() => EditorDialog(root, "BalanceConfirmationDialog") is { } leave && DialogInputReady(leave));
        await InvokeAsync(() => All(EditorDialog(root, "BalanceConfirmationDialog")!).OfType<Button>()
            .Single(b => b.IsLoaded && Equals(b.Content, "編集に戻る")));
        await Wait(() => !page.HasDialog);
        Check(ReferenceEquals(page, Page()) && memo.Text == "手入力" && amount.Text == "-12" && writes.Count == 0,
            "未保存で戻る操作を取消すと同じ画面と全入力を保持し、通信しない");
        estimateFailure = false;
        await InvokeAsync(() => Find<Button>(root, "BalanceEstimateRetry"));
        await Wait(() => apply.IsEnabled);
        await ActivateReceiptInputWindowAsync();
        await FocusTransferControl(apply);
        await PressReceiptKey(0x0D);
        await Wait(() => amount.Text == "1,234");
        Check(writes.Count == 0 && memo.Text == "手入力" && Field<TextBox>(masters.OtherActiveId, "BalanceAmount").Text == "" &&
            !Field<Button>(masters.OtherActiveId, "BalanceApply").IsEnabled && dayReads == 1 && estimateReads == 2,
            "推算の明示再試行後、反映ボタンのEnterは該当行だけを反映して保存しない");
        // 再反映と区別できる手入力値を置き、同じボタン上のCtrl+Enterで実際に送信される本文を確認する。
        amount.Text = "4321";
        await Wait(() => model.Rows.Single(r => r.PaymentMethodId == masters.ActiveId).BalanceText == "4321");
        await FocusTransferControl(apply);
        await PressReceiptKey(0x0D, 0x11);
        await Wait(() => Page() is null && Find<BalanceListView>(root, "BalancesView").ViewModel?.SelectedDate == today);
        using (var json = JsonDocument.Parse(writes.Single()))
        {
            var row = json.RootElement.GetProperty("balances").EnumerateArray().Single();
            Check(row.GetProperty("balance").GetString() == "4321" && row.GetProperty("memo").GetString() == "手入力" &&
                row.GetProperty("paymentMethodId").GetGuid() == masters.ActiveId, "反映ボタンのCtrl+Enterで再反映せず手入力値を一度だけ保存し、一覧で保存日を選択");
        }
        failDetail = true;
        await DoubleClickRecordRow(root, "BalanceList");
        await Wait(() => Page() is null && Find<Button>(root, "BalanceOpenRetry").Visibility == Visibility.Visible);
        Check(Find<BalanceListView>(root, "BalancesView").ViewModel?.SelectedDate == today, "詳細GET失敗では入力画面を生成せず選択を保持");
        failDetail = false;
        await InvokeAsync(() => Find<Button>(root, "BalanceOpenRetry"));
        await Wait(() => Page()?.ViewModel?.OriginalDate == today && Find<ListView>(root, "BalanceRows").ContainerFromIndex(0) is not null);
        page = Page()!;
        model = page.ViewModel!;
        list = Find<ListView>(root, "BalanceRows");
        Field<TextBox>(masters.ActiveId, "BalanceAmount").Text = "-10";
        await Wait(() => Find<Button>(root, "BalanceSave").IsEnabled);
        await InvokeAsync(() => Find<Button>(root, "BalanceSave"));
        ContentDialog? Dialog() => EditorDialog(root, "BalanceConfirmationDialog");
        await Wait(() => Dialog() is { } dialog && DialogInputReady(dialog));
        await InvokeAsync(() => All(Dialog()!).OfType<Button>().Single(b => Equals(b.Content, "更新") && b.IsLoaded));
        await Wait(() => Find<Button>(root, "BalanceReload").Visibility == Visibility.Visible);
        var before = dayReads;
        Check(Find<InfoBar>(root, "BalanceNotice").IsOpen && !Find<Button>(root, "BalanceSave").IsEnabled &&
            Field<TextBox>(masters.ActiveId, "BalanceAmount").IsReadOnly && !page.HasDialog && dayReads == 3 && writes.Count == 2,
            "同日更新の重複は自動GET・追加ダイアログなしでInfoBarを表示し書込停止");
        await InvokeAsync(() => Find<Button>(root, "BalanceReload"));
        await Wait(() => !model.IsBusy && !model.CanReload && model.Rows.Any(r => r.BalanceText == "-9,000"));
        Check(dayReads == before + 1 && !model.IsDirty && writes.Count == 2, "明示的な入力破棄で元日の最新全行を読み直し、再送しない");
    }

    private async Task CheckBalanceEditorRecovery()
    {
        using var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true };
        var masters = new PaymentServer();
        fixture.PeopleHandler = (_, _) => Task.FromResult(PaymentServer.Json(masters.People()));
        fixture.UsePaymentPermissions(masters);
        fixture.PaymentsHandler = masters.HandleAsync;
        var estimateGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var days = 0;
        var estimates = 0;
        var writes = 0;
        fixture.BalancesHandler = async (request, token) =>
        {
            if (request.Method == HttpMethod.Patch) { writes++; return new(HttpStatusCode.NoContent); }
            if (request.RequestUri!.AbsolutePath.EndsWith("/estimates", StringComparison.Ordinal))
            {
                if (++estimates == 1)
                {
                    await estimateGate.Task.WaitAsync(token);
                    fixture.RejectAuthentication = true;
                    return new(HttpStatusCode.Unauthorized);
                }
                return PaymentServer.Json(new { date = masters.Today, estimates = new[] {
                    new { paymentMethodId = masters.ActiveId, status = "calculated", amount = (string?)"0" },
                    new { paymentMethodId = masters.OtherActiveId, status = "no_data", amount = (string?)null }
                } });
            }
            if (TransferQueryValues(request.RequestUri).ContainsKey("date")) days++;
            return PaymentServer.Json(new { balances = Array.Empty<object>(), nextCursor = (string?)null });
        };
        var root = await OpenSyntheticWindow(fixture);
        await StartSyntheticAsync();
        await InvokeAsync(() => Find<Button>(root, "BalanceRegister"));
        BalanceEditorPage? Page() => (root.FindName("WorkspaceHost") as Frame)?.Content as BalanceEditorPage;
        await Wait(() => Page()?.ViewModel is { } vm && days == 1 && estimates == 1 && vm.DayMessage is null &&
            Find<ListView>(root, "BalanceRows").ContainerFromIndex(0) is ListViewItem);
        var page = Page()!;
        var model = page.ViewModel!;
        TextBox Amount() => All(Find<ListView>(root, "BalanceRows")).OfType<TextBox>().Single(t =>
            t.DataContext is BalanceEditorRow row && row.PaymentMethodId == masters.ActiveId && AutomationProperties.GetAutomationId(t) == "BalanceAmount");
        await ActivateReceiptInputWindowAsync();
        await FocusTransferControl(Amount());
        Amount().Text = "12x45";
        Amount().Select(1, 2);
        await Wait(() => model.Rows.Single(r => r.PaymentMethodId == masters.ActiveId).BalanceText == "12x45");
        estimateGate.SetResult();
        await Wait(() => Visible(root, "LoginPage") && model.AwaitingLogin);
        Check(ReferenceEquals(page, Page()) && model.Rows.Any(r => r.BalanceText == "12x45") && writes == 0,
            "推算GETの401で専用ページと未確定の生入力を退避し、日付確認や書込を再送しない");
        fixture.RejectSession = fixture.RejectAuthentication = false;
        fixture.CompleteLogin = true;
        await InvokeAsync(() => Find<Button>(root, "LoginButton"));
        await Wait(() => ReferenceEquals(page, Page()) && !model.AwaitingLogin && estimates == 2 && Amount().IsLoaded &&
            ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), Amount()) && Amount().SelectionStart == 1 && Amount().SelectionLength == 2);
        if (fixture.CallbackTask is { } callback) await callback;
        Check(ReferenceEquals(model, page.ViewModel) && days == 1 && estimates == 2 && writes == 0 && Amount().Text == "12x45",
            "同一コンテキストへの復帰は未完了の推算GETだけを再開。元の金額・行フォーカス・選択範囲を復元し、自動保存しない");
    }
}
