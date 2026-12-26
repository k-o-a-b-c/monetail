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
    private async Task CheckAccountLedgerOrder()
    {
        foreach (var managed in new[] { false, true })
        {
            using var fixture = new SyntheticConnection(saved: true) { ChoiceCount = 2, HasPreviousLedger = managed };
            fixture.LedgerPermissions = ledger => ledger with { Role = LedgerRole.Viewer };
            var root = await OpenSyntheticWindow(fixture);
            await StartSyntheticAsync();
            LedgerChoiceView choices;
            if (managed)
            {
                await InvokeAsync(() => Find<Button>(root, "SettingsButton"));
                await Wait(() => Visible(root, "ManagementPage") && Equals(TransferRuntime("busy"), false));
                var settings = Find<ManagementPage>(root, "ManagementPage");
                Find<NavigationView>(root, "ManagementNavigation").SelectedItem = Find<NavigationViewItem>(root, "LedgersNavigation");
                await Wait(() => settings.LedgerChoices?.Ledgers.Count == 2 && Equals(TransferRuntime("busy"), false));
                choices = settings.LedgerChoices!;
                Check(Find<Button>(choices, "OpenLedgerButton").Visibility == Visibility.Collapsed,
                    "管理のViewerも本人の家計簿一覧を使用でき、開く操作は表示しない");
            }
            else
                choices = Find<LedgerChoiceView>(root, "LedgerChoicePage");

            var opened = TransferRuntime("currentLedger");
            var choiceList = Find<ListView>(choices, "LedgerChoices");
            choiceList.SelectedIndex = 0;
            var selected = (LedgerInfo)choiceList.SelectedItem;
            var start = fixture.Requests.Count;
            await InvokeAsync(() => Find<Button>(choices, "LedgerOrderButton"));
            var order = (LedgerOrderView)Find<ContentControl>(choices, "OrderHost").Content;
            var rows = Find<ListView>(order, "LedgerOrderRows");
            rows.SelectedIndex = 0;
            await InvokeAsync(() => Find<Button>(order, "MoveLedgerDown"));
            await Wait(() => rows.SelectedIndex == 1);
            Check(((LedgerInfo)rows.SelectedItem).LedgerId == selected.LedgerId && fixture.Requests.Count == start,
                "上下移動は通信せず移動した家計簿の選択を保つ");

            if (managed)
            {
                await InvokeAsync(() => Find<Button>(root, "RecordButton"));
                var dialog = await LedgerSwitchConfirmationAsync();
                await InvokeAsync(() => LedgerSwitchFooter(dialog, false));
                await Wait(() => TransferRuntime("ledgerSwitchDialog") is null);
                Check(ReferenceEquals(choices.Order, order.Model) && rows.SelectedIndex == 1,
                    "管理からの離脱取消で家計簿の編集順と選択を保つ");
            }

            fixture.LoseOrderReply = true;
            await InvokeAsync(() => Find<Button>(order, "SaveLedgerOrder"));
            await Wait(() => order.Model.IsResultUnknown && Equals(TransferRuntime("busy"), false));
            Check(Equals(Find<Button>(order, "SaveLedgerOrder").Content, "再試行") &&
                !Find<Button>(order, "MoveLedgerUp").IsEnabled && fixture.OrderWrites.Count == 1,
                "順序保存後の断線を成功とみなさず、編集停止で明示再試行を待つ");

            if (!managed)
            {
                fixture.RejectSession = true;
                await InvokeAsync(() => Find<Button>(order, "SaveLedgerOrder"));
                await Wait(() => Visible(root, "LoginPage"));
                fixture.RejectSession = false;
                fixture.CompleteLogin = true;
                var beforeRecovery = fixture.Requests.Count;
                await InvokeAsync(() => Find<Button>(root, "LoginButton"));
                await Wait(() => Visible(root, "LedgerChoicePage") && Equals(TransferRuntime("busy"), false));
                await fixture.CallbackTask!;
                Check(ReferenceEquals(choices.Order, order.Model) && order.Model.IsResultUnknown && rows.SelectedIndex == 1 &&
                    fixture.Requests.Skip(beforeRecovery).Where(path => path.StartsWith("/ledgers", StringComparison.Ordinal))
                        .SequenceEqual(new[] { "/ledgers" }),
                    "同一本人の復帰で所属確認だけ行い、要求・順序・選択を保持してPUTや開くPOSTを送らない");
            }

            var beforeRetry = fixture.Requests.Count;
            await InvokeAsync(() => Find<Button>(order, "SaveLedgerOrder"));
            await Wait(() => !order.Model.IsResultUnknown && !order.Model.HasOrderChanges && Equals(TransferRuntime("busy"), false));
            Check(fixture.OrderWrites.Count == 2 && fixture.OrderWrites[0] == fixture.OrderWrites[1] &&
                rows.SelectedIndex == -1 && ((LedgerInfo)rows.Items[1]).LedgerId == selected.LedgerId &&
                fixture.Requests.Skip(beforeRetry).SequenceEqual(new[] { "/ledgers/order" }),
                "既に確定した同じ順序の再試行は409を採用し、追加GETなしで未選択の編集画面に留まる");
            await InvokeAsync(() => Find<Button>(order, "SaveLedgerOrder"));
            await Wait(() => choices.Order is null && Equals(TransferRuntime("busy"), false));
            Check(choiceList.SelectedIndex == -1 && ((LedgerInfo)choiceList.Items[1]).LedgerId == selected.LedgerId &&
                Equals(opened, TransferRuntime("currentLedger")) && fixture.Requests.Skip(beforeRetry).SequenceEqual(
                    new[] { "/ledgers/order", "/ledgers/order" }),
                "保存成功時は所属一覧へ未選択で戻り、開いている家計簿を変えない");
        }
    }
}
