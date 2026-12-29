using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Monetail.WinUI.Input;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    private async Task CheckMasterPeriod(FrameworkElement root, string prefix, Func<Button> save, Func<int> requests)
    {
        var from = Find<MasterPeriodBox>(root, prefix + "From");
        var to = Find<MasterPeriodBox>(root, prefix + "To");
        var before = requests();
        await ActivateReceiptInputWindowAsync();
        await FocusTransferControl(from);
        from.Text = "  ２月３０日  ";
        await FocusTransferControl(to);
        Check(from.Text == "  ２月３０日  " && from.Description is string && ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), to),
            prefix + "：欄を離れても生入力が残り、欄の近くに理由を表示して移動を妨げない");
        to.Text = "2025/02/29";
        await PressReceiptKey(0x0D, 0x11);
        await Wait(() => to.Description is string);
        Check(to.Text == "2025/02/29" && from.Description is string && requests() == before,
            prefix + "：Ctrl+Enterも両欄を検証し、存在しない日付で通信しない");
        from.Text = "２０２４０２２９";
        await InvokeAsync(save);
        await Wait(() => from.Text == "2024/02/29" && from.Description is null);
        Check(to.Text == "2025/02/29" && to.Description is string && requests() == before,
            prefix + "：保存ボタンは修正した欄だけ形式エラーを解除し、片方が不正なら送信しない");
        from.Text = "";
        to.Text = "";
        await FocusTransferControl(to);
        await FocusTransferControl(from);
        Check(to.Description is null && to.Text == "" && requests() == before,
            prefix + "：意図した空欄の確定は形式エラーのみ解除し、再送しない");
    }
}
