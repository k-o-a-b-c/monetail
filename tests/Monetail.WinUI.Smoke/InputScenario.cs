using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Monetail.WinUI.Input;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    private async Task CheckInputControls()
    {
        // 日付の確定は実Enterで確認し、個々のショートカットの分岐は同じ製品ハンドラーで確認する。
        var first = new TextBox { Header = "人物名" };
        var disabled = new TextBox { IsEnabled = false };
        var hidden = new TextBox { Visibility = Visibility.Collapsed };
        var date = new DateInputBox { Header = "日付", AllowEmpty = true };
        var save = new Button { Content = "保存" };
        var cancel = new Button { Content = "キャンセル" };
        var multiline = new TextBox { AcceptsReturn = true };
        var combo = new ComboBox { ItemsSource = new[] { "A", "B" } };
        var panel = new StackPanel { Padding = new Thickness(24), Spacing = 8 };
        foreach (var control in new UIElement[] { first, disabled, hidden, date, save, cancel, multiline, combo })
            panel.Children.Add(control);
        var saves = 0;
        save.Click += (_, _) => saves++;
        var navigation = new FormKeyboard(panel, save, () => { saves++; return Task.CompletedTask; }, first, date, multiline);
        date.CancellationTarget = cancel;
        var inputWindow = new Window { Content = panel };
        var handle = WinRT.Interop.WindowNative.GetWindowHandle(inputWindow);
        inputWindow.Activate();
        SetForegroundWindow(handle);
        try
        {
            await Wait(() => panel.IsLoaded && GetForegroundWindow() == handle);
            await MoveAndObserve(first);
            await MoveAndObserve(date, panel);
            Check(ReferenceEquals(FocusManager.GetFocusedElement(panel.XamlRoot), date), "EnterはTab順に従い無効・非表示の欄を飛ばす");
            date.Text = "２０２６０４０１";
            Check(date.Text == "２０２６０４０１", "日付は入力途中に補完しない");
            await MoveAndObserve(save, panel, completed: () => date.Text == "2026/04/01");
            Check(ReferenceEquals(FocusManager.GetFocusedElement(panel.XamlRoot), save) && saves == 0 && date.Text == "2026/04/01",
                $"最後の入力欄のEnterは日付を確定して保存ボタンへ移動し、そのキーでは保存しない: focusIsSave={ReferenceEquals(FocusManager.GetFocusedElement(panel.XamlRoot), save)}; normalized={date.Text == "2026/04/01"}; saves={saves}; foreground={GetForegroundWindow() == WinRT.Interop.WindowNative.GetWindowHandle(inputWindow)}");
            Check(navigation.HandleEnter(false, false) is null && saves == 0, "ボタン上のEnterを横取りしない");

            await MoveAndObserve(date);
            await MoveAndObserve(first, panel, modifier: 0x10);
            Check(ReferenceEquals(FocusManager.GetFocusedElement(panel.XamlRoot), first), "Shift+Enterは前の入力へ移動");
            await navigation.HandleEnter(true, false)!;
            Check(saves == 1, "Ctrl+Enterは登録・保存の処理を1回呼ぶ");
            save.IsEnabled = false;
            Check(navigation.HandleEnter(true, false) is null && saves == 1, "Ctrl+Enterは無効な保存を実行しない");
            save.IsEnabled = true;

            await MoveAndObserve(date);
            date.Text = "not a date";
            await MoveAndObserve(cancel);
            Check(date.Text == "not a date", "キャンセルへ移るとき日付を補完しない");
            await MoveAndObserve(date);
            await MoveAndObserve(save);
            Check(date.Text == "", "空欄可の日付は不正入力を空欄に補正");
            date.AllowEmpty = false;
            await MoveAndObserve(date);
            date.Text = "不正";
            var before = DateTime.Now.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture);
            await MoveAndObserve(save);
            Check(date.Text == before || date.Text == DateTime.Now.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture),
                "必須の日付は不正入力をWindowsの本日に補正");

            await MoveAndObserve(multiline);
            Check(navigation.HandleEnter(false, false) is null && navigation.HandleEnter(true, false) is null && saves == 1,
                "複数行入力の標準操作を優先する");
            await MoveAndObserve(combo);
            var opened = false;
            void ComboOpened(object? sender, object args) => opened = true;
            combo.DropDownOpened += ComboOpened;
            try
            {
                combo.IsDropDownOpen = true;
                await Wait(() => opened && combo.IsDropDownOpen);
            }
            finally { combo.DropDownOpened -= ComboOpened; }
            Check(navigation.HandleEnter(false, false) is null && navigation.HandleEnter(true, false) is null && saves == 1,
                "候補を開いている間のEnterはコンボボックスを優先する");
            combo.IsDropDownOpen = false;

            var dialogName = new TextBox { Header = "人物名" };
            var dialogDate = new DateInputBox { Header = "有効終了日" };
            var dialogBody = new StackPanel { Spacing = 12 };
            dialogBody.Children.Add(dialogName);
            dialogBody.Children.Add(dialogDate);
            var dialog = new ContentDialog { Title = "人物の追加", Content = dialogBody,
                PrimaryButtonText = "登録", CloseButtonText = "キャンセル", DefaultButton = ContentDialogButton.None,
                XamlRoot = panel.XamlRoot };
            var dialogSaves = 0;
            dialog.PrimaryButtonClick += (_, _) => dialogSaves++;
            var dialogKeyboard = FormKeyboard.ForDialog(dialog, () => { dialogSaves++; return Task.CompletedTask; }, dialogName, dialogDate);
            // スタイル経由の事前購読を検証するため、実際のOpenedまではテストから対象を登録しない。
            var shown = 0;
            dialog.Opened += (_, _) => shown++;
            var showing = dialog.ShowAsync();
            try
            {
                await Wait(() => shown == 1 && dialogDate.ActualWidth > 0);
                Check(DialogInputReady(dialog), "後から初めて確認したダイアログでも今回の実Openedを観測済み");
                var primary = All(dialog).OfType<Button>().Single(button => Equals(button.Content, dialog.PrimaryButtonText));
                await MoveAndObserve(dialogDate);
                dialogDate.Text = "20260401";
                await MoveAndObserve(primary, dialog, completed: () => dialogDate.Text == "2026/04/01");
                Check(ReferenceEquals(FocusManager.GetFocusedElement(panel.XamlRoot), primary) && dialogSaves == 0 &&
                    dialogDate.Text == "2026/04/01", "ダイアログの最終欄のEnterも保存せず標準の登録ボタンへ移動");
                await MoveAndObserve(dialogName);
                await dialogKeyboard.HandleEnter(true, false)!;
                Check(dialogSaves == 1, "ダイアログ内でもCtrl+Enterの保存を1回だけ呼ぶ");
                dialog.IsPrimaryButtonEnabled = false;
                Check(dialogKeyboard.HandleEnter(true, false) is null && dialogSaves == 1,
                    "ダイアログの保存不可状態はCtrl+Enterでも尊重する");
            }
            finally { dialog.Hide(); await showing; }
            Check(!DialogInputReady(dialog), "閉じたダイアログを前回のOpenedで操作しない");
            var reopened = dialog.ShowAsync();
            try
            {
                await Wait(() => shown == 2 && dialog.IsLoaded);
                ObserveDialog(dialog);
                Check(DialogInputReady(dialog),
                    "同一ダイアログの再表示はその回のOpened後に操作でき、表示中の再観測では再待機しない");
            }
            finally { dialog.Hide(); await reopened; }
        }
        finally { inputWindow.Close(); }
    }

    // FocusManagerの切替、実LostFocusでの日付補完、EnterのKeyUpは別々に完了する。
    private static async Task MoveAndObserve(Control target, UIElement? enterScope = null, ushort modifier = 0, Func<bool>? completed = null)
    {
        await Wait(() => target.IsLoaded && target.ActualWidth > 0);
        var previous = FocusManager.GetFocusedElement(target.XamlRoot) as FrameworkElement;
        if (enterScope is null && ReferenceEquals(previous, target)) return;
        var lost = previous is null;
        var got = false;
        var keyUp = enterScope is null;
        RoutedEventHandler onLost = (_, _) => lost = true;
        RoutedEventHandler onGot = (_, _) => got = true;
        KeyEventHandler onUp = (_, args) => { if (args.Key == global::Windows.System.VirtualKey.Enter) keyUp = true; };
        if (previous is not null) previous.LostFocus += onLost;
        target.GotFocus += onGot;
        enterScope?.AddHandler(UIElement.KeyUpEvent, onUp, true);
        try
        {
            if (enterScope is not null) SendReceiptKey(0x0D, modifier);
            else if (!target.Focus(FocusState.Keyboard)) throw new InvalidOperationException("入力試験のフォーカス移動に失敗しました。");
            await Wait(() => lost && got && keyUp && ReferenceEquals(FocusManager.GetFocusedElement(target.XamlRoot), target)
                && (completed?.Invoke() ?? true));
        }
        catch (OperationCanceledException error)
        {
            throw new InvalidOperationException($"入力移動が完了しませんでした: from={previous?.GetType().Name}; to={target.GetType().Name}; lost={lost}; got={got}; keyUp={keyUp}; focusMatches={ReferenceEquals(FocusManager.GetFocusedElement(target.XamlRoot), target)}; completed={completed?.Invoke()}", error);
        }
        finally
        {
            if (previous is not null) previous.LostFocus -= onLost;
            target.GotFocus -= onGot;
            enterScope?.RemoveHandler(UIElement.KeyUpEvent, onUp);
        }
    }
}
