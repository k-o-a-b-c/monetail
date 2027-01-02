using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Monetail.Windows.Presentation.Inspections;
using Monetail.Windows.Presentation.Receipts;
using Monetail.Windows.Presentation.Workspace;
using Monetail.WinUI.Views.Balances;
using Monetail.WinUI.Views.Inspections;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    private async Task CheckDataInspectionSaves()
    {
        using var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true };
        var master = new ReceiptRecoveryServer(fixture);
        var methods = master.Payments;
        var receipts = new SmokeReceiptStore();
        receipts.Rows[master.Id] = JsonSerializer.SerializeToNode(master.Detail(provisional: true), BusinessJson)!.AsObject();
        var receiptLists = new List<Dictionary<string, string>>();
        fixture.ReceiptsHandler = (request, token) =>
        {
            if (request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath.EndsWith("/receipts", StringComparison.Ordinal))
                receiptLists.Add(TransferQueryValues(request.RequestUri));
            return receipts.HandleAsync(request, token);
        };

        var balanceId = Guid.NewGuid();
        var revision = Guid.NewGuid();
        var originalRevision = revision;
        var balance = "1050";
        const string estimate = "1000";
        var patches = new List<JsonElement>();
        var balanceLists = new List<Dictionary<string, string>>();
        fixture.BalancesHandler = async (request, token) =>
        {
            var uri = request.RequestUri!;
            if (request.Method == HttpMethod.Patch)
            {
                using var body = JsonDocument.Parse(await WriteRequestCapture.ReadReplayBodyAsync(request, token));
                var row = body.RootElement.GetProperty("balances").EnumerateArray().Single();
                patches.Add(row.Clone());
                balance = row.GetProperty("balance").GetString()!;
                revision = Guid.NewGuid();
                return new(HttpStatusCode.NoContent);
            }
            if (uri.AbsolutePath.EndsWith("/estimates", StringComparison.Ordinal))
                return PaymentServer.Json(new { date = methods.Today, estimates = new[] {
                    new { paymentMethodId = methods.ActiveId, status = "calculated", amount = (string?)estimate },
                    new { paymentMethodId = methods.OtherActiveId, status = "no_data", amount = (string?)null } } });
            var query = TransferQueryValues(uri);
            if (query.ContainsKey("month"))
                balanceLists.Add(query);
            return PaymentServer.Json(new { balances = new[] { new { balanceId, date = methods.Today, paymentMethodId = methods.ActiveId,
                balance, valuationAmount = (string?)null, memo = (string?)null, revision } }, nextCursor = (string?)null });
        };

        var receiptChecks = 0;
        var balanceChecks = 0;
        fixture.InspectionsHandler = (request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/receipts", StringComparison.Ordinal))
            {
                receiptChecks++;
                // このレシートの全明細には人物がある。仮登録解除後は対象外。
                var rows = receipts.Summaries().Where(r => r.IsProvisional).Select(r => new {
                    r.ReceiptId, r.TransactionAt, r.ShopName, r.ShopLocation, r.PaymentMethodId, r.TotalAmount, r.Memo,
                    r.IsProvisional, ownerPersonId = methods.Mine, ownerName = "父", paymentMethodName = "本日有効", hasUnassignedDetail = false });
                return Task.FromResult(PaymentServer.Json(new { rows, nextCursor = (string?)null }));
            }
            balanceChecks++;
            var row = new { date = methods.Today, paymentMethodId = methods.ActiveId, ownerPersonId = methods.Mine,
                ownerName = "父", paymentMethodName = "本日有効", balance, estimatedBalance = estimate };
            return Task.FromResult(PaymentServer.Json(new { rows = new[] { row }.Where(r => r.balance != r.estimatedBalance), nextCursor = (string?)null }));
        };

        var root = await OpenSyntheticWindow(fixture);
        await StartSyntheticAsync();
        InspectionPage? Inspection() => (root.FindName("WorkspaceHost") as Frame)?.Content as InspectionPage;
        ListView List(string name) => Find<ListView>(root, name);
        async Task OpenRow(string list)
        {
            await Wait(() => List(list).Items.Count == 1 && List(list).ContainerFromIndex(0) is ListViewItem { IsLoaded: true });
            List(list).SelectedIndex = 0;
            await DoubleClickRecordRow(root, list);
        }
        void SelectFilter(string name, Guid id)
        {
            var box = Find<ComboBox>(root, name);
            box.SelectedItem = box.Items.OfType<RecordFilterChoice>().Single(choice => choice.Id == id);
        }
        bool HasFilters(Dictionary<string, string> query) => query.GetValueOrDefault("month") == "all" &&
            query.GetValueOrDefault("ownerPersonId") == methods.Mine.ToString("D") &&
            query.GetValueOrDefault("paymentMethodId") == methods.ActiveId.ToString("D");

        Find<RadioButton>(root, "ReceiptAllPeriods").IsChecked = true;
        await Wait(() => window!.ReceiptHomeReady && receiptLists[^1]["month"] == "all");
        SelectFilter("ReceiptOwner", methods.Mine);
        await Wait(() => window!.ReceiptHomeReady && receiptLists[^1].ContainsKey("ownerPersonId"));
        SelectFilter("ReceiptPayment", methods.ActiveId);
        await Wait(() => window!.ReceiptHomeReady && HasFilters(receiptLists[^1]));
        Find<TextBox>(root, "RecordKeyword").Text = "既存";
        await InvokeAsync(() => Find<Button>(root, "RecordKeywordSearch"));
        await Wait(() => window!.ReceiptHomeReady && receiptLists[^1].GetValueOrDefault("q") == "既存" &&
            List("ReceiptList").Items.Count == 1 && List("ReceiptList").Items[0] is ReceiptListItem { Receipt.IsProvisional: true });
        var homeReceiptReads = receiptLists.Count;
        var homeBalanceReads = balanceLists.Count;
        await InvokeAsync(() => Find<Button>(root, "DataInspectionButton"));
        await Wait(() => Inspection()?.ViewModel is { Kind: InspectionKind.Receipts, IsLoading: false } &&
            List("InspectionList").Items.Count == 1);
        await OpenRow("InspectionList");
        await Wait(() => ReceiptEditing?.ReceiptId == master.Id && Find<CheckBox>(root, "ReceiptProvisional").IsChecked == true);
        Find<CheckBox>(root, "ReceiptProvisional").IsChecked = false;
        await Wait(() => ReceiptEditing?.Header.IsProvisional == false && Find<Button>(root, "ReceiptUpdate").IsEnabled);
        await InvokeAsync(() => Find<Button>(root, "ReceiptUpdate"));
        await ConfirmReceipt(root, true);
        await Wait(() => Inspection()?.ViewModel is { Kind: InspectionKind.Receipts, IsLoading: false, HasLoaded: true } &&
            List("InspectionList").Items.Count == 0 && Visible(root, "InspectionEmpty"));
        var update = receipts.Writes.Single();
        Check(update.Method == HttpMethod.Put && update.Id == master.Id && !update.Body["isProvisional"]!.GetValue<bool>() &&
            update.Body["revision"]!.GetValue<Guid>() == master.Revision && receiptChecks == 2,
            "点検から仮登録解除を更新すると対象・版を保ったPUTを1回送り、先頭再取得で該当行が消える");

        var selector = Find<SelectorBar>(root, "InspectionSelector");
        selector.SelectedItem = selector.Items[1];
        await Wait(() => List("BalanceInspectionList").Items.Count == 1 &&
            List("BalanceInspectionList").Items[0] is BalanceInspectionItem { Row.Balance: 1050, Row.EstimatedBalance: 1000 });
        await OpenRow("BalanceInspectionList");
        BalanceEditorPage? Editor() => (root.FindName("WorkspaceHost") as Frame)?.Content as BalanceEditorPage;
        await Wait(() => Editor()?.ViewModel?.OriginalDate == methods.Today &&
            List("BalanceRows").ContainerFromItem(Editor()!.ViewModel!.Rows.Single(r => r.PaymentMethodId == methods.ActiveId)) is ListViewItem);
        var container = List("BalanceRows").ContainerFromItem(Editor()!.ViewModel!.Rows.Single(r => r.PaymentMethodId == methods.ActiveId));
        var amount = All(container).OfType<TextBox>().Single(c => AutomationProperties.GetAutomationId(c) == "BalanceAmount");
        amount.Text = "980";
        await Wait(() => Find<Button>(root, "BalanceSave").IsEnabled);
        await InvokeAsync(() => Find<Button>(root, "BalanceSave"));
        await Wait(() => EditorDialog(root, "BalanceConfirmationDialog") is { } dialog && DialogInputReady(dialog));
        await InvokeAsync(() => All(EditorDialog(root, "BalanceConfirmationDialog")!).OfType<Button>().Single(b => b.IsLoaded && Equals(b.Content, "更新")));
        await Wait(() => Inspection()?.ViewModel is { Kind: InspectionKind.Balances, IsLoading: false, HasLoaded: true } &&
            List("BalanceInspectionList").Items.Count == 1 && List("BalanceInspectionList").Items[0] is BalanceInspectionItem { Row.Balance: 980 });
        var patch = patches.Single();
        var difference = (BalanceInspectionItem)List("BalanceInspectionList").Items[0];
        Check(patch.GetProperty("balanceId").GetGuid() == balanceId && patch.GetProperty("revision").GetGuid() == originalRevision &&
            patch.GetProperty("paymentMethodId").GetGuid() == methods.ActiveId && patch.GetProperty("balance").GetString() == "980" &&
            balanceChecks == 2 && difference.Row.EstimatedBalance == 1000 &&
            difference.DifferenceText == (-20).ToString("+#,0;-#,0;0", CultureInfo.CurrentCulture),
            "点検から登録残高を更新すると対象・版を保ったPATCHを1回送り、再取得した残高で差額が+50円から−20円に変わる");

        await InvokeAsync(() => Find<Button>(root, "InspectionBack"));
        await Wait(() => window!.ReceiptHomeReady && receiptLists.Count > homeReceiptReads && balanceLists.Count > homeBalanceReads &&
            List("ReceiptList").Items.Count == 1 && List("ReceiptList").Items[0] is ReceiptListItem { Receipt.IsProvisional: false });
        Check(HasFilters(receiptLists[^1]) && HasFilters(balanceLists[^1]) && receiptLists[^1].GetValueOrDefault("q") == "既存" &&
            !balanceLists[^1].ContainsKey("q") && Find<RadioButton>(root, "ReceiptAllPeriods").IsChecked == true &&
            Find<TextBox>(root, "RecordKeyword").Text == "既存" &&
            (Find<ComboBox>(root, "ReceiptOwner").SelectedItem as RecordFilterChoice)?.Id == methods.Mine &&
            (Find<ComboBox>(root, "ReceiptPayment").SelectedItem as RecordFilterChoice)?.Id == methods.ActiveId &&
            ((ReceiptListItem)List("ReceiptList").Items[0]).ReceiptId == master.Id &&
            List("BalanceList").Items.OfType<Monetail.Windows.Presentation.Balances.BalanceListItem>().Single().Date == methods.Today &&
            receipts.Writes.Count == 1 && patches.Count == 1,
            "記録ホームは元の期間・人物・支払方法・キーワードで更新済みレシートと残高の日付一覧を再取得し、保存を再送しない");
    }
}
