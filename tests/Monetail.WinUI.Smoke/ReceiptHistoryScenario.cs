using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System.Runtime.CompilerServices;
using Monetail.Windows.Client.Transport;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    // AutoSuggestBox.Text のプログラム設定ではなく、テンプレートの実入力欄を操作する。
    private static TextBox ReceiptHistoryInput(FrameworkElement root, string name)
    {
        var box = Find<AutoSuggestBox>(root, name);
        box.ApplyTemplate();
        return All(box).OfType<TextBox>().First();
    }

    private async Task EnterReceiptHistoryText(FrameworkElement root, string field, string text)
    {
        var box = Find<AutoSuggestBox>(root, field);
        var input = ReceiptHistoryInput(root, field);
        string? ModelText() => field switch
        {
            "ReceiptShopName" => ReceiptEditing?.Header.ShopName,
            "ReceiptShopLocation" => ReceiptEditing?.Header.ShopLocation ?? "",
            "ReceiptItemName" => ReceiptView.ViewModel?.DetailInput?.Values.Name,
            _ => throw new ArgumentOutOfRangeException(nameof(field))
        };
        AutoSuggestionBoxTextChangeReason? lastReason = null;
        var userEvents = 0;
        void Observe(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
        {
            lastReason = args.Reason;
            if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput && args.CheckCurrent()) userEvents++;
        }
        box.TextChanged += Observe;
        try
        {
            if (text.Length == 0)
            {
                await FocusTransferControl(input);
                input.SelectAll();
                await PressReceiptKey(0x2E);
            }
            else
            {
                await PasteSavedInput(input, text, text);
            }
            await Wait(() => input.Text == text && box.Text == text && ModelText() == text);
        }
        catch (OperationCanceledException error)
        {
            throw new InvalidOperationException($"レシート実入力が未反映: field={field}; innerMatches={input.Text == text}; " +
                $"boxMatches={box.Text == text}; modelMatches={ModelText() == text}; readOnly={input.IsReadOnly}; " +
                $"reason={lastReason}; userEvents={userEvents}; hasDialog={ReceiptView.HasDialog}", error);
        }
        finally { box.TextChanged -= Observe; }
    }

    private static async Task WaitForHistory(Func<bool> ready, [CallerArgumentExpression(nameof(ready))] string? phase = null)
    {
        try { await Wait(ready); }
        catch (OperationCanceledException error) { throw new InvalidOperationException($"レシート履歴の操作待機: {phase}", error); }
    }

    private static ListViewBase? ReceiptCandidates(FrameworkElement root, string value) =>
        VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot)
            .Where(p => p.IsOpen && p.Child is not null)
            .SelectMany(p => All(p.Child).OfType<ListViewBase>()).FirstOrDefault(list => list.Items.Contains(value));

    // WinUIのPopupは別HWNDにも置かれる。標準UIAクライアントで物理画面上の候補を同定する。
    // アプリ自身のUIスレッドでデスクトップUIAを呼び出さない。
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint WindowFromPoint(ReceiptScreenPoint point);

    private static async Task<(int X, int Y, string Hit)> ReceiptCandidateScreenPointAsync(string value, ReceiptScreenPoint rootPoint)
    {
        const string script = """
            $ErrorActionPreference = 'Stop'
            Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, WindowsBase
            $pidCondition = [System.Windows.Automation.PropertyCondition]::new(
                [System.Windows.Automation.AutomationElement]::ProcessIdProperty, [int]$env:MONETAIL_SMOKE_PID)
            $nameCondition = [System.Windows.Automation.PropertyCondition]::new(
                [System.Windows.Automation.AutomationElement]::NameProperty, $env:MONETAIL_SMOKE_VALUE)
            $roots = [System.Windows.Automation.AutomationElement]::RootElement.FindAll(
                [System.Windows.Automation.TreeScope]::Children, $pidCondition)
            $point = [System.Windows.Point]::new([int]$env:MONETAIL_SMOKE_X, [int]$env:MONETAIL_SMOKE_Y)
            $source = 'xaml'
            $matches = @()
            foreach ($root in $roots) {
                foreach ($item in $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $nameCondition)) {
                    $cur = $item.Current
                    $matches += "$($cur.ControlType.ProgrammaticName):off=$($cur.IsOffscreen):bounds=$($cur.BoundingRectangle)"
                    if ($cur.IsOffscreen) { continue }
                    $candidate = [System.Windows.Point]::new(0, 0)
                    if ($item.TryGetClickablePoint([ref]$candidate)) {
                        $point = $candidate
                        $source = 'UIA'
                        break
                    }
                }
                if ($source -eq 'UIA') { break }
            }
            $point = [System.Windows.Point]::new([Math]::Round($point.X), [Math]::Round($point.Y))
            $hit = [System.Windows.Automation.AutomationElement]::FromPoint($point)
            $cur = $hit.Current
            Write-Output ("{0} {1}" -f [int]$point.X, [int]$point.Y)
            Write-Output "source=$source roots=$($roots.Count) matches=[$($matches -join ';')] hit=$($cur.ControlType.ProgrammaticName):$($cur.AutomationId) pid=$($cur.ProcessId) hwnd=$($cur.NativeWindowHandle) bounds=$($cur.BoundingRectangle)"
            """;
        var start = new System.Diagnostics.ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-NonInteractive");
        start.ArgumentList.Add("-EncodedCommand");
        start.ArgumentList.Add(Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script)));
        start.Environment["MONETAIL_SMOKE_PID"] = Environment.ProcessId.ToString();
        start.Environment["MONETAIL_SMOKE_VALUE"] = value;
        start.Environment["MONETAIL_SMOKE_X"] = rootPoint.X.ToString();
        start.Environment["MONETAIL_SMOKE_Y"] = rootPoint.Y.ToString();
        using var probe = System.Diagnostics.Process.Start(start)!;
        var output = probe.StandardOutput.ReadToEndAsync();
        var failure = probe.StandardError.ReadToEndAsync();
        await probe.WaitForExitAsync();
        if (probe.ExitCode != 0)
            throw new InvalidOperationException("候補行の実座標を取得できません: " + await failure);
        var result = (await output).Trim().Split('\n');
        var coordinates = result[0].Trim().Split(' ');
        return (int.Parse(coordinates[0]), int.Parse(coordinates[1]), result[^1].Trim());
    }

    private async Task ClickReceiptCandidate(FrameworkElement root, string value)
    {
        // 表示済みPopupの前景・フォーカスを変えない。
        await WaitForHistory(() => ReceiptCandidates(root, value)?.ContainerFromItem(value) is ListViewItem { IsLoaded: true, ActualHeight: > 0 });
        var row = (ListViewItem)ReceiptCandidates(root, value)!.ContainerFromItem(value);
        var box = Find<AutoSuggestBox>(root, "ReceiptShopLocation");
        var hovered = false;
        var pressed = false;
        var submitted = false;
        void Moved(object _, PointerRoutedEventArgs __) => hovered = true;
        void Pressed(object _, PointerRoutedEventArgs __) => pressed = true;
        void Submitted(AutoSuggestBox _, AutoSuggestBoxQuerySubmittedEventArgs args) => submitted |= Equals(args.ChosenSuggestion, value);
        row.AddHandler(UIElement.PointerMovedEvent, (PointerEventHandler)Moved, true);
        row.AddHandler(UIElement.PointerPressedEvent, (PointerEventHandler)Pressed, true);
        box.QuerySubmitted += Submitted;
        try
        {
            var handle = WinRT.Interop.WindowNative.GetWindowHandle(window!);
            var scale = root.XamlRoot.RasterizationScale;
            var center = row.TransformToVisual(root.XamlRoot.Content).TransformPoint(new(row.ActualWidth / 2, row.ActualHeight / 2));
            var rootPoint = new ReceiptScreenPoint { X = (int)Math.Round(center.X * scale), Y = (int)Math.Round(center.Y * scale) };
            if (!ClientToScreen(handle, ref rootPoint)) throw new System.ComponentModel.Win32Exception();
            var point = await ReceiptCandidateScreenPointAsync(value, rootPoint);
            var area = DisplayArea.GetFromWindowId(window!.AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
            var actualHandle = WindowFromPoint(new ReceiptScreenPoint { X = point.X, Y = point.Y });
            var geometry = $"scale={scale} root={root.XamlRoot.Size} rowCenter={center} xamlScreen={rootPoint.X},{rootPoint.Y} " +
                $"aim={point.X},{point.Y} work={area.X},{area.Y},{area.Width},{area.Height} hwnd={handle} foreground={GetForegroundWindow()} hitHwnd={actualHandle} {point.Hit}";
            TraceInvocation($"history click: sameXamlPoint={point.X == rootPoint.X && point.Y == rootPoint.Y} {geometry}");
            MoveTransferMouse(point.X, point.Y);
            // UIAの公開する子ツリーと実入力のルートは同一とは限らない。候補行への実移動をクリックの前提にする。
            try { await WaitForHistory(() => hovered); }
            catch (InvalidOperationException error) { throw new InvalidOperationException($"Candidate pointer did not reach row: {geometry}", error); }
            SendTransferMouse(0x0002);
            SendTransferMouse(0x0004);
            try { await WaitForHistory(() => pressed && submitted); }
            catch (InvalidOperationException error)
            {
                throw new InvalidOperationException($"候補クリック: 押下={pressed}; popup={box.IsSuggestionListOpen}; 座標={point.X},{point.Y}; 倍率={root.XamlRoot.RasterizationScale}", error);
            }
        }
        finally
        {
            box.QuerySubmitted -= Submitted;
            row.RemoveHandler(UIElement.PointerMovedEvent, (PointerEventHandler)Moved);
            row.RemoveHandler(UIElement.PointerPressedEvent, (PointerEventHandler)Pressed);
        }
    }

    private async Task CheckReceiptHistoryInput()
    {
        using var fixture = new SyntheticConnection(saved: true) { HasPreviousLedger = true };
        var server = new ReceiptRecoveryServer(fixture);
        const string shopValue = "商店Ａ", locationValue = "中央通り", itemValue = "商品一号";
        var searches = new List<Dictionary<string, string>>();
        var fills = new List<string>();
        fixture.ReceiptHistoryHandler = (request, _) =>
        {
            var query = TransferQueryValues(request.RequestUri!);
            if (request.RequestUri!.AbsolutePath.EndsWith("/autofill", StringComparison.Ordinal))
            {
                fills.Add(query["shopName"]);
                return Task.FromResult(PaymentServer.Json(new ReceiptAutofillInfo(null, null, null, null)));
            }
            searches.Add(query);
            var value = query["kind"] switch { "shopName" => shopValue, "shopLocation" => locationValue, "itemName" => itemValue, _ => throw new InvalidOperationException() };
            return Task.FromResult(PaymentServer.Json(new ReceiptSuggestionsInfo(
                value.Contains(query.GetValueOrDefault("q") ?? "", StringComparison.Ordinal) ? [value] : [], false)));
        };
        var root = await OpenSyntheticWindow(fixture);
        var active = window!;
        var area = DisplayArea.GetFromWindowId(active.AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        active.AppWindow.MoveAndResize(new(area.X, area.Y, Math.Min(1000, area.Width), Math.Min(760, area.Height)));
        await WaitForHistory(() => active.AppWindow.Position.X == area.X && active.AppWindow.Position.Y == area.Y);
        await ActivateReceiptInputWindowAsync();
        await StartSyntheticAsync();
        await InvokeAsync(() => Find<Button>(root, "NewReceiptButton"));
        await WaitForHistory(() => ReceiptEditing is not null && Find<AutoSuggestBox>(root, "ReceiptShopName").IsLoaded);
        var editor = ReceiptEditing!;
        var shop = Find<AutoSuggestBox>(root, "ReceiptShopName");
        var location = Find<AutoSuggestBox>(root, "ReceiptShopLocation");
        var item = Find<AutoSuggestBox>(root, "ReceiptItemName");
        bool Focused(TextBox input) => ReferenceEquals(FocusManager.GetFocusedElement(root.XamlRoot), input);
        bool LastQuery(string kind, string input) => searches.LastOrDefault() is { } q &&
            q["kind"] == kind && (q.GetValueOrDefault("q") ?? "") == input;
        async Task PreviewCandidate(AutoSuggestBox box, TextBox input, string value)
        {
            await WaitForHistory(() => Focused(input) && box.IsSuggestionListOpen &&
                ReceiptCandidates(root, value)?.ContainerFromItem(value) is ListViewItem { IsLoaded: true, ActualHeight: > 0 });
            SendReceiptKey(0x28); // 開いたPopupを再Activateせず、実際に表示された候補へ↓を1回だけ送る。
            try { await WaitForHistory(() => Equals(ReceiptCandidates(root, value)?.SelectedItem, value)); }
            catch (InvalidOperationException error)
            {
                throw new InvalidOperationException($"候補の↓選択: field={box.Name}; focus={Focused(input)}; open={box.IsSuggestionListOpen}; " +
                    $"items={ReceiptCandidates(root, value)?.Items.Count}; reads={searches.Count}; selected={ReceiptCandidates(root, value)?.SelectedIndex}", error);
            }
        }
        var shopInput = ReceiptHistoryInput(root, shop.Name);
        var locationInput = ReceiptHistoryInput(root, location.Name);
        location.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false, VerticalAlignmentRatio = 0.4 });
        var scroller = Find<ScrollViewer>(root, "ReceiptInputScroller");
        await WaitForHistory(() => location.TransformToVisual(scroller).TransformPoint(new(0, 0)).Y >= 0 &&
            location.TransformToVisual(scroller).TransformPoint(new(0, location.ActualHeight)).Y <= scroller.ActualHeight);
        await FocusTransferControl(locationInput);
        await FocusTransferControl(shopInput);
        await WaitForHistory(() => shop.IsSuggestionListOpen && LastQuery("shopName", ""));
        Check(!shop.UpdateTextOnSelect && !location.UpdateTextOnSelect && !item.UpdateTextOnSelect &&
            searches.All(q => q["kind"] == "shopName") && !editor.NeedsLeaveConfirmation && fills.Count == 0,
            "店名未確定の所在地は検索せず、空欄フォーカスの店名候補だけでは変更・補完しない");

        await PasteSavedInput(shopInput, "商\r\n店", "商店");
        await WaitForHistory(() => shop.IsSuggestionListOpen && LastQuery("shopName", "商店"));
        var reads = searches.Count;
        await PreviewCandidate(shop, shopInput, shopValue);
        Check(shop.Text == "商店" && editor.Header.ShopName == "商店" && searches.Count == reads && fills.Count == 0,
            "候補の矢印は元の入力・業務値を変えず再検索・補完もしない");
        SendReceiptKey(0x1B);
        await WaitForHistory(() => !shop.IsSuggestionListOpen);
        Check(Focused(shopInput) && shop.Text == "商店" && fills.Count == 0, "Escは候補だけ閉じる");
        await FocusTransferControl(locationInput);
        await WaitForHistory(() => fills.SequenceEqual(["商店"]));
        await FocusTransferControl(shopInput);
        await WaitForHistory(() => shop.IsSuggestionListOpen);
        await PreviewCandidate(shop, shopInput, shopValue);
        SendReceiptKey(0x09);
        await WaitForHistory(() => Focused(locationInput) && !shop.IsSuggestionListOpen);
        Check(shop.Text == "商店" && editor.Header.ShopName == "商店" && fills.Count == 1,
            "選択中のTabでは候補を採用せず、同一店の成功済み補完も繰り返さない");
        await FocusTransferControl(shopInput);
        await WaitForHistory(() => shop.IsSuggestionListOpen);
        await PreviewCandidate(shop, shopInput, shopValue);
        SendReceiptKey(0x0D);
        await WaitForHistory(() => !shop.IsSuggestionListOpen && editor.Header.ShopName == shopValue && fills.Count == 2);
        Check(Focused(shopInput) && fills[^1] == shopValue, "Enterの候補確定は元表記で1回だけ補完し、店名に留まる");
        SendReceiptKey(0x0D);
        await WaitForHistory(() => Focused(locationInput) && location.IsSuggestionListOpen);
        Check(LastQuery("shopLocation", "") && searches[^1]["shopName"] == shopValue && fills.Count == 2,
            "確定後の次のEnterで所在地へ移り、確定店名だけを条件に検索");
        Find<ComboBox>(root, "ReceiptCategoryChoice").SelectedIndex = 0;
        await InvokeAsync(() => Find<Button>(root, "ReceiptCategoryAdd"));
        await WaitForHistory(() => editor.Groups.Count == 1);
        var itemInput = ReceiptHistoryInput(root, item.Name);
        await FocusTransferControl(itemInput);
        await WaitForHistory(() => item.IsSuggestionListOpen && LastQuery("itemName", ""));
        Check(searches[^1]["shopName"] == shopValue && Guid.Parse(searches[^1]["categoryId"]) == editor.SelectedGroup!.CategoryId,
            "品名の履歴は確定店名と選択中の科目で絞る");
        await PreviewCandidate(item, itemInput, itemValue);
        SendReceiptKey(0x0D);
        await WaitForHistory(() => !item.IsSuggestionListOpen && editor.Draft!.Name == itemValue);
        Check(Focused(itemInput) && editor.SelectedGroup!.Details.Count == 0 && server.Writes == 0 && fills.Count == 2,
            "品名の候補確定は未反映フォームだけ変え、明細追加・補完・レシート保存をしない");
        SendReceiptKey(0x0D);
        await WaitForHistory(() => Focused(Find<TextBox>(root, "ReceiptItemPrice")));

        // モデルや外側AutoSuggestBoxの遅延TextChangedを待たずに連続入力する。
        await FocusTransferControl(shopInput);
        shopInput.SelectAll();
        var delivered = false;
        void Observed(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs _) => delivered |= sender.Text == "7";
        shop.TextChanged += Observed;
        try
        {
            SendReceiptKey(0x20);
            SendReceiptKey(0x37);
            SendReceiptKey(0x20);
            SendReceiptKey(0x09);
            await WaitForHistory(() => Focused(locationInput) && delivered && editor.Header.ShopName == "7" && fills.Contains("7") &&
                searches.Any(q => q["kind"] == "shopLocation" && q.GetValueOrDefault("shopName") == "7"));
            Check(fills.Count(s => s == "7") == 1 && !ReceiptView.ViewModel!.HasUnconfirmedShop &&
                !searches.Any(q => q["kind"] == "shopName" && q.GetValueOrDefault("q")?.Trim() == "7"),
                "前後空白付きの入力直後のTabで店名を正規化し、一度だけ確定・補完。遅着通知で未確定に戻らず、離れた店名の候補も検索しない");
        }
        finally { shop.TextChanged -= Observed; }

        await WaitForHistory(() => Focused(locationInput) && location.IsSuggestionListOpen && LastQuery("shopLocation", ""));
        var beforeClick = searches.Count;
        var fillsBeforeClick = fills.Count;
        var clickTextDelivered = false;
        void ObservedClickText(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args) =>
            clickTextDelivered |= args.CheckCurrent() && sender.Text == locationValue;
        location.TextChanged += ObservedClickText;
        try
        {
            await ClickReceiptCandidate(root, locationValue);
            await WaitForHistory(() => clickTextDelivered && editor.Header.ShopLocation == locationValue);
            var focus = FocusManager.GetFocusedElement(root.XamlRoot) as FrameworkElement;
            var state = $"focus={focus?.GetType().Name}/{focus?.Name} open={location.IsSuggestionListOpen} reads={beforeClick}->{searches.Count} " +
                $"fills={fillsBeforeClick}->{fills.Count} extraKinds={string.Join(",", searches.Skip(beforeClick).Select(q => q["kind"]))}";
            Check(Focused(locationInput), "所在地を実クリックで採用すると同じ欄に留まる: " + state);
            Check(!location.IsSuggestionListOpen, "標準の遅延通知後も候補は開かない: " + state);
            Check(searches.Count == beforeClick, "候補採用だけでは再検索しない: " + state);
            Check(fills.Count == fillsBeforeClick, "所在地の確定で店名を再補完しない: " + state);
        }
        finally { location.TextChanged -= ObservedClickText; }
        SendReceiptKey(0x0D);
        await WaitForHistory(() => Find<ComboBox>(root, "ReceiptEditorPayment").FocusState != FocusState.Unfocused);
        Check(!location.IsSuggestionListOpen && searches.Count == beforeClick && fills.Count == fillsBeforeClick,
            "候補クリック後の次のEnterは欄を進むだけで、同じ所在地の再検索・店名の再補完を送らない");
    }
}
