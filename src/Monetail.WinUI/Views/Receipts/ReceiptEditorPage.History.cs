using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Monetail.Domain.Text;
using Monetail.Windows.Client.Ledgers;
using Monetail.WinUI.Input;
using Windows.System;

namespace Monetail.WinUI.Views.Receipts;

public sealed partial class ReceiptEditorPage
{
    private CancellationTokenSource? historySearch;
    private AutoSuggestBox? searchingBox, compositionBox, editedHistory, focusedHistory;
    private AutoSuggestBox[] HistoryBoxes => [ReceiptShopName, ReceiptShopLocation, ReceiptItemName];

    private void InitializeHistoryInputs()
    {
        foreach (var box in HistoryBoxes)
        {
            box.QuerySubmitted += HistorySubmitted;
            box.PreviewKeyDown += HistoryKeyDown;
            box.GotFocus += HistoryGotFocus;
            box.LostFocus += HistoryLostFocus;
            box.Loaded += ObserveHistoryTextBox;
        }
    }

    private static TextBox? HistoryTextBox(AutoSuggestBox box) => Visuals(box).OfType<TextBox>().FirstOrDefault();

    private static string HistoryText(AutoSuggestBox box) => HistoryTextBox(box)?.Text ?? box.Text;

    private void ObserveHistoryTextBox(object sender, RoutedEventArgs args)
    {
        var box = (AutoSuggestBox)sender;
        if (HistoryTextBox(box) is not { } input)
            return;
        box.Loaded -= ObserveHistoryTextBox;
        if (input.IsReadOnly != ReadOnly)
            input.IsReadOnly = ReadOnly;
        receiptEditorKeyboard.ObserveInput(input);
        SingleLineTextPaste.Attach(input);
        // 外側AutoSuggestBoxの遅延通知を待たず、標準の編集欄とモデルの差を反映する。
        input.TextChanged += (_, _) =>
        {
            if (SyncChangedHistoryInput(box) && CanReadHistory(box))
                _ = SearchHistoryAsync(box, debounce: true);
        };
        input.TextCompositionStarted += (_, _) =>
        {
            DismissHistory(box);
            compositionBox = box;
        };
        input.TextCompositionEnded += (_, _) => QueueAfterComposition(box);
        box.AddHandler(KeyUpEvent, new KeyEventHandler((_, _) => QueueAfterComposition(box)), true);
    }

    private void QueueAfterComposition(AutoSuggestBox box)
    {
        if (compositionBox != box)
            return;
        // IMEの確定Enterは共通キーボードがKeyUpまで保持する。
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (compositionBox == box && !receiptEditorKeyboard.IsComposing)
            {
                compositionBox = null;
                if (CanReadHistory(box))
                    _ = SearchHistoryAsync(box, debounce: true);
            }
        });
    }

    private void UpdateHistoryReadOnly(bool readOnly)
    {
        if (readOnly)
            CloseHistoryInputs();
        // 退避中は入力を受け付けない。ネイティブの編集中状態の変更は再表示後に行う。
        if (ViewModel?.AwaitingLogin == true)
            return;
        foreach (var box in HistoryBoxes)
            if (HistoryTextBox(box) is { } input && input.IsReadOnly != readOnly)
                input.IsReadOnly = readOnly;
    }

    private void CloseHistoryInputs()
    {
        editedHistory = focusedHistory = null;
        foreach (var box in HistoryBoxes)
        {
            DismissHistory(box);
            SetHistoryError(box, null);
        }
    }

    private void DismissHistory(AutoSuggestBox box)
    {
        if (box == searchingBox)
        {
            historySearch?.Cancel();
            historySearch = null;
            searchingBox = null;
        }
        if (compositionBox == box)
            compositionBox = null;
        box.IsSuggestionListOpen = false;
        box.ItemsSource = null;
    }

    private ReceiptSuggestionKind HistoryKind(AutoSuggestBox box) => box == ReceiptShopName ? ReceiptSuggestionKind.ShopName :
        box == ReceiptShopLocation ? ReceiptSuggestionKind.ShopLocation : ReceiptSuggestionKind.ItemName;

    private Visibility ShowHistoryError(string? value) => Show(!string.IsNullOrEmpty(value));

    private void RefreshHistoryErrors()
    {
        foreach (var box in HistoryBoxes)
            SetHistoryError(box, ViewModel?.HistoryError(HistoryKind(box)));
    }

    private void SetHistoryError(AutoSuggestBox box, string? error)
    {
        var notice = box == ReceiptShopName ? ReceiptShopNameHistoryError :
            box == ReceiptShopLocation ? ReceiptShopLocationHistoryError : ReceiptItemNameHistoryError;
        notice.Text = error ?? "";
        notice.Visibility = ShowHistoryError(error);
    }

    private bool CanEditHistory => savingShop is null && !ReadOnly && !rendering && !restoringReceiptFocus && !HasDialog && !leaving;

    private bool CanReadHistory(AutoSuggestBox box) =>
        CanEditHistory && box.IsEnabled && !receiptEditorKeyboard.IsComposing && HasHistoryFocus(box);

    private bool HasHistoryFocus(AutoSuggestBox box)
    {
        if (XamlRoot is null)
            return false;
        for (var element = FocusManager.GetFocusedElement(XamlRoot) as DependencyObject; element is not null; element = VisualTreeHelper.GetParent(element))
            if (ReferenceEquals(element, box))
                return true;
        return false;
    }

    private void HistoryGotFocus(object sender, RoutedEventArgs args)
    {
        var box = (AutoSuggestBox)sender;
        // Popupを閉じたWinUIが同じ欄にフォーカスを戻しても、新規入場ではない。
        if (focusedHistory != box && CanReadHistory(box))
        {
            focusedHistory = box;
            _ = SearchHistoryAsync(box, debounce: false);
        }
    }

    private bool SyncChangedHistoryInput(AutoSuggestBox box)
    {
        if (!CanEditHistory || ViewModel is not { } model)
            return false;
        var stored = box == ReceiptShopName ? model.Editor.Header.ShopName :
            box == ReceiptShopLocation ? model.Editor.Header.ShopLocation : model.DetailInput?.Values.Name;
        if (HistoryText(box) == (stored ?? ""))
            return false;
        SyncHistoryInput(box);
        return true;
    }

    private void SyncHistoryInput(AutoSuggestBox box)
    {
        if (box == ReceiptItemName)
            SyncReceiptDetailInput();
        else
            SynchronizeParent();
    }

    private async Task SearchHistoryAsync(AutoSuggestBox box, bool debounce)
    {
        if (ViewModel is not { } model)
            return;
        if (searchingBox is { } previous && previous != box)
            DismissHistory(previous);
        DismissHistory(box);
        var text = HistoryText(box);
        var kind = HistoryKind(box);
        using var request = new CancellationTokenSource();
        searchingBox = box;
        historySearch = request;
        bool Current() => !request.IsCancellationRequested && ReferenceEquals(model, ViewModel) && HistoryText(box) == text && CanReadHistory(box);
        try
        {
            if (debounce)
                await Task.Delay(250, request.Token);
            else
                // 標準GotFocusの処理中に即時401が返っても、同じスタックから画面を切り替えない。
                await Task.Yield();
            if (!Current())
                return;
            var items = await model.SearchHistoryAsync(kind, text, request.Token);
            if (!Current())
                return;
            SetHistoryError(box, model.HistoryError(kind));
            if (items.Count != 0)
            {
                box.ItemsSource = items;
                box.IsSuggestionListOpen = true;
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(request, historySearch))
            {
                historySearch = null;
                searchingBox = null;
            }
        }
    }

    private void HistoryLostFocus(object sender, RoutedEventArgs args)
    {
        var box = (AutoSuggestBox)sender;
        if (HasHistoryFocus(box))
            return;
        if (focusedHistory == box)
            focusedHistory = null;
        DismissHistory(box);
        SyncChangedHistoryInput(box);
        // 店名の未確定状態は候補一覧より長く生き、同一本人の認証・権限確認から復帰しても残る。
        var unconfirmed = box == ReceiptShopName ? ViewModel?.HasUnconfirmedShop == true : editedHistory == box;
        if (unconfirmed && CanEditHistory)
            ConfirmHistoryInput(box, HistoryText(box), explicitConfirmation: false);
    }

    private void HistorySubmitted(AutoSuggestBox box, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        if (!CanEditHistory || receiptEditorKeyboard.IsComposing)
            return;
        var selected = args.ChosenSuggestion as string;
        if (selected is not null)
            focusedHistory = box;
        DismissHistory(box);
        if (selected is not null && box == ReceiptShopLocation)
            ViewModel!.MarkLocationManual();
        ConfirmHistoryInput(box, selected ?? HistoryText(box), explicitConfirmation: true);
        if (selected is null)
            MoveHistoryFocus(previous: false);
        else if (CanEditHistory && XamlRoot is not null && HistoryTextBox(box) is { } input &&
            !ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot), input))
        {
            focusedHistory = box;
            input.Focus(FocusState.Programmatic);
        }
    }

    private void ConfirmHistoryInput(AutoSuggestBox box, string text, bool explicitConfirmation)
    {
        if (SavedText.TryNormalize(text, required: box != ReceiptShopLocation, out var normalized))
            text = normalized ?? "";
        if (box.Text != text)
        {
            // 確定値を投影したときの入力通知で、次の候補検索を予約しない。
            rendering = true;
            try { box.Text = text; }
            finally { rendering = false; }
        }
        SyncHistoryInput(box);
        editedHistory = null;
        if (box == ReceiptShopName)
            _ = ViewModel!.ConfirmShopAsync(text, explicitConfirmation, CancellationToken.None);
    }

    private void HistoryKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (!CanEditHistory || receiptEditorKeyboard.IsComposing)
            return;
        var box = (AutoSuggestBox)sender;
        if (args.Key == VirtualKey.Escape && (box.IsSuggestionListOpen || searchingBox == box))
        {
            args.Handled = true;
            DismissHistory(box);
        }
        else if (args.Key == VirtualKey.Tab || args.Key == VirtualKey.Enter && ReceiptModifier(VirtualKey.Shift))
        {
            // 選択候補を確定せず、入力済みの自由文字列で標準のTab順に進む。
            args.Handled = true;
            DismissHistory(box);
            MoveHistoryFocus(ReceiptModifier(VirtualKey.Shift));
        }
        else if (args.Key == VirtualKey.Enter && (ReceiptModifier(VirtualKey.Control) || ReceiptModifier(VirtualKey.Menu)))
        {
            args.Handled = true;
            if (!box.IsSuggestionListOpen && ReceiptModifier(VirtualKey.Control))
            {
                SyncChangedHistoryInput(box);
                if (ViewModel?.CanSave == true)
                    _ = SaveReceiptAsync(false);
            }
        }
        // 通常のEnterと矢印は標準AutoSuggestBoxが処理する。選択移動ではTextを変更しない。
    }

    private void MoveHistoryFocus(bool previous) => FocusManager.TryMoveFocus(
        previous ? FocusNavigationDirection.Previous : FocusNavigationDirection.Next,
        new FindNextElementOptions { SearchRoot = XamlRoot.Content });
}
