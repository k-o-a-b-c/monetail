using Monetail.Domain.Ledgers;
using Monetail.Windows.Presentation.Management;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Monetail.Windows.Client.Transport;
using Windows.Graphics;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    private double? rasterizationScale;
    private SmokeScenario[] Scenarios(string output, bool capture, bool repeatParticipantRecovery) =>
    [
        new("transfer-reauthentication", "transfer-editor", CheckTransferReauthentication),
        new("receipt-reauthentication", "transfer-editor", CheckReceiptReauthentication),
        new("transfer-conflicts", "transfer-editor", CheckTransferConflicts),
        new("transfer-review", "transfer-editor", CheckTransferReview),
        new("transfer-editor", "transfer-editor", CheckTransferEditor),
        new("transfer-safety", "transfer-editor", CheckTransferSafety),
        new("transfer-suggestions", "transfer-editor", CheckTransferSuggestions),
        new("transfer-autofill-save", "transfer-editor", () => CheckTransferAutofillSave(output)),
        new("transfer-saved-month", "transfer-editor", CheckTransferSavedMonth),
        new("transfer-opening", "transfer-editor", CheckTransferOpening),
        new("editor-page-lifetime", "transfer-editor", CheckEditorPageLifetime),
        new("person-deletion", "master-editors", CheckPersonDeletion),
        new("person-order", "master-editors", CheckPersonOrder),
        new("categories", "master-editors", CheckCategories),
        // 起動・接続・家計簿は単独実行し、各プロセスの120秒上限に収める。
        new("connection-flow", "connection-flow", () => CheckConnectionFlow(output, capture)),
        new("shell", "existing", () => CheckShell(output, capture)),
        new("person-order-reauthentication", "existing", CheckPersonOrderReauthentication),
        new("participant-authentication-recovery", "existing", async () =>
        {
            var attempts = repeatParticipantRecovery ? 5 : 1;
            for (var attempt = 1; attempt <= attempts; attempt++)
            {
                TraceInvocation($"participantRecoveryAttempt={attempt}; phase=begin");
                await CheckParticipantAuthenticationRecovery(includeInvitation: attempt == 1);
                TraceInvocation($"participantRecoveryAttempt={attempt}; phase=passed");
            }
        }),
        new("record-home-write-recovery", "existing", () => CheckRecordWriteRecovery(repeatSave: false)),
        new("record-home-repeat-save", "existing", () => CheckRecordWriteRecovery(repeatSave: true)),
        new("record-home-master-failure", "existing", CheckRecordMasterFailure),
        new("record-page-overlap", "existing", CheckRecordPageOverlap),
        new("record-home-layout", "existing", CheckRecordHomeLayout),
        new("management-mvvm", "existing", CheckManagementMvvm),
        new("management-ledger-switch", "existing", CheckManagementLedgerSwitch),
        new("people-filter", "existing", CheckPeopleFilter),
        new("tax-rate-connection-cache", "existing", CheckTaxRateConnectionCache),
        new("people-flow", "existing", () => CheckPeopleFlow(output, capture)),
        new("person-reauthentication", "existing", () => CheckPersonReauthentication(output)),
        new("participants-and-invitations", "existing", CheckParticipantsAndInvitations),
        new("input-controls", "existing", CheckInputControls),
        new("payments", "existing", CheckPayments),
        new("receipt-list", "record-lists", CheckReceiptList),
        new("cash-flow-report", "record-lists", CheckCashFlowReport),
        new("category-breakdown", "record-lists", CheckCategoryBreakdown),
        new("balance-report", "record-lists", CheckBalanceReport),
        new("data-inspection", "record-lists", CheckDataInspection),
        new("data-inspection-saves", "record-lists", CheckDataInspectionSaves),
        new("balance-list", "record-lists", CheckBalanceList),
        new("balance-editor", "record-lists", CheckBalanceEditor),
        new("balance-editor-recovery", "record-lists", CheckBalanceEditorRecovery),
        new("payment-memo-panel", "record-lists", CheckPaymentMemoPanel),
        new("payment-memo-authentication", "record-lists", CheckPaymentMemoAuthentication),
        new("transfer-list", "record-lists", CheckTransferList),
        new("transfer-navigation", "record-lists", CheckTransferNavigation),
        new("receipt-navigation", "record-lists", CheckReceiptNavigation),
        new("receipt-save-interrupted-transfer", "record-lists", CheckReceiptSaveInterruptedTransfer),
        new("receipt-delete-interrupted-cursor", "record-lists", CheckReceiptDeleteInterruptedCursor),
        new("receipt-editor", "receipt-editor", CheckReceiptEditor),
        new("receipt-writes", "receipt-editor", CheckReceiptWrites),
        new("receipt-conflict-missing", "receipt-editor", CheckReceiptConflictMissing),
        new("receipt-write-safety", "receipt-editor", CheckReceiptWriteSafety),
        new("receipt-master-candidates", "receipt-editor", CheckReceiptMasterCandidates),
        new("receipt-parent-selection", "receipt-editor", CheckReceiptParentSelection),
        new("receipt-editor-operations", "receipt-editor", CheckReceiptEditorOperations),
        new("receipt-editor-loading", "receipt-editor", CheckReceiptEditorLoading),
        new("receipt-details", "receipt-editor", CheckReceiptDetails),
        new("receipt-stored-details", "receipt-editor", CheckReceiptStoredDetails),
        new("receipt-memos", "receipt-editor", CheckReceiptMemos),
        new("receipt-tax-calculation", "receipt-editor", CheckReceiptTaxCalculation),
        new("receipt-tax-loading", "receipt-editor", CheckReceiptTaxLoading),
        new("receipt-history-input", "receipt-history", CheckReceiptHistoryInput),
        new("receipt-autofill-save", "receipt-history", CheckReceiptAutofillSave),
        new("receipt-history-recovery", "receipt-history", CheckReceiptHistoryRecovery),
    ];

    // 初期ホーム/管理画面と操作ヘルパーの確認は同じ初期画面に依存するため、一組で実行する。
    private async Task CheckShell(string output, bool capture)
    {
        using var fixture = new SyntheticConnection(saved: true);
        fixture.HasPreviousLedger = true;
        var today = DateOnly.FromDateTime(DateTime.Now);
        var mother = new PersonInfo(Guid.NewGuid(), "母", today, null, Guid.NewGuid());
        var father = new PersonInfo(Guid.NewGuid(), "父", null, null, Guid.NewGuid());
        var child = new PersonInfo(Guid.NewGuid(), "子供", null, today.AddDays(-1), Guid.NewGuid());
        fixture.LedgerPermissions = ledger => ledger with { MyPersonId = father.PersonId };
        fixture.PeopleHandler = (_, _) => Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
        {
            Content = System.Net.Http.Json.JsonContent.Create(new PeopleInfo([mother, father, child], Guid.NewGuid()), options: BusinessJson)
        });
        var root = await OpenSyntheticWindow(fixture);
        await StartSyntheticAsync();
        var shell = window!;
        await Settle();
        Check(Find<FrameworkElement>(root, "HomePage").Visibility == Visibility.Visible, "ホームの表示");
        if (capture) await Capture(root, output, "01-home");

        await InvokeAsync(() => Find<Button>(root, "SettingsButton"));
        await Settle();
        var navigation = Find<NavigationView>(root, "ManagementNavigation");
        var people = Find<ListView>(root, "PeopleList");
        Check(Find<FrameworkElement>(root, "ManagementPage").Visibility == Visibility.Visible, "管理・設定への切替");
        Check(navigation.IsPaneOpen && ReferenceEquals(navigation.SelectedItem,
            Find<NavigationViewItem>(root, "PeopleNavigation")), "左メニューを保持");
        Check(people.Items.Count == 2, "人物の初期表示は本日有効な人物のみ");
        Find<CheckBox>(root, "IncludeInactivePeople").IsChecked = true;
        Check(people.Items.Count == 3, "期間外表示を選ぶと全員表示");
        Check(((PersonRow)people.Items[0]).Name == "父（本人）", "本人先頭");
        Check(((PersonRow)people.Items[1]).ValidFrom == today.ToString("yyyy/MM/dd") &&
            ((PersonRow)people.Items[2]).ValidTo == today.AddDays(-1).ToString("yyyy/MM/dd"), "既存Clientの日付表示");
        Check(Find<TextBlock>(root, "LedgerContext").Text == "家族の家計簿", "家計簿名を表示");
        Check(!All(root).OfType<MenuBar>().Any(), "メニューバーなし");
        var paneBounds = navigation.PaneDisplayMode;
        Check(paneBounds == NavigationViewPaneDisplayMode.Left, "左メニューと右コンテンツを同時表示");
        if (capture) await Capture(root, output, "02-management-people");

        shell.AppWindow.ResizeClient(new SizeInt32(900, 620));
        await Settle();
        Check(people.ActualWidth > 0 && people.ActualHeight > 0, "リサイズ後の一覧表示");
        var settingsArea = Find<Grid>(root, "PeopleContent");
        Check(settingsArea.ActualWidth >= 400, "リサイズ後の操作領域");
        if (capture) await Capture(root, output, "03-management-compact");

        root.RequestedTheme = ElementTheme.Dark;
        await Settle();
        Check(root.ActualTheme == ElementTheme.Dark, "標準のダークテーマ");
        if (capture) await Capture(root, output, "04-management-dark");
        root.RequestedTheme = ElementTheme.Default;

        await InvokeAsync(() => Find<Button>(root, "RecordButton"));
        await Settle();
        Check(Find<FrameworkElement>(root, "HomePage").Visibility == Visibility.Visible, "同じウィンドウでホームへ戻る");
        rasterizationScale = root.XamlRoot.RasterizationScale;
        await CheckInvocationGuards(root);
    }
}
