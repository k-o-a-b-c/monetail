using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Monetail.WinUI.Input;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    // 最新一覧の実ボタンで直接開く日付検証だけに使用。Invoke直後の同じUIターンで購読する。
    // 最初の欄にはOpened前にもフォーカスが入るため、欄の一致を完了条件にしない。
    private static async Task WaitMasterInputDialogOpened(ContentDialog dialog)
    {
        var opened = false;
        void OnOpened(ContentDialog sender, ContentDialogOpenedEventArgs args) => opened = true;
        dialog.Opened += OnOpened;
        try
        {
            await Wait(() => opened);
        }
        finally
        {
            dialog.Opened -= OnOpened;
        }
    }

    private async Task CheckMasterPeriod(FrameworkElement root, string prefix, Func<Button> save, Func<int> requests)
    {
        var from = Find<MasterPeriodBox>(root, prefix + "From");
        var to = Find<MasterPeriodBox>(root, prefix + "To");
        var before = requests();
        await ActivateReceiptInputWindowAsync();
        await FocusTransferControl(from);
        from.Text = "  ２月３０日  ";
        await LeaveMasterDate(from, to);
        Check(from.Text == "  ２月３０日  " && from.Description is string && ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), to),
            $"{prefix}：欄移動後は生入力と理由を表示（入力={from.Text}・エラー={from.Description}・移動先={FocusManager.GetFocusedElement(root.XamlRoot)}）");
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
        await LeaveMasterDate(to, from);
        Check(to.Description is null && to.Text == "" && requests() == before,
            prefix + "：意図した空欄の確定は形式エラーのみ解除し、再送しない");
    }

    private static async Task LeaveMasterDate(MasterPeriodBox oldField, MasterPeriodBox newField)
    {
        static string Id(object? value) => value is FrameworkElement field
            ? $"{field.GetType().Name}:{field.Name}/{AutomationProperties.GetAutomationId(field)}"
            : "-";
        var events = new List<string>();
        var direct = false;
        var lost = false;
        var got = false;
        void Leaving(UIElement sender, LosingFocusEventArgs args)
        {
            events.Add($"Losing:{Id(args.OldFocusedElement)}→{Id(args.NewFocusedElement)}");
            direct |= ReferenceEquals(args.OldFocusedElement, oldField) && ReferenceEquals(args.NewFocusedElement, newField);
        }
        void Left(object sender, RoutedEventArgs args)
        {
            events.Add("Lost:" + Id(args.OriginalSource));
            lost |= ReferenceEquals(args.OriginalSource, oldField);
        }
        void Arrived(object sender, RoutedEventArgs args)
        {
            events.Add("Got:" + Id(args.OriginalSource));
            got |= ReferenceEquals(args.OriginalSource, newField);
        }
        var root = oldField.XamlRoot;
        oldField.LosingFocus += Leaving;
        oldField.LostFocus += Left;
        newField.GotFocus += Arrived;
        try
        {
            if (!ReferenceEquals(FocusManager.GetFocusedElement(root), oldField) || !newField.Focus(FocusState.Keyboard))
                throw new InvalidOperationException($"日付欄移動の開始に失敗: {Id(FocusManager.GetFocusedElement(root))}");
            // 古いLostFocusだけを今回の移動完了とみなさない。Focusは一度だけ行う。
            await Wait(() => direct && lost && got);
            if (!ReferenceEquals(FocusManager.GetFocusedElement(root), newField))
                throw new InvalidOperationException("日付欄の移動後に別の欄へフォーカスが移りました。");
        }
        catch (Exception error) when (error is OperationCanceledException or InvalidOperationException)
        {
            throw new InvalidOperationException($"日付フォーカス: {Id(oldField)}→{Id(newField)}; 現在={Id(FocusManager.GetFocusedElement(root))}; {string.Join(", ", events)}", error);
        }
        finally
        {
            oldField.LosingFocus -= Leaving;
            oldField.LostFocus -= Left;
            newField.GotFocus -= Arrived;
        }
    }
}
