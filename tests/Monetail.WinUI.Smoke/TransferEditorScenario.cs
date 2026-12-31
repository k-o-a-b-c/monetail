using System.Collections.Concurrent;
using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Windowing;
using Monetail.WinUI.Input;
using Monetail.WinUI.Views.Transfers;
using Monetail.Windows.Presentation.Transfers;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transfers;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Workspace;
using Windows.Foundation;
using Windows.Graphics;
using Windows.ApplicationModel.DataTransfer;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    private TransferEditorPage TransferView => CurrentTransferPage ?? throw new InvalidOperationException("振替入力Pageがありません。");
    private TransferEditorState? TransferEditing => CurrentTransferPage?.ViewModel?.Editor;
    private static async Task FocusTransferControl(Control target)
    {
        await Wait(() => target.IsLoaded && target.ActualWidth > 0);
        if (!target.Focus(FocusState.Keyboard)) throw new InvalidOperationException("振替入力へフォーカスできません: " + target.Name);
        await Wait(() => ReferenceEquals(FocusManager.GetFocusedElement(target.XamlRoot), target));
    }
    private async Task PasteSavedInput(TextBox input, string raw, string expected)
    {
        await ActivateReceiptInputWindowAsync();
        await FocusTransferControl(input);
        input.SelectAll();
        var data = new DataPackage();
        data.SetText(raw);
        await WaitForClipboard(() => Clipboard.SetContent(data));
        try
        {
            await PressReceiptKey(0x56, 0x11);
            await Wait(() => input.Text == expected);
        }
        catch (OperationCanceledException error)
        {
            throw new InvalidOperationException($"実Ctrl+Vの結果が不一致: input={input.Name}; text={JsonSerializer.Serialize(input.Text)}", error);
        }
        finally
        {
            await WaitForClipboard(Clipboard.Clear);
        }
    }
    private static Task WaitForClipboard(Action change)
    {
        // 他プロセスがクリップボードを開いている間だけ待つ。貼り付け操作自体は再送しない。
        return Wait(() =>
        {
            try
            {
                change();
                return true;
            }
            catch (COMException error) when (error.HResult == unchecked((int)0x800401D0)) // CLIPBRD_E_CANT_OPEN
            {
                return false;
            }
        });
    }
    private async Task TypeTransferName(FrameworkElement root, string text, bool replaceExisting = false)
    {
        var box = Find<AutoSuggestBox>(root, "TransferName");
        await Wait(() => box.IsLoaded && box.ActualWidth > 0 && All(box).OfType<TextBox>().Any(t => t.IsLoaded));
        await ActivateReceiptInputWindowAsync();
        var input = All(box).OfType<TextBox>().First(t => t.IsLoaded);
        input.Focus(FocusState.Keyboard);
        await Wait(() => ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), input));
        if (replaceExisting)
        {
            input.SelectAll();
            if (!input.IsEnabled || input.IsReadOnly || input.SelectionStart != 0 || input.SelectionLength != input.Text.Length)
                throw new InvalidOperationException("振替名の置換対象を選択できません。");
        }

        var events = text.SelectMany(c => new[] {
            new ReceiptNativeInput { Type = 1, Data = new() { Key = new() { Scan = c, Flags = 4 } } },
            new ReceiptNativeInput { Type = 1, Data = new() { Key = new() { Scan = c, Flags = 6 } } }
        }).ToArray();
        var original = input.Text;
        var characters = 0;
        var beforeChanges = 0;
        var userChanges = 0;
        var restoredOriginal = false;
        AutoSuggestionBoxTextChangeReason? lastReason = null;
        void OnCharacterReceived(object sender, CharacterReceivedRoutedEventArgs args) => characters++;
        void OnBeforeTextChanging(TextBox sender, TextBoxBeforeTextChangingEventArgs args) => beforeChanges++;
        void OnTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
        {
            lastReason = args.Reason;
            if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput) userChanges++;
            if (userChanges != 0 && args.Reason == AutoSuggestionBoxTextChangeReason.ProgrammaticChange &&
                sender.Text == original && original != text) restoredOriginal = true;
        }

        input.CharacterReceived += OnCharacterReceived;
        input.BeforeTextChanging += OnBeforeTextChanging;
        box.TextChanged += OnTextChanged;
        try
        {
            if (SendInput((uint)events.Length, events, Marshal.SizeOf<ReceiptNativeInput>()) != events.Length)
                throw new Win32Exception(Marshal.GetLastWin32Error());
            await Wait(() => TransferEditing?.Draft.Name == text);
        }
        catch (OperationCanceledException error)
        {
            throw new InvalidOperationException(
                $"振替名の実キー入力が未反映: focused={ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), input)}; " +
                $"foreground={window is { } active && GetForegroundWindow() == WinRT.Interop.WindowNative.GetWindowHandle(active)}; " +
                $"characters={characters}; beforeChanges={beforeChanges}; userChanges={userChanges}; lastReason={lastReason}; restoredOriginal={restoredOriginal}; " +
                $"inputMatches={input.Text == text}; textMatches={box.Text == text}; draftMatches={TransferEditing?.Draft.Name == text}", error);
        }
        finally
        {
            box.TextChanged -= OnTextChanged;
            input.BeforeTextChanging -= OnBeforeTextChanging;
            input.CharacterReceived -= OnCharacterReceived;
        }
    }
    private static Button TransferDialogFooter(FrameworkElement root, ContentDialogResult action)
    {
        var dialog = Find<ContentDialog>(root, "TransferConfirmationDialog");
        var text = action == ContentDialogResult.Primary ? dialog.PrimaryButtonText : action == ContentDialogResult.Secondary ? dialog.SecondaryButtonText : dialog.CloseButtonText;
        return All(dialog).OfType<Button>().Where(b => Equals(b.Content, text)).OrderByDescending(b => b.IsLoaded).First();
    }
    private async Task ConfirmTransfer(FrameworkElement root, ContentDialogResult action)
    {
        await Wait(() => EditorDialog(root, "TransferConfirmationDialog") is { } modal && DialogInputReady(modal) && TransferDialogFooter(root, action).IsLoaded);
        await InvokeAsync(() => TransferDialogFooter(root, action));
        await Wait(() => !(CurrentTransferPage?.HasDialog ?? false));
    }
    private async Task SetAndLeaveTransferAmount(FrameworkElement root, int value)
    {
        var amount = Find<TextBox>(root, "TransferAmount");
        await FocusTransferControl(amount);
        amount.Text = value.ToString(CultureInfo.InvariantCulture);
        await Wait(() => TransferEditing?.Draft.Amount == value);
        await FocusTransferControl(Find<TextBox>(root, "TransferMemo"));
        await Wait(() => amount.Text == value.ToString("N0", CultureInfo.InvariantCulture));
    }
    private async Task FillTransfer(FrameworkElement root, PaymentServer masters, string name = "ATM")
    {
        Find<TimeInputBox>(root, "TransferTime").Text = "12:34:56"; await TypeTransferName(root, name);
        var from = Find<ComboBox>(root, "TransferFrom"); var to = Find<ComboBox>(root, "TransferTo");
        from.SelectedItem = from.Items.Cast<Monetail.Windows.Presentation.Transfers.TransferPaymentChoice>().Single(c => c.Id == masters.ActiveId);
        to.SelectedItem = to.Items.Cast<Monetail.Windows.Presentation.Transfers.TransferPaymentChoice>().Single(c => c.Id == masters.OtherActiveId);
        Find<TextBox>(root, "TransferAmount").Text = "1000"; await Wait(() => Find<Button>(root, "TransferSave").IsEnabled);
        await FocusTransferControl(Find<TextBox>(root, "TransferAmount"));
    }
    private async Task DoubleClickRecordRow(FrameworkElement root, string listName)
    {
        var editorWindow = window ?? throw new InvalidOperationException("記録一覧のWindowがありません。");
        // 連続生成したWindowはOSにより位置がずれる。実マウスを送る前に画面内へ配置する。
        var area = DisplayArea.GetFromWindowId(editorWindow.AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        TraceInvocation($"{listName}DoubleClick: position={editorWindow.AppWindow.Position.X},{editorWindow.AppWindow.Position.Y}; workArea={area.X},{area.Y},{area.Width},{area.Height}");
        editorWindow.AppWindow.Move(new PointInt32(area.X, area.Y));
        await Wait(() => editorWindow.AppWindow.Position.X == area.X && editorWindow.AppWindow.Position.Y == area.Y);
        await ActivateReceiptInputWindowAsync();
        var list = Find<ListView>(root, listName);
        var selected = list.SelectedItem ?? throw new InvalidOperationException("ダブルクリック対象が未選択です。");
        list.ScrollIntoView(selected, ScrollIntoViewAlignment.Leading);
        var host = root.XamlRoot.Content;
        var handle = WinRT.Interop.WindowNative.GetWindowHandle(editorWindow);
        ReceiptScreenPoint? cursor = null;
        // 読込完了直後は通知・スクロール位置の復元で行が動く。実現済みの「同じ行」を
        // その時点の可視領域で探し、ポインター移動後にも同じ物理画素でヒットを確認して初めて押す。
        await Wait(() =>
        {
            if (!ReferenceEquals(list.SelectedItem, selected) ||
                list.ContainerFromItem(selected) is not ListViewItem { IsLoaded: true } item ||
                !ReferenceEquals(list.ItemFromContainer(item), selected) ||
                All(list).OfType<ScrollViewer>().FirstOrDefault() is not { } scroller)
                return false;
            var viewport = scroller.TransformToVisual(host).TransformBounds(new Rect(0, 0, scroller.ViewportWidth, scroller.ViewportHeight));
            var scale = root.XamlRoot.RasterizationScale;
            foreach (var label in All(item).OfType<TextBlock>().Where(t => t.IsLoaded && !string.IsNullOrEmpty(t.Text)))
            {
                var bounds = label.TransformToVisual(host).TransformBounds(new Rect(0, 0, label.ActualWidth, label.ActualHeight));
                bounds.Intersect(viewport);
                if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0)
                    continue;
                var point = new ReceiptScreenPoint { X = (int)Math.Round((bounds.X + bounds.Width / 2) * scale),
                    Y = (int)Math.Round((bounds.Y + bounds.Height / 2) * scale) };
                var logical = new Point(point.X / scale, point.Y / scale);
                var hit = VisualTreeHelper.FindElementsInHostCoordinates(logical, root).FirstOrDefault();
                DependencyObject? row = hit;
                while (row is not null && row is not ListViewItem)
                    row = VisualTreeHelper.GetParent(row);
                if (!ReferenceEquals(row, item)) continue;
                if (!ClientToScreen(handle, ref point)) throw new Win32Exception(Marshal.GetLastWin32Error());
                if (point.X < area.X || point.Y < area.Y || point.X >= area.X + area.Width || point.Y >= area.Y + area.Height)
                    continue;
                if (cursor is { } previous && previous.X == point.X && previous.Y == point.Y && GetForegroundWindow() == handle)
                {
                    TraceInvocation($"{listName}DoubleClick: selectedIndex={list.SelectedIndex}; hit={hit?.GetType().Name}; point={point.X},{point.Y}; scale={scale}");
                    return true;
                }
                if (!SetCursorPos(point.X, point.Y)) throw new Win32Exception(Marshal.GetLastWin32Error());
                cursor = point;
                return false;
            }
            cursor = null;
            return false;
        });
        var events = new uint[] { 2, 4 }.Select(flag => new ReceiptNativeInput { Type = 0, Data = new() { Mouse = new() { Flags = flag } } }).ToArray();
        if (SendInput(2, events, Marshal.SizeOf<ReceiptNativeInput>()) != 2) throw new Win32Exception(Marshal.GetLastWin32Error());
        // 2回の押下を別の入力ターンで配信し、同一タイムスタンプの合成クリックにしない。
        await Task.Delay(50);
        if (SendInput(2, events, Marshal.SizeOf<ReceiptNativeInput>()) != 2) throw new Win32Exception(Marshal.GetLastWin32Error());
    }
    private async Task CheckTransferReview()
    {
        using var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true };
        var masters = new PaymentServer();
        var server = new TransferInputServer(masters);
        fixture.PeopleHandler = (_, _) => Task.FromResult(PaymentServer.Json(masters.People()));
        fixture.UsePaymentPermissions(masters); fixture.PaymentsHandler = masters.HandleAsync;
        fixture.TransfersHandler = server.HandleAsync;
        var root = await OpenSyntheticWindow(fixture);
        await StartSyntheticAsync();
        var editorWindow = window ?? throw new InvalidOperationException("振替入力のWindowがありません。");
        await editorWindow.OpenTransferEditorAsync(null);
        await FillTransfer(root, masters);
        var editor = TransferEditing ?? throw new InvalidOperationException("振替の編集状態がありません。");
        var to = Find<ComboBox>(root, "TransferTo");
        to.SelectedItem = to.Items.Cast<Monetail.Windows.Presentation.Transfers.TransferPaymentChoice>().Single(c => c.Id == masters.ActiveId);
        var date = Find<DateInputBox>(root, "TransferDate");
        var time = Find<TimeInputBox>(root, "TransferTime");
        TextBlock FieldError(string name) => Find<TextBlock>(root, $"Transfer{name}Error");
        var errors = new[] { "Name", "From", "To", "Amount", "Memo" }.Select(FieldError).ToArray();
        var error = FieldError("To");
        var amount = Find<TextBox>(root, "TransferAmount");
        await Wait(() => error.Visibility == Visibility.Visible && error.ActualHeight > 0);
        Check(editor.Draft.From.PaymentMethodId == masters.ActiveId && editor.Draft.To.PaymentMethodId == masters.ActiveId &&
            error.Text == "振替元と振替先は異なる支払方法を選択してください。" && date.Description is null && time.Description is null &&
            errors.All(e => ReferenceEquals(e, error) || e.Visibility == Visibility.Collapsed), "同一支払方法は選択を保持し、専用の振替先エラーだけを表示");
        // Visibilityの通知時には、折り畳む前のActualHeightが残る。共通の親で再配置して各欄の実座標を確認する。
        var panel = (StackPanel)error.Parent;
        panel.UpdateLayout();
        var toBottom = to.TransformToVisual(panel).TransformPoint(new(0, to.ActualHeight)).Y;
        var errorTop = error.TransformToVisual(panel).TransformPoint(new(0, 0)).Y;
        var errorBottom = error.TransformToVisual(panel).TransformPoint(new(0, error.ActualHeight)).Y;
        var amountTop = amount.TransformToVisual(panel).TransformPoint(new(0, 0)).Y;
        Check(to.ActualHeight > 0 && errorTop >= toBottom && errorBottom > errorTop && errorBottom <= amountTop,
            $"同一支払方法のエラーを振替先の直下・金額より前に配置: toBottom={toBottom}, error=[{errorTop},{errorBottom}], amountTop={amountTop}, panelHeight={panel.ActualHeight}");
        await FocusTransferControl(amount);
        await PressReceiptKey(0x0D, 0x11);
        await Settle();
        Check(!Find<Button>(root, "TransferSave").IsEnabled && server.Writes.Count == 0 && EditorDialog(root, "TransferConfirmationDialog") is not { IsLoaded: true }, "同一支払方法は保存ボタンとCtrl+Enterから送信できない");
        to.SelectedItem = to.Items.Cast<Monetail.Windows.Presentation.Transfers.TransferPaymentChoice>().Single(c => c.Id == masters.OtherActiveId);
        await Wait(() => error.Visibility == Visibility.Collapsed && Find<Button>(root, "TransferSave").IsEnabled);
        Check(editor.Draft.From.PaymentMethodId == masters.ActiveId && editor.Draft.To.PaymentMethodId == masters.OtherActiveId && error.Text == "", "振替先の修正で専用エラーを消し、両選択と保存可否を反映");
        var from = Find<ComboBox>(root, "TransferFrom");
        var save = Find<Button>(root, "TransferSave");
        var selectedFrom = editor.Draft.From;
        var selectedTo = editor.Draft.To;
        var beforeFills = server.Autofills;
        bool Focused(Control field) => ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), field);
        bool SelectionsKept() => editor.Draft.From == selectedFrom && editor.Draft.To == selectedTo &&
            (from.SelectedItem as TransferPaymentChoice)?.Id == selectedFrom.PaymentMethodId &&
            (to.SelectedItem as TransferPaymentChoice)?.Id == selectedTo.PaymentMethodId;
        string Observed() => $"focus={(FocusManager.GetFocusedElement(root.XamlRoot) as FrameworkElement)?.Name}; " +
            $"date='{date.Text}'/{editor.Draft.TransactionDate}/{editor.Draft.UnresolvedDateText}, description='{date.Description}'; " +
            $"time='{time.Text}'/{editor.Draft.TransactionTime}/{editor.Draft.UnresolvedTimeText}, description='{time.Description}'; " +
            $"from={editor.Draft.From}, selected={from.SelectedItem}, expected={selectedFrom}; " +
            $"to={editor.Draft.To}, selected={to.SelectedItem}, expected={selectedTo}; fromError='{FieldError("From").Text}'; " +
            $"save={save.IsEnabled}, dialog={TransferView.HasDialog}, autofills={server.Autofills}/{beforeFills}, writes={server.Writes.Count}";
        async Task Expect(string phase, Func<bool> ready,
            [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(ready))] string? expected = null)
        {
            try { await Wait(ready); }
            catch (OperationCanceledException ex) { throw new InvalidOperationException($"{phase}: 期待={expected}; 実測={Observed()}", ex); }
            Check(ready(), phase);
        }
        const string dateError = "有効な日付を入力してください。", timeError = "有効な時刻を入力してください。";
        var december30 = new DateOnly(masters.Today.Year, 12, 30);
        if (december30 > masters.Today) december30 = december30.AddYears(-1);
        await Expect("元と先を手動で選択した有効な状態から開始", () => selectedFrom.Source == TransferSelectionSource.Manual &&
            selectedTo.Source == TransferSelectionSource.Manual && SelectionsKept() && save.IsEnabled);
        await PasteSavedInput(date, "12/30", "12/30");
        await Expect("月日だけの編集中は生入力を保持しエラーを表示しない", () => Focused(date) && date.Text == "12/30" &&
            editor.Draft.UnresolvedDateText == date.Text && date.Description is null);
        await FocusTransferControl(time);
        await Expect("省略日付は離脱で年月日に整形", () => Focused(time) && editor.Draft.TransactionDate == december30 &&
            date.Text == december30.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture) && date.Description is null);
        await PasteSavedInput(time, "9:15", "9:15");
        await Expect("省略時刻は入力中にエラーを表示しない", () => Focused(time) && time.Text == "9:15" &&
            editor.Draft.UnresolvedTimeText == time.Text && time.Description is null);
        await FocusTransferControl(amount);
        await Expect("省略時刻は離脱で秒まで整形", () => Focused(amount) && editor.Draft.TransactionTime == new TimeOnly(9, 15) &&
            time.Text == "09:15:00" && time.Description is null);
        await PasteSavedInput(date, "未確定", "未確定");
        await Expect("未確定の日付は入力中にエラーを出さない", () => Focused(date) && date.Text == "未確定" &&
            editor.Draft.UnresolvedDateText == date.Text && date.Description is null);
        await FocusTransferControl(time);
        await Expect("不正日付の離脱で原文・手動選択を保持し、日付欄で理由を示す", () => Focused(time) && date.Text == "未確定" &&
            editor.Draft.UnresolvedDateText == date.Text && Equals(date.Description, dateError) && SelectionsKept() && !save.IsEnabled);
        await PasteSavedInput(time, "不正時刻", "不正時刻");
        await Expect("時刻の入力中は日付だけにエラーを残す", () => Focused(time) && time.Text == "不正時刻" &&
            editor.Draft.UnresolvedTimeText == time.Text && time.Description is null && Equals(date.Description, dateError));
        await FocusTransferControl(amount);
        await PressReceiptKey(0x0D, 0x11);
        await Settle();
        await Expect("不正な日時ではCtrl+Enterで確認も保存もせず両欄の原文と理由を保持", () => Focused(amount) &&
            date.Text == "未確定" && editor.Draft.UnresolvedDateText == date.Text && Equals(date.Description, dateError) &&
            time.Text == "不正時刻" && editor.Draft.UnresolvedTimeText == time.Text && Equals(time.Description, timeError) &&
            SelectionsKept() && !save.IsEnabled && server.Writes.Count == 0 && !TransferView.HasDialog);
        var yesterday = masters.Today.AddDays(-1);
        var ymd = yesterday.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture);
        await PasteSavedInput(time, "12:34:56", "12:34:56");
        await PasteSavedInput(date, ymd, ymd);
        await FocusTransferControl(amount);
        await Expect("期間外の元は由来を保持して要再選択と理由を表示し、候補から外して保存を停止", () => Focused(amount) &&
            editor.Draft.TransactionDate == yesterday && date.Description is null && time.Description is null && SelectionsKept() && !save.IsEnabled &&
            from.SelectedItem is TransferPaymentChoice { CanSelect: false } unavailable && unavailable.Name.Contains("要再選択") &&
            FieldError("From").Visibility == Visibility.Visible && !string.IsNullOrWhiteSpace(FieldError("From").Text) &&
            to.Items.Cast<TransferPaymentChoice>().All(c => c.Id != masters.ActiveId));
        var today = masters.Today.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture);
        await PasteSavedInput(date, today, today);
        await FocusTransferControl(amount);
        await Expect("元の日付なら同じ手動選択で保存可、日付変更では補完も保存もしない", () => Focused(amount) &&
            editor.Draft.TransactionDate == masters.Today && SelectionsKept() && save.IsEnabled && errors.All(e => e.Visibility == Visibility.Collapsed) &&
            date.Description is null && time.Description is null && server.Autofills == beforeFills && server.Writes.Count == 0);
        var memo = Find<TextBox>(root, "TransferMemo");
        await FocusTransferControl(memo);
        await Wait(() => amount.Text == "1,000");
        await FocusTransferControl(amount);
        await Wait(() => amount.Text == "1000");
        Check(editor.Draft.Amount == 1000 && editor.Draft.UnresolvedAmountText is null && Find<Button>(root, "TransferSave").IsEnabled,
            "金額は離脱時だけ桁区切りで表示し、編集値と保存可否を変えない");
        try
        {
            foreach (var raw in new[] { "前\r後", "前\n後", "前\r\n後" })
            {
                memo.Text = "";
                await Wait(() => editor.Draft.Memo is null);
                var data = new DataPackage();
                data.SetText(raw);
                Clipboard.SetContent(data);
                await FocusTransferControl(memo);
                await PressReceiptKey(0x56, 0x11);
                await Settle();
                await Wait(() => memo.Text == "前後" && editor.Draft.Memo == "前後");
                Check(memo.Text == "前後" && editor.Draft.Memo == "前後" && editor.HasUnsavedChanges && !memo.AcceptsReturn && memo.TextWrapping == TextWrapping.NoWrap, "CR/LF貼り付けは1行入力を維持して全行を反映");
                Check(Find<Button>(root, "TransferSave").IsEnabled && errors.All(e => e.Visibility == Visibility.Collapsed) && server.Writes.Count == 0 && await Clipboard.GetContent().GetTextAsync() == raw, "全行の連結後も保存可能・自動送信なし、クリップボードの元文字列は変更しない");
                memo.Text = "";
                await Wait(() => editor.Draft.Memo is null);
                Check(Find<Button>(root, "TransferSave").IsEnabled && errors.All(e => e.Visibility == Visibility.Collapsed), "貼り付け後の全削除は従来どおりメモnullとして扱う");
            }
        }
        finally { Clipboard.Clear(); }
        // 次の合成Windowを開く前に離脱を完了し、旧Windowの閉鎖確認を持ち越さない。
        await InvokeAsync(() => Find<Button>(root, "TransferBack"));
        await ConfirmTransfer(root, ContentDialogResult.Secondary);
        await Wait(() => TransferEditing is null);
        Check(server.Writes.Count == 0, "貼り付け試験の未保存入力は明示破棄し、次の画面試験へ確認ダイアログを持ち越さない");
    }
    private async Task CheckTransferEditor()
    {
        using var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true };
        var masters = new PaymentServer();
        var server = new TransferInputServer(masters);
        var active = masters.Rows.FindIndex(p => p.PaymentMethodId == masters.ActiveId);
        masters.Rows[active] = masters.Rows[active] with
        {
            ValidFrom = null,
            ValidTo = null
        };
        fixture.PeopleHandler = (_, _) => Task.FromResult(PaymentServer.Json(masters.People()));
        fixture.UsePaymentPermissions(masters); fixture.PaymentsHandler = masters.HandleAsync;
        fixture.TransfersHandler = server.HandleAsync;
        var root = await OpenSyntheticWindow(fixture);
        await StartSyntheticAsync();
        var editorWindow = window ?? throw new InvalidOperationException("振替入力のWindowがありません。");
        await InvokeAsync(() => Find<Button>(root, "TransferRegisterPlaceholder"));
        await Wait(() => TransferEditing is not null && Find<AutoSuggestBox>(root, "TransferName").IsLoaded);
        var editorView = Find<TransferEditorPage>(root, "TransferEntry");
        var presentation = editorView.ViewModel ?? throw new InvalidOperationException("振替編集VMがありません。");
        Check(root.FindName("TransferDate") is null && ReferenceEquals(editorView.FindName("TransferDate"), Find<DateInputBox>(root, "TransferDate")) &&
            ReferenceEquals(presentation.Editor, TransferEditing) && ReferenceEquals(presentation.Editor.Draft, TransferEditing!.Draft) && !editorView.IsTabStop,
            "振替入力はViewの名前スコープへ分離し、同じ編集モデルと下書きを使う");
        Check(ReferenceEquals(Find<Button>(root, "TransferSave").Command, presentation.SaveCommand) &&
            ReferenceEquals(Find<Button>(root, "TransferReuse").Command, presentation.ReuseCommand) &&
            ReferenceEquals(Find<Button>(root, "TransferDelete").Command, presentation.DeleteCommand),
            "保存・流用・削除は同じVMの型付きCommandでWindowへ通知する");
        Check(!TransferEditing!.HasUnsavedChanges && TransferEditing.Draft.Amount is null && TransferEditing.Draft.From.PaymentMethodId is null && TransferEditing.IsMidnight == true, "振替新規は当日0時・支払方法と金額未入力で未変更");
        Check(!Visible(root, "RecordContent") && Find<Monetail.WinUI.Views.Transfers.TransferEditorPage>(root, "TransferEditorPage").Visibility == Visibility.Visible && Find<Button>(root, "TransferDelete").Visibility == Visibility.Collapsed, "振替専用画面は3一覧を置き換え共通ヘッダーと左上戻るを保持");
        await FillTransfer(root, masters, " ATM ");
        var nameBox = Find<AutoSuggestBox>(root, "TransferName");
        var nameInput = All(nameBox).OfType<TextBox>().First(t => t.IsLoaded);
        await PasteSavedInput(nameInput, " A\r\n  TM ", " A  TM ");
        await Wait(() => TransferEditing!.Draft.Name == " A  TM ");
        var input = TransferEditing;
        Find<TextBox>(root, "TransferAmount").Text = "2147483648";
        await Wait(() => input!.Draft.UnresolvedAmountText == "2147483648" && !Find<Button>(root, "TransferSave").IsEnabled);
        Check(Find<TextBlock>(root, "TransferAmountError").Visibility == Visibility.Visible && !string.IsNullOrWhiteSpace(Find<TextBlock>(root, "TransferAmountError").Text) &&
            !Find<Button>(root, "TransferSave").IsEnabled && TransferEditing == input && input.Draft.UnresolvedAmountText == "2147483648", "Int32超過の生入力を保持し保存不可");
        Find<TextBox>(root, "TransferAmount").Text = "1000";
        Find<TextBox>(root, "TransferMemo").Text = " ";
        await Wait(() => TransferEditing!.Draft.Amount == 1000 && TransferEditing.Draft.Memo == " " && Find<Button>(root, "TransferSave").IsEnabled);
        var keyboard = (FormKeyboard)typeof(Monetail.WinUI.Views.Transfers.TransferEditorPage).GetField("transferKeyboard", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(TransferView)!;
        await FocusTransferControl(Find<TextBox>(root, "TransferMemo"));
        await keyboard.HandleEnter(false, false)!;
        try
        {
            await Wait(() => ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), Find<Button>(root, "TransferSave")));
        }
        catch (TaskCanceledException error) { throw new InvalidOperationException($"メモEnter後: focus={(FocusManager.GetFocusedElement(root.XamlRoot) as FrameworkElement)?.Name}; saveEnabled={Find<Button>(root, "TransferSave").IsEnabled}; composing={keyboard.IsComposing}", error); }
        Check(ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), Find<Button>(root, "TransferSave")) && server.Writes.Count == 0, "メモのEnterは保存ボタンへ移動するだけで登録しない");
        await PressReceiptKey(0x0D, 0x11);
        await Wait(() => TransferEditing is null && Find<ListView>(root, "TransferList").Items.Count == 1);
        var saved = server.Rows.Values.Single();
        Check(saved.Amount == 1000 && saved.Memo is null && saved.Name == "A  TM" && server.Writes.Count == 1, "実Ctrl+Vの全行と内部空白を残し、前後空白を除いた振替名でPOSTを送る");
        Check(((Monetail.Windows.Presentation.Transfers.TransferListItem)Find<ListView>(root, "TransferList").SelectedItem).Transfer.TransferId == saved.TransferId, "登録成功後は保存行を選択する");
        Find<ListView>(root, "TransferList").SelectedIndex = 0;
        await Settle();
        Check(server.Details == 0, "振替の単一選択は詳細GETしない");
        await DoubleClickRecordRow(root, "TransferList");
        await Wait(() => TransferEditing is not null && Find<Button>(root, "TransferSave").IsLoaded);
        Check(server.Details == 1, "振替行の実ダブルクリックは詳細GETを1回だけ実行する");
        Check(!TransferEditing!.HasUnsavedChanges && TransferEditing.Revision == saved.Revision && Equals(Find<Button>(root, "TransferSave").Content, "更新"), "既存編集はID・版・保存値と更新操作を復元");
        Check(Find<Button>(root, "TransferSave").IsEnabled, "業務値が未変更でも更新の確認・無変更PUTを利用可能");
        await SetAndLeaveTransferAmount(root, 2000);
        Find<DateInputBox>(root, "TransferDate").Text = DateTime.Today.AddDays(1).ToString("yyyy/MM/dd", CultureInfo.InvariantCulture);
        Find<TimeInputBox>(root, "TransferTime").Text = "00:00:00";
        await Wait(() => TransferEditing is { HasSavedDateChanged: true, IsMidnight: true } && Find<Button>(root, "TransferSave").IsEnabled);
        await InvokeAsync(() => Find<Button>(root, "TransferSave"));
        await Wait(() => DialogInputReady(EditorDialog(root, "TransferConfirmationDialog")));
        var confirmation = Find<ContentDialog>(root, "TransferConfirmationDialog").Content.ToString()!;
        Check(confirmation.Contains("00:00:00") && confirmation.Contains("日付"), "更新・日付変更・0時の警告は同じ確認ダイアログへ統合");
        await ConfirmTransfer(root, ContentDialogResult.None);
        Check(server.Writes.Count == 1 && Find<TextBox>(root, "TransferAmount").Text == "2,000", "更新確認の取消は入力と既存振替を保持");
        await InvokeAsync(() => Find<Button>(root, "TransferSave"));
        await ConfirmTransfer(root, ContentDialogResult.Primary);
        await Wait(() => TransferEditing is null);
        Check(server.Rows[saved.TransferId].Amount == 2000 && server.Writes[^1].Method == HttpMethod.Put, "確認した更新は既存IDのPUTで一覧へ戻る");
        await Wait(() => editorWindow.ReceiptHomeReady);
        await editorWindow.OpenTransferEditorAsync(saved.TransferId);
        await Wait(() => TransferEditing is not null);
        var reuse = TransferView.ViewModel!.ReuseCommand;
        await InvokeAsync(() => Find<Button>(root, "TransferReuse"));
        await ConfirmTransfer(root, ContentDialogResult.Primary);
        await (reuse.ExecutionTask ?? throw new InvalidOperationException("流用登録が開始されませんでした。"));
        Check(TransferEditing is null && server.Rows.Count == 2 && server.Rows[saved.TransferId].Amount == 2000 &&
            server.Writes[^1].Method == HttpMethod.Post, "無変更の流用登録も現在値で別POSTを送り元振替は変更しない");

        var homePage = Find<Monetail.WinUI.Views.Workspace.RecordHomePage>(root, "HomePage");
        var home = homePage.ViewModel!;
        // 書込後の一覧更新とは別に、新PageのLoadedが初回Resumeを予約する。旧GETの人工中断より先に完了させる。
        await Wait(() => homePage.IsLoaded && TransferRuntime("homeResume") is null &&
            home.Receipts is { HasLoaded: true, IsLoading: false, Failure: null } &&
            home.Transfers is { HasLoaded: true, IsLoading: false, Failure: null });

        var receiptReads = new ConcurrentQueue<Uri>();
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ownerId = masters.Mine.ToString("D");
        var month = home.Search.Receipts.Query().Month;
        string State() => $"GET=[{string.Join("; ", receiptReads.Select(u => u.Query))}]; owner={home.Search.Receipts.OwnerPersonId}; " +
            $"receipts(loading={home.Receipts.IsLoading},loaded={home.Receipts.HasLoaded}); " +
            $"transfers(loading={home.Transfers.IsLoading},loaded={home.Transfers.HasLoaded}); cancelled={cancelled.Task.IsCompleted}; " +
            $"editor={TransferEditing is not null}; homeLoaded={homePage.IsLoaded}";
        async Task Observe(Func<bool> condition, string stage)
        {
            try { await Wait(condition); }
            catch (OperationCanceledException error) { throw new InvalidOperationException($"{stage}: {State()}", error); }
        }
        fixture.ReceiptsHandler = async (request, token) =>
        {
            receiptReads.Enqueue(request.RequestUri!);
            if (receiptReads.Count == 1)
            {
                try { await Task.Delay(Timeout.Infinite, token); }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { cancelled.SetResult(); throw; }
            }
            return PaymentServer.Json(new ReceiptListInfo([], null));
        };
        var owner = Find<ComboBox>(root, "ReceiptOwner");
        owner.SelectedItem = owner.Items.Cast<RecordFilterChoice>().Single(choice => choice.Id == masters.Mine);
        await Observe(() => !receiptReads.IsEmpty, "支払者変更後のレシートGETが未到達");
        var applied = home.SetOwnerCommand.ExecutionTask ?? throw new InvalidOperationException($"支払者の変更が未開始: {State()}");
        var firstQuery = TransferQueryValues(receiptReads.First());
        if (receiptReads.Count != 1 || firstQuery.GetValueOrDefault("month") != month ||
            firstQuery.GetValueOrDefault("ownerPersonId") != ownerId || firstQuery.ContainsKey("cursor") ||
            home.Search.Receipts.OwnerPersonId != masters.Mine || !home.Receipts.IsLoading || applied.IsCompleted || cancelled.Task.IsCompleted)
            throw new InvalidOperationException($"中断対象が選択した支払者の読込中の先頭GETではありません: {State()}");
        // 認証通信は直列。通信側が旧GETの取消を受け、同じ変更で起動した振替一覧も読み終えてから編集する。
        home.Receipts.Suspend();
        await Observe(() => cancelled.Task.IsCompleted && applied.IsCompleted, "旧レシートGETの取消・支払者変更の完了待ち");
        await applied;
        if (receiptReads.Count != 1 || home.Search.Receipts.OwnerPersonId != masters.Mine || home.Receipts.IsLoading ||
            home.Transfers is not { HasLoaded: true, IsLoading: false, Failure: null })
            throw new InvalidOperationException($"振替編集に入る前の検索状態が不一致: {State()}");
        await editorWindow.OpenTransferEditorAsync(saved.TransferId);
        await Observe(() => TransferEditing is not null, "削除対象の振替編集を開けません");
        var delete = TransferView.ViewModel!.DeleteCommand;
        var context = TransferView.ViewModel!.Context!;
        var people = masters.People();
        fixture.PeopleHandler = (_, _) => Task.FromResult(PaymentServer.Json(people with
        {
            People = people.People.Select(person => person.PersonId == masters.Mine
                ? person with { ValidTo = home.Search.Receipts.Month.AddDays(-1) } : person).ToArray()
        }));
        await context.Api.ListPeopleAsync(context.LedgerId);
        await Observe(() => home.Search.Receipts.OwnerPersonId is null, "マスタ更新で対象外の支払者が未解除");
        Check(receiptReads.Count == 1 && !home.Receipts.IsLoading,
            $"振替編集中のマスタ更新は対象外の支払者だけ解除し、非表示のレシートを再取得しない: {State()}");
        await InvokeAsync(() => Find<Button>(root, "TransferDelete"));
        await ConfirmTransfer(root, ContentDialogResult.None);
        Check(server.Rows.Count == 2, "振替削除の取消はAPIを呼ばない");
        await InvokeAsync(() => Find<Button>(root, "TransferDelete"));
        await ConfirmTransfer(root, ContentDialogResult.Primary);
        await (delete.ExecutionTask ?? throw new InvalidOperationException("振替削除が開始されませんでした。"));
        var returnedPage = Find<Monetail.WinUI.Views.Workspace.RecordHomePage>(root, "HomePage");
        await Observe(() => returnedPage.IsLoaded && TransferRuntime("homeResume") is null &&
            home.Receipts is { HasLoaded: true, IsLoading: false, Failure: null } &&
            home.Transfers is { HasLoaded: true, IsLoading: false, Failure: null }, "削除後の一覧再取得が未完了");
        Check(TransferEditing is null && !server.Rows.ContainsKey(saved.TransferId) && Find<ListView>(root, "TransferList").SelectedItem is null &&
            server.Writes[^1].Method == HttpMethod.Delete, "削除成功後は一覧から除外して選択を解除する");
        var reads = receiptReads.Select(TransferQueryValues).ToArray();
        Check(reads.Length == 2 && reads[0].GetValueOrDefault("ownerPersonId") == ownerId &&
            reads[1].GetValueOrDefault("month") == month && !reads[1].ContainsKey("ownerPersonId") && !reads[1].ContainsKey("cursor"),
            $"振替削除後のレシートGETは新条件の先頭1回だけで、中断した旧条件を送らない: {State()}");
    }
}
