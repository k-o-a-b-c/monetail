using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Monetail.WinUI.Views;
using Monetail.Windows.Presentation.Management;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    private async Task CheckLedgerChoiceControl()
    {
        using (var fixture = new SyntheticConnection(saved: true) { ChoiceCount = 2 })
        {
            var root = await OpenSyntheticWindow(fixture); await StartSyntheticAsync();
            var originalWindow = window;
            var page = Find<LedgerChoiceView>(root, "LedgerChoicePage");
            var choices = Find<ListView>(page, "LedgerChoices"); var open = Find<Button>(page, "OpenLedgerButton");
            var data = page.Ledgers;
            var notifications = new List<(object? Sender, Guid Id)>();
            page.OpenRequested += (sender, id) => notifications.Add((sender, id));
            Check(Visible(root, "LedgerChoicePage") && choices.Items.Count == 2 && choices.SelectedItem is null && !open.IsEnabled,
                "家計簿選択UserControlは未選択・開く無効で開始し自動選択しない");
            Check(AutomationProperties.GetAutomationId(choices) == "LedgerChoices" && AutomationProperties.GetAutomationId(open) == "OpenLedgerButton" &&
                choices.SelectionMode == ListViewSelectionMode.Single && choices.DisplayMemberPath == "Name" && choices.MaxHeight == 320 && !page.IsTabStop,
                "元のAutomationId・単一選択・名称表示・高さ・余分なTab停止なしを維持する");
            choices.SelectedIndex = 1;
            Check(open.IsEnabled && notifications.Count == 0 && fixture.Requests.All(p => !p.EndsWith("/open", StringComparison.Ordinal)),
                "選択状態と開くボタンの有効化はUserControl内で扱い、選択だけでは通知・通信しない");
            var state = new LedgerChoiceState();
            page.Render(state);
            Check(choices.Items.Count == 0 && choices.SelectedItem is null && !open.IsEnabled && notifications.Count == 0,
                "一覧クリアは選択とボタンを解除し開く要求を発行しない");
            state.AcceptList(new(data, Guid.NewGuid()));
            page.Render(state);
            Check(choices.SelectedItem is null && !open.IsEnabled, "一覧を再表示しても元の選択を自動採用しない");
            choices.SelectedIndex = 0; choices.ScrollIntoView(choices.Items[0]);
            await Wait(() => choices.ContainerFromIndex(0) is ListViewItem { IsLoaded: true, ActualWidth: > 0 });
            await ActivateReceiptInputWindowAsync();
            ((ListViewItem)choices.ContainerFromIndex(0)).Focus(FocusState.Keyboard);
            await PressReceiptKey(0x28); await Wait(() => choices.SelectedIndex == 1);
            await PressReceiptKey(0x26); await Wait(() => choices.SelectedIndex == 0);
            Check(open.IsEnabled && notifications.Count == 0, "一覧の実上下キーは選択だけを変更し開く要求を発行しない");
            await PressReceiptKey(0x28); await Wait(() => choices.SelectedIndex == 1);
            await PressReceiptKey(0x09); await Wait(() => TransferControlHasFocus(root, open));
            await PressReceiptKey(0x09, 0x10); await Wait(() => TransferControlHasFocus(root, choices));
            Check(notifications.Count == 0, "Tabで開くへ移動しShift+Tabで一覧へ戻り、フォーカス移動だけでは開かない");
            await PressReceiptKey(0x09); await Wait(() => TransferControlHasFocus(root, open));
            var selected = data[1].LedgerId;
            await PressReceiptKey(0x0D); await Wait(() => Visible(root, "HomePage"));
            Check(notifications.Count == 1 && ReferenceEquals(notifications[0].Sender, page) && notifications[0].Id == selected &&
                fixture.Requests.Count(p => p.EndsWith("/open", StringComparison.Ordinal)) == 1 && Find<TextBlock>(root, "LedgerName").Text == "もう一つの家計簿" && ReferenceEquals(originalWindow, window),
                "実Enterは選択IDを一度通知しMainWindowが一度だけ家計簿を開く。同じWindowを維持する");
        }
        foreach (var count in new[] { 1, 2 })
        {
            using var fixture = new SyntheticConnection(saved: true) { ChoiceCount = count };
            var root = await OpenSyntheticWindow(fixture);
            await StartSyntheticAsync();
            var page = Find<LedgerChoiceView>(root, "LedgerChoicePage");
            var choices = Find<ListView>(page, "LedgerChoices");
            var open = Find<Button>(page, "OpenLedgerButton");
            choices.SelectedIndex = 0;
            fixture.RateLimitOpening = true;
            var before = fixture.Requests.Count;
            await InvokeAsync(() => open);
            await Wait(() => Equals(TransferRuntime("busy"), false));
            Check(choices.SelectedIndex == 0 && Find<InfoBar>(root, "ErrorNotice").Message.Contains("回数") &&
                fixture.Requests.Skip(before).SequenceEqual(new[] { fixture.LedgerDetailsPath + "/open" }),
                "429の拒否では所属一覧を再取得しない");
            fixture.RateLimitOpening = false;
            fixture.RemoveFirstMembership();
            fixture.MalformedLedgerNotFound = true;
            before = fixture.Requests.Count;
            await InvokeAsync(() => open);
            await Wait(() => Equals(TransferRuntime("busy"), false));
            var notice = Find<InfoBar>(root, "ErrorNotice");
            Check(choices.SelectedIndex == 0 && open.IsEnabled && notice.IsOpen && notice.Message.Contains("接続") &&
                fixture.Requests.Skip(before).SequenceEqual(new[] { fixture.LedgerDetailsPath + "/open" }),
                "不正404は通信異常とし、選択を保持して所属一覧を再取得しない");
            fixture.MalformedLedgerNotFound = false;
            fixture.WrongLedgerListMedia = true;
            before = fixture.Requests.Count;
            await InvokeAsync(() => open);
            await Wait(() => Equals(TransferRuntime("busy"), false));
            var retry = Find<Button>(page, "RefreshLedgerListButton");
            Check(ReferenceEquals(page, Find<LedgerChoiceView>(root, "LedgerChoicePage")) && choices.Items.Count == count && choices.SelectedIndex == 0 &&
                Equals(retry.Content, "再試行") && !Find<Button>(page, "LedgerOrderButton").IsEnabled &&
                notice.Message.Contains("所属一覧を更新できません") &&
                fixture.Requests.Skip(before).SequenceEqual(new[] { fixture.LedgerDetailsPath + "/open", "/ledgers" }),
                "正規404後の一覧が不正なら古い一覧と取得失敗状態を保ち、自動再試行しない");
            fixture.WrongLedgerListMedia = false;
            before = fixture.Requests.Count;
            await InvokeAsync(() => open);
            await Wait(() => Equals(TransferRuntime("busy"), false));
            Check(Visible(root, "LedgerChoicePage") && choices.Items.Count == count - 1 && choices.SelectedItem is null && !open.IsEnabled &&
                notice.IsOpen && notice.Message.Contains("選択した家計簿") &&
                fixture.Requests.Skip(before).SequenceEqual(new[] { fixture.LedgerDetailsPath + "/open", "/ledgers" }),
                $"正規404後は所属一覧を1回だけ取得し、残り{count - 1}件でも自動選択・自動遷移しない");
        }
        await CheckOpenNotFoundAtLoginAsync();
        await CheckLateOpenNotFoundAsync(fromMenu: false);
        await CheckLateOpenNotFoundAsync(fromMenu: true);
    }

    private async Task CheckOpenNotFoundAtLoginAsync()
    {
        using var fixture = new SyntheticConnection(saved: true) { ChoiceCount = 2 };
        var root = await OpenSyntheticWindow(fixture);
        await StartSyntheticAsync();
        var page = Find<LedgerChoiceView>(root, "LedgerChoicePage");
        Find<ListView>(page, "LedgerChoices").SelectedIndex = 0;
        fixture.RemoveFirstMembership();
        fixture.RejectMembershipAfterRemoval = true;
        var before = fixture.Requests.Count;
        await InvokeAsync(() => Find<Button>(page, "OpenLedgerButton"));
        await Wait(() => Visible(root, "LoginPage") && Find<Button>(root, "LoginButton").IsEnabled);
        Check(page.Ledgers.Count == 0 && page.SelectedId is null &&
            fixture.Requests.Skip(before).Where(path => path.StartsWith("/ledgers")).SequenceEqual(new[] { fixture.LedgerDetailsPath + "/open", "/ledgers" }),
            "一覧再取得で401なら未確認の所属一覧・選択をクリアして認証へ進む");
        fixture.RejectMembershipAfterRemoval = fixture.RejectAuthentication = false;
        fixture.HasPreviousLedger = fixture.CompleteLogin = true;
        before = fixture.Requests.Count;
        await InvokeAsync(() => Find<Button>(root, "LoginButton"));
        await Wait(() => Visible(root, "LedgerChoicePage") && Equals(TransferRuntime("busy"), false));
        await fixture.CallbackTask!;
        Check(page.Ledgers.Count == 1 && page.SelectedId is null && !Find<Button>(page, "OpenLedgerButton").IsEnabled &&
            fixture.Requests.Skip(before).Where(path => path.StartsWith("/ledgers")).SequenceEqual(new[] { "/ledgers" }),
            "一覧の401から同一本人で復帰すると所属GETだけを行い、open-last・open再送をしない");
    }

    private async Task CheckLateOpenNotFoundAsync(bool fromMenu)
    {
        using var fixture = new SyntheticConnection(saved: true) { ChoiceCount = 2, HasPreviousLedger = fromMenu };
        var root = await OpenSyntheticWindow(fixture);
        await StartSyntheticAsync();
        var menu = fromMenu ? await OpenManagementLedgerMenuAsync(root) : null;
        if (menu is not null)
            fixture.RemoveSecondMembership();
        else
        {
            Find<ListView>(root, "LedgerChoices").SelectedIndex = 0;
            fixture.RemoveFirstMembership();
        }
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.IgnoreConnectionCancellation = true;
        fixture.LedgerReadGate = gate;
        var before = fixture.Requests.Count;
        try
        {
            if (menu is not null)
                await ChooseManagementLedgerMenuItemAsync(menu, "もう一つの家計簿");
            else
                await InvokeAsync(() => Find<Button>(root, "OpenLedgerButton"));
            await Wait(() => fixture.Requests.Skip(before).Contains("/ledgers"));
            var host = Find<Frame>(root, "WorkspaceHost");
            var origin = (FrameworkElement)host.Content;
            host.Navigate(typeof(LedgerChoiceView));
            await Wait(() => !origin.IsLoaded && !ReferenceEquals(origin, host.Content));
            var snapshot = ((LedgerChoiceState)TransferRuntime("memberships")!).List;
            gate.TrySetResult(true);
            await Wait(() => Equals(TransferRuntime("busy"), false));
            Check(ReferenceEquals(snapshot, ((LedgerChoiceState)TransferRuntime("memberships")!).List) &&
                ((LedgerChoiceView)host.Content).Ledgers.Count == 0 && !Visible(root, "LoginPage") &&
                fixture.Requests.Skip(before).Count(path => path == "/ledgers") == 1,
                (fromMenu ? "上部切替" : "起動時一覧") + "の404後GETが遅着しても離脱前の所属を新しい画面へ反映しない");
        }
        finally
        {
            gate.TrySetResult(true);
        }
    }
}
