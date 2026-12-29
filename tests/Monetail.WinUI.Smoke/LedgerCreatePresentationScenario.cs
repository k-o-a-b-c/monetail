using System.Reflection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Monetail.WinUI.Input;
using Monetail.WinUI.Views.Ledgers;
using Windows.Foundation;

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

    private async Task CheckNarrowCreationAsync(bool fromManagement)
    {
        using var fixture = new SyntheticConnection(saved: true)
        {
            HasPreviousLedger = fromManagement,
            ChoiceCount = fromManagement ? 1 : 0,
            FailCreation = true,
        };
        var root = await OpenSyntheticWindow(fixture);
        await StartSyntheticAsync();
        if (fromManagement)
            await OpenLedgerAdditionAsync(root);
        else
            await StartLedgerAdditionFromListAsync(root);
        var dialog = CreationDialog();
        var host = window!.AppWindow;
        var oldSize = host.Size;
        var scale = root.XamlRoot.RasterizationScale;
        try
        {
            host.ResizeClient(new((int)(520 * scale), (int)(620 * scale)));
            await Wait(() => root.ActualWidth is > 0 and < 540);
            var name = Find<TextBox>(dialog, "NewLedgerName");
            var error = Find<TextBlock>(dialog, "LedgerNameError");
            var create = CreateButton();
            var close = CloseCreationButton();
            // OS全体のDPIや文字設定は変えず、この製品ダイアログのフォントを2倍にする。
            name.FontSize *= 2;
            error.FontSize *= 2;
            create.FontSize *= 2;
            close.FontSize *= 2;
            await FocusTransferControl(name);
            await PressReceiptKey(0x0D, 0x11);
            await Wait(() => error.Visibility == Visibility.Visible && error.ActualHeight > 0);
            var scroll = Find<ScrollViewer>(dialog, "EditorScroll");
            var layout = new List<(bool Fits, string Details)> { await MeasureCreationMessage(error, scroll) };
            Check(fixture.Creations.Count == 0, "狭幅・拡大表示でも入力エラーでは送信しない");

            await PasteSavedInput(name, "表示確認", "表示確認");
            await PressReceiptKey(0x0D, 0x11);
            var notice = Find<InfoBar>(dialog, "CreationNotice");
            await Wait(() => name.IsReadOnly && notice.IsOpen && !string.IsNullOrEmpty(notice.Message) &&
                close.Content is "結果未確認のまま閉じる" && dialog.IsEnabled);
            var message = All(notice).OfType<TextBlock>().First(t => t.Text == notice.Message);
            message.FontSize *= 2;
            layout.Add(await MeasureCreationMessage(message, scroll));
            foreach (var button in new[] { create, close })
            {
                var label = All(button).OfType<TextBlock>().FirstOrDefault(t => t.Text == (string)button.Content);
                if (label is null)
                {
                    layout.Add((false, $"{button.Name}: 表示中のラベルが見つからない"));
                    continue;
                }
                var top = button.TransformToVisual(null).TransformPoint(new Point());
                var innerWidth = button.ActualWidth - button.Padding.Left - button.Padding.Right;
                var innerHeight = button.ActualHeight - button.Padding.Top - button.Padding.Bottom;
                var fit = MeasureCreationText(label, button,
                    new Rect(button.Padding.Left, button.Padding.Top, innerWidth, innerHeight));
                var window = root.XamlRoot.Size;
                layout.Add((fit.Fits && button.IsEnabled && label.FontSize == button.FontSize &&
                    top.X >= -1 && top.Y >= -1 && top.X + button.ActualWidth <= window.Width + 1 &&
                    top.Y + button.ActualHeight <= window.Height + 1,
                    $"{button.Name}: {fit.Details}, button={button.ActualWidth}x{button.ActualHeight}@{top.X},{top.Y}, window={window}"));
            }
            Check(layout.All(item => item.Fits), "狭幅・2倍文字でエラー、結果不明通知、再試行・閉じるの両ボタンを全文読める: " +
                string.Join("; ", layout.Select(item => $"{(item.Fits ? "OK" : "NG")} {item.Details}")));

            if (fromManagement)
            {
                await PressReceiptKey(0x1B);
                await Wait(CreationClosed);
                Check(fixture.Creations.Count == 1 && ManagementVisible(root, "AddLedgerButton"),
                    "拡大表示の管理側ダイアログもEscで未確認のまま閉じ、再送しない");
            }
            else
            {
                fixture.FailCreation = false;
                await FocusTransferControl(create);
                await PressReceiptKey(0x20);
                await Wait(CreationClosed);
                Check(fixture.Creations.Count == 2 && fixture.Creations[0] == fixture.Creations[1] &&
                    Visible(root, "LedgerChoicePage"), "拡大表示でも再試行をキーで実行し、同じ要求だけを1回再送する");
            }
        }
        finally
        {
            host.Resize(oldSize);
        }
    }

    private static async Task<(bool Fits, string Details)> MeasureCreationMessage(TextBlock text, ScrollViewer scroll)
    {
        // 1画面に収まらない通知も、先頭から末尾まで縦スクロールで読めればよい。
        text.UpdateLayout();
        var height = text.ActualHeight;
        var width = text.ActualWidth;
        var fit = MeasureCreationText(text, text, new Rect(0, 0, width, height));
        async Task<(bool Visible, string Bounds)> Edge(double y)
        {
            text.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false, TargetRect = new Rect(0, y, width, 1) });
            await Settle();
            var p = text.TransformToVisual(scroll).TransformPoint(new Point(0, y));
            var visible = p.X >= -1 && p.X + width <= scroll.ViewportWidth + 1 &&
                p.Y >= -1 && p.Y + 1 <= scroll.ViewportHeight + 1;
            return (visible, $"({p.X},{p.Y}),offset={scroll.VerticalOffset}");
        }
        var start = await Edge(0);
        var end = await Edge(Math.Max(0, height - 1));
        return (fit.Fits && start.Visible && end.Visible,
            $"{text.Name}: {fit.Details}, viewport={scroll.ViewportWidth}x{scroll.ViewportHeight}, " +
            $"extent={scroll.ExtentWidth}x{scroll.ExtentHeight}, first={start.Bounds}, last={end.Bounds}");
    }

    private static (bool Fits, string Details) MeasureCreationText(TextBlock text, FrameworkElement host, Rect available)
    {
        // 別のTextBlockへ実幅を渡すと、折返し境界の丸めや継承設定で行数が変わる。
        // 製品上の実際の文字配置を取得し、省略だけでなく親によるクリップも検出する。
        var run = text.Inlines.OfType<Run>().SingleOrDefault();
        if (run is null || run.Text != text.Text || run.Text.Length == 0)
            return (false, "表示中のラベル全文の位置を取得できない");
        var start = run.ContentStart;
        text.UpdateLayout();
        var transform = text.TransformToVisual(host);
        var fits = !text.IsTextTrimmed;
        var left = double.PositiveInfinity;
        var right = double.NegativeInfinity;
        var top = double.PositiveInfinity;
        var bottom = double.NegativeInfinity;
        for (var i = 0; i < run.Text.Length; i++)
        {
            var leading = start.GetPositionAtOffset(i, LogicalDirection.Forward).GetCharacterRect(LogicalDirection.Forward);
            var trailing = start.GetPositionAtOffset(i + 1, LogicalDirection.Forward).GetCharacterRect(LogicalDirection.Backward);
            fits &= leading.Height > 0 && trailing.Height > 0;
            foreach (var edge in new[] { leading, trailing })
            {
                var a = transform.TransformPoint(new Point(edge.X, edge.Y));
                var b = transform.TransformPoint(new Point(edge.X, edge.Y + edge.Height));
                left = Math.Min(left, a.X);
                right = Math.Max(right, a.X);
                top = Math.Min(top, a.Y);
                bottom = Math.Max(bottom, b.Y);
            }
        }
        return (fits && left >= available.X - 1 && right <= available.X + available.Width + 1 &&
            top >= available.Y - 1 && bottom <= available.Y + available.Height + 1,
            $"font={text.FontSize}, wrap={text.TextWrapping}, maxLines={text.MaxLines}, trimmed={text.IsTextTrimmed}, " +
            $"available={available}, glyphEdges=({left},{top})–({right},{bottom})");
    }
}
