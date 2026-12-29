using System.Reflection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Monetail.WinUI.Input;
using Monetail.WinUI.Views.Ledgers;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    private async Task CheckCreationPresentation(FrameworkElement root, LedgerCreateDialog dialog, TextBox name, Button create)
    {
        var error = Find<TextBlock>(dialog, "LedgerNameError");
        var notice = Find<InfoBar>(dialog, "CreationNotice");
        Check(error.Visibility == Visibility.Collapsed && !notice.IsOpen && double.IsNaN(error.Height),
            "初期表示は欄下エラーと通知を隠し、エラー用固定高さを設けない");
        name.Text = " \u3000 ";
        await InvokeAsync(() => create);
        await Wait(() => error.Visibility == Visibility.Visible);
        Check(error.Text == "家計簿名は1〜100文字で入力してください。" && !notice.IsOpen &&
            Equals(TransferRuntime("busy"), false) &&
            ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), name) && AutomationProperties.GetHelpText(name) == error.Text,
            "未入力は欄直下へ表示し、入力へフォーカスを戻す");
        name.Text = new string('a', 101);
        await InvokeAsync(() => create);
        Check(error.Visibility == Visibility.Visible && name.Text.Length == 101 && !notice.IsOpen,
            "文字数超過の生入力を切り詰めずに保持する");
        var peer = FrameworkElementAutomationPeer.CreatePeerForElement(name)
            ?? throw new InvalidOperationException("入力欄のアクセシビリティ情報がありません。");
        Check(peer.GetName() == "家計簿名" && peer.GetHelpText() == error.Text &&
            AutomationProperties.GetLiveSetting(error) == AutomationLiveSetting.Polite &&
            error.TextWrapping == TextWrapping.Wrap &&
            All(dialog).OfType<ScrollViewer>().Any(view => view.HorizontalScrollBarVisibility == ScrollBarVisibility.Disabled &&
                view.VerticalScrollBarVisibility == ScrollBarVisibility.Auto),
            "エラーをアクセシビリティ通知へ公開し、折り返しと縦スクロールを使う");
        name.Text = new string('a', 100);
        await Wait(() => error.Visibility == Visibility.Collapsed);
        Check(AutomationProperties.GetHelpText(name).Length == 0 && CreationDraft() is null,
            "有効な入力へ直すとエラーを解除し、ドラフトを発行しない");

        var keyboard = (FormKeyboard)(typeof(LedgerCreateDialog).GetField("keyboard", BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(dialog)
            ?? throw new InvalidOperationException("ダイアログの共通キーボードがありません。"));
        var composing = (HashSet<TextBox>)(typeof(FormKeyboard).GetField("composing", BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(keyboard)
            ?? throw new InvalidOperationException("共通IME状態がありません。"));
        await ActivateReceiptInputWindowAsync();
        await FocusTransferControl(name);
        composing.Add(name);
        try
        {
            Check(keyboard.HandleEnter(false, false) is null && keyboard.HandleEnter(true, false) is null &&
                ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), name) && CreationDraft() is null,
                "IME変換中はEnterで移動せず、Ctrl+Enterで送信しない");
            await InvokeAsync(() => create);
            Check(CreationDraft() is null, "IME変換中は主ボタンからも送信しない");
        }
        finally
        {
            composing.Clear();
        }
    }
}
