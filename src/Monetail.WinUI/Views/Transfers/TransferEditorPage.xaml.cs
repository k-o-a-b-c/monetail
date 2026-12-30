using Monetail.Domain.Text;
using Monetail.Windows.Authentication;
using System.Globalization;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Monetail.WinUI.Input;
using Monetail.Windows.Client.Input;
using Monetail.Windows.Client.Transfers;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Transfers;
using Windows.System;
using Windows.UI.Core;
namespace Monetail.WinUI.Views.Transfers;

public sealed partial class TransferEditorPage : Page
{
    public TransferEditorViewModel? ViewModel
    {
        get; private set;
    }
    public event Func<Task>? ReturnRequested;
    public event Func<TransferWriteCompletion, Task<bool>>? Saved;
    protected override void OnNavigatedTo(NavigationEventArgs args)
    {
        base.OnNavigatedTo(args);
        ViewModel = (TransferEditorViewModel)args.Parameter;
        ViewModel.ActionRequested += ExecuteActionAsync;
        ViewModel.AutofillChanged += RefreshAutofill;
        ChangeModel();
        Loaded += InitialFocus;
        Populate();
    }
    private void InitialFocus(object sender, RoutedEventArgs args)
    {
        Loaded -= InitialFocus;
        FocusField("transactionAt");
    }
    protected override void OnNavigatedFrom(NavigationEventArgs args)
    {
        Release();
        base.OnNavigatedFrom(args);
    }
    public Func<DependencyObject?, bool>? IsCancellationTarget
    {
        get;
        set;
    }
    private TransferEditorState? transferEditor => ViewModel?.Editor;
    private bool TransferFrozen => ViewModel?.IsFrozen != false;
    private readonly FormKeyboard transferKeyboard;
    private bool transferRendering, transferRestoringRecoveryView;
    private sealed record EditPosition(Control? Focus, int SelectionStart, int SelectionLength, double ScrollOffset)
    {
        public bool Retained { get; set; }
    }
    private EditPosition? position;
    private string SuggestionError
    {
        set
        {
            if (ViewModel is { } model)
                model.SuggestionError = value;
        }
    }
    public TransferEditorPage()
    {
        InitializeComponent();
        transferKeyboard = new FormKeyboard(this, TransferSave,
            () => ViewModel?.SaveCommand.ExecuteAsync(null) ?? Task.CompletedTask, TransferDate, TransferTime, TransferAmount, TransferMemo);
        TransferName.Loaded += ObserveNameInput;
        SingleLineTextPaste.Attach(TransferMemo);
        suggestionCallback = TransferName.RegisterPropertyChangedCallback(AutoSuggestBox.IsSuggestionListOpenProperty, SuggestionsClosed);
        TransferDate.IsCancellationTarget = TransferTime.IsCancellationTarget = element =>
        {
            for (; element is not null; element = VisualTreeHelper.GetParent(element))
                if (ReferenceEquals(element, TransferBack) || IsCancellationTarget?.Invoke(element) == true)
                    return true;
            return false;
        };
    }
    private readonly long suggestionCallback;
    private TextBox? nameInput;
    private void ObserveNameInput(object sender, RoutedEventArgs args)
    {
        if (nameInput is not null || Descendant<TextBox>(TransferName) is not { } input)
            return;
        nameInput = input;
        transferKeyboard.ObserveInput(input);
        SingleLineTextPaste.Attach(input);
        input.TextCompositionStarted += NameCompositionStarted;
        input.TextCompositionEnded += NameCompositionEnded;
    }
    private void NameCompositionStarted(object sender, object args) => transferNameCompositionPending = true;
    private void NameCompositionEnded(object sender, object args) => DispatcherQueue.TryEnqueue(() =>
    {
        if (ViewModel is not null && !transferKeyboard.IsComposing && transferNameCompositionPending)
        {
            transferNameCompositionPending = false;
            _ = SearchTransferNamesAsync(true);
        }
    });
    private void SuggestionsClosed(DependencyObject sender, DependencyProperty property)
    {
        if (TransferName.IsSuggestionListOpen || transferClosingSuggestions || transferRendering || transferEditor is null)
            return;
        transferSuggestionsSuppressed = true;
        CancelTransferSuggestions();
    }
    private static T? Descendant<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T found)
            return found;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (Descendant<T>(VisualTreeHelper.GetChild(root, i)) is { } item)
                return item;
        return null;
    }
    private void ChangeModel()
    {
        ResetTransferSuggestions();
        Bindings.Update();
    }
    private Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
    private Visibility Editable(bool frozen) => Show(!frozen);
    private Visibility HasText(string text) => Show(!string.IsNullOrEmpty(text));
    private InfoBarSeverity NoticeSeverity(TransferNoticeLevel level) => level switch
    {
        TransferNoticeLevel.Information => InfoBarSeverity.Informational,
        TransferNoticeLevel.Warning => InfoBarSeverity.Warning,
        _ => InfoBarSeverity.Error
    };
    private void Populate()
    {
        if (ViewModel is not { } model)
            return;
        var state = model.Editor;
        transferRendering = true;
        TransferDate.Text = state.Draft.UnresolvedDateText ?? DateTimeInput.FormatDate(state.Draft.TransactionDate);
        TransferTime.Text = state.Draft.UnresolvedTimeText ?? DateTimeInput.FormatTime(state.Draft.TransactionTime);
        TransferName.Text = state.Draft.Name;
        TransferAmount.Text = state.Draft.UnresolvedAmountText ?? state.Draft.Amount?.ToString("N0", CultureInfo.InvariantCulture) ?? "";
        TransferMemo.Text = state.Draft.Memo ?? "";
        model.NoticeOpen = false;
        transferRendering = false;
        RefreshChoices();
        RefreshPresentation();
    }
    private void SynchronizeInput(bool confirmDate = false, bool confirmTime = false)
    {
        if (!transferRendering && ViewModel is { } model)
            model.UpdateInput(TransferDate.Text, TransferTime.Text, TransferAmount.Text, TransferMemo.Text, confirmDate, confirmTime);
    }
    private void CompleteInput()
    {
        TransferDate.TryComplete(out _);
        TransferTime.TryComplete(out _);
        TransferDate.Description = TransferTime.Description = null;
        SynchronizeInput(confirmDate: true, confirmTime: true);
    }
    private void RefreshChoices()
    {
        if (ViewModel is not { } model || model.PaymentChoices() is not { } choices)
            return;
        transferRendering = true;
        void Fill(ComboBox combo, TransferPaymentChoice[] items, Guid? selected)
        {
            combo.ItemsSource = items;
            combo.SelectedItem = items.FirstOrDefault(p => p.Id == selected);
        }
        Fill(TransferFrom, choices.From, model.Editor.Draft.From.PaymentMethodId);
        Fill(TransferTo, choices.To, model.Editor.Draft.To.PaymentMethodId);
        transferRendering = false;
    }
    private void RefreshPresentation() => ViewModel?.Refresh();
    private void RefreshAutofill()
    {
        RefreshChoices();
        RefreshPresentation();
    }
    private void TransferTextChanged(object sender, TextChangedEventArgs args)
    {
        if (transferRendering)
            return;
        SynchronizeInput();
        if (ReferenceEquals(sender, TransferDate))
        {
            RefreshChoices();
        }
        RefreshPresentation();
    }
    private void TransferPaymentChanged(object sender, SelectionChangedEventArgs args)
    {
        if (transferRendering || TransferFrozen || transferEditor is not { } state ||
            (sender as ComboBox)?.SelectedItem is not TransferPaymentChoice { Id: var id, CanSelect: true })
            return;
        if (ReferenceEquals(sender, TransferFrom))
            state.SelectFrom(id);
        else
            state.SelectTo(id);
        // 旧不適合値は、その値を選択中のときだけ保持表示する。
        if (((ComboBox)sender).Items.OfType<TransferPaymentChoice>().Any(choice => !choice.CanSelect && choice.Id != id))
            RefreshChoices();
        RefreshPresentation();
        if (ReferenceEquals(sender, TransferFrom))
            _ = ViewModel!.ConfirmAutofillAsync(confirmName: false);
    }
    private void SetDialogOpen(bool open)
    {
        TransferDate.SuppressCompletion = TransferTime.SuppressCompletion = open;
        if (open)
        {
            CancelTransferSuggestions();
            RestoreTransferTypedName();
        }
    }
    private void CancelRequests()
    {
        CancelTransferSuggestions();
    }
    private void Suspend()
    {
        SetDialogOpen(true);
        transferNameHasFocus = false;
        transferSuggestions.Clear();
        TransferName.ItemsSource = null;
    }
    private void Discard()
    {
        SetDialogOpen(false);
        ResetTransferSuggestions();
        transferRendering = true;
        TransferDate.Text = TransferTime.Text = TransferAmount.Text = TransferMemo.Text = TransferName.Text = TransferNameReadOnly.Text = "";
        TransferFrom.ItemsSource = TransferTo.ItemsSource = null;
        TransferFromReadOnly.Text = TransferToReadOnly.Text = "";
        transferRendering = false;
        TransferInputScroller.ChangeView(null, 0, null, true);
        position = null;
    }
    private EditPosition? RememberPosition()
    {
        if (ViewModel is null || position is not null)
            return null;
        var focus = XamlRoot is { } root ? FocusManager.GetFocusedElement(root) as Control : null;
        return position = new(focus, (focus as TextBox)?.SelectionStart ?? 0, (focus as TextBox)?.SelectionLength ?? 0,
            TransferInputScroller.VerticalOffset);
    }
    internal Action? RememberProvisionalPosition()
    {
        if (RememberPosition() is not { } saved)
            return null;
        return () =>
        {
            if (ReferenceEquals(position, saved) && !saved.Retained)
                position = null;
        };
    }
    private void FocusField(string field)
    {
        Control target = field switch
        {
            "transactionAt" => TransferDate,
            "name" => TransferName,
            "fromPaymentMethodId" => TransferFrom,
            "toPaymentMethodId" => TransferTo,
            "amount" => TransferAmount,
            "memo" => TransferMemo,
            _ => TransferName
        };
        target.Focus(FocusState.Programmatic);
    }
    private readonly Dictionary<string, TransferSuggestionsInfo> transferSuggestions = new(StringComparer.Ordinal);
    private CancellationTokenSource? transferSuggestionCancellation;
    private long transferSuggestionGeneration;
    private bool transferClosingSuggestions, transferSuggestionsSuppressed, transferNameFocusTransition, transferNameCompositionPending, transferNameHasFocus;
    private static bool TransferKeyDown(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);
    private void ResetTransferSuggestions()
    {
        CancelTransferSuggestions();
        TransferName.ItemsSource = null;
        transferSuggestions.Clear();
        transferSuggestionsSuppressed = false;
        SuggestionError = "";
    }
    private void CancelTransferSuggestions()
    {
        transferSuggestionGeneration++;
        transferSuggestionCancellation?.Cancel();
        transferSuggestionCancellation?.Dispose();
        transferSuggestionCancellation = null;
        transferClosingSuggestions = true;
        try
        {
            TransferName.IsSuggestionListOpen = false;
        }
        finally
        {
            transferClosingSuggestions = false;
        }
    }
    private void TransferNameChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (transferRendering || TransferFrozen || transferEditor is not { } editor || args.Reason != AutoSuggestionBoxTextChangeReason.UserInput)
            return;
        var raw = nameInput?.Text ?? sender.Text;
        if (editor.Draft.Name == raw)
            return;
        ViewModel!.EditTransferName(raw);
        transferSuggestionsSuppressed = false;
        RefreshPresentation();
        if (!transferKeyboard.IsComposing)
            _ = SearchTransferNamesAsync(true);
    }
    private void TransferNameFocused(object sender, RoutedEventArgs args)
    {
        if (TransferFrozen || transferRestoringRecoveryView || transferNameHasFocus || transferEditor is null || ViewModel?.IsPreparingSave == true)
            return;
        transferSuggestionsSuppressed = false;
        transferNameHasFocus = true;
        var editor = transferEditor;
        var text = editor.Draft.Name;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (ReferenceEquals(editor, transferEditor) && editor.Draft.Name == text && !transferSuggestionsSuppressed && !TransferFrozen && TransferNameHasFocus())
                _ = SearchTransferNamesAsync(false);
        });
    }
    private bool TransferNameHasFocus()
    {
        if (XamlRoot is null)
            return false;
        for (var element = FocusManager.GetFocusedElement(XamlRoot) as DependencyObject; element is not null; element = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(element))
            if (ReferenceEquals(element, TransferName))
                return true;
        return false;
    }
    private async Task SearchTransferNamesAsync(bool debounce)
    {
        if (TransferFrozen || transferKeyboard.IsComposing || transferSuggestionsSuppressed || transferEditor is not { } editor)
            return;
        CancelTransferSuggestions();
        TransferName.ItemsSource = null;
        var epoch = transferSuggestionGeneration;
        var text = editor.Draft.Name;
        SuggestionError = "";
        var model = ViewModel!;
        var context = model.Context;
        var permissions = context?.Api.LedgerPermissions(context.LedgerId);
        using var cancellation = new CancellationTokenSource();
        transferSuggestionCancellation = cancellation;
        bool CurrentRequest() => epoch == transferSuggestionGeneration && !cancellation.IsCancellationRequested &&
            ReferenceEquals(transferEditor, editor) && ReferenceEquals(ViewModel, model) &&
            !transferSuggestionsSuppressed && editor.Draft.Name == text && ReferenceEquals(model.Context, context);
        bool CanApply() => CurrentRequest() && !TransferFrozen && !transferKeyboard.IsComposing && TransferNameHasFocus() &&
            context?.Api.LedgerPermissions(context.LedgerId) == permissions;
        try
        {
            if (debounce)
                await Task.Delay(250, cancellation.Token);
            else
                await Task.Yield();
            if (!CanApply())
                return;
            if (!transferSuggestions.TryGetValue(text, out var result))
            {
                result = await model.SuggestAsync(new(text), cancellation.Token);
                if (CanApply())
                    transferSuggestions[text] = result;
            }
            if (!CanApply())
                return;
            TransferName.ItemsSource = result.Suggestions;
            TransferName.IsSuggestionListOpen = result.Suggestions.Length != 0;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (TransferRequestException error) when (error.StatusCode is System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.NotFound)
        {
            if (CurrentRequest())
            {
                model.RequireAutofillPermissionRecovery();
                await RetryMastersAsync();
            }
        }
        catch (Exception error) when (error is TransferRequestException or ApiConnectionException or HttpRequestException or IOException or OperationCanceledException)
        {
            if (CanApply())
            {
                TransferName.ItemsSource = null;
                TransferName.IsSuggestionListOpen = false;
                SuggestionError = error switch
                {
                    ApiConnectionException { SizeFailure: ResponseSizeFailure.SearchResult } => "取得データ量が上限を超えています。検索条件を絞り込んでください。",
                    ApiConnectionException { SizeFailure: ResponseSizeFailure.FixedResponse } => "取得データ量が上限を超えています。",
                    _ => "候補を取得できませんでした"
                };
            }
        }
        catch (Exception error) when (error is AuthenticationRejectedException or AuthenticationContextChangedException)
        {
            // この要求の確定401が先に権限を無効化していても認証復帰へ進む。
            if (CurrentRequest())
                StopTransferAuthentication();
        }
        finally
        {
            if (ReferenceEquals(transferSuggestionCancellation, cancellation))
                transferSuggestionCancellation = null;
        }
    }
    private void TransferNameQuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        if (TransferFrozen || transferRendering || transferKeyboard.IsComposing || ViewModel is not { IsPreparingSave: false } model)
            return;
        var selected = args.ChosenSuggestion as string;
        var text = selected ?? nameInput?.Text ?? sender.Text;
        DismissTransferNames();
        ConfirmTransferName(model, text, explicitRetry: true);
        if (selected is null)
        {
            transferNameFocusTransition = true;
            TransferFrom.Focus(FocusState.Programmatic);
            transferNameFocusTransition = false;
        }
        else if (nameInput is not null && !TransferFrozen && !TransferNameHasFocus())
        {
            nameInput.Focus(FocusState.Programmatic);
        }
    }

    private void ConfirmTransferName(TransferEditorViewModel model, string text, bool explicitRetry)
    {
        model.EditTransferName(text);
        _ = model.ConfirmAutofillAsync(confirmName: true, explicitRetry: explicitRetry);
        if (!model.AwaitingLogin && ReferenceEquals(ViewModel, model))
            RestoreTransferTypedName();
        RefreshPresentation();
    }

    private void RestoreTransferTypedName()
    {
        if (transferEditor is not { } editor || TransferName.Text == editor.Draft.Name)
            return;
        transferRendering = true;
        TransferName.Text = editor.Draft.Name;
        transferRendering = false;
    }
    private void DismissTransferNames()
    {
        transferSuggestionsSuppressed = true;
        CancelTransferSuggestions();
    }
    private void TransferNameLostFocus(object sender, RoutedEventArgs args)
    {
        if (TransferNameHasFocus())
            return;
        transferNameHasFocus = false;
        if (TransferFrozen || transferRestoringRecoveryView || transferRendering || ViewModel is not { IsPreparingSave: false } model)
            return;
        var text = nameInput?.Text ?? TransferName.Text;
        DismissTransferNames();
        if (!transferNameFocusTransition)
            ConfirmTransferName(model, text, explicitRetry: false);
    }
    private void TransferNamePreviewKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (transferKeyboard.IsComposing || TransferFrozen || ViewModel?.IsPreparingSave == true)
            return;
        if (args.Key == VirtualKey.Escape && (TransferName.IsSuggestionListOpen || transferSuggestionCancellation is not null))
        {
            args.Handled = true;
            DismissTransferNames();
            return;
        }
        if (args.Key == VirtualKey.Tab || args.Key == VirtualKey.Enter && TransferKeyDown(VirtualKey.Shift))
        {
            args.Handled = true;
            DismissTransferNames();
            FocusManager.TryMoveFocus(TransferKeyDown(VirtualKey.Shift) ? FocusNavigationDirection.Previous : FocusNavigationDirection.Next, new FindNextElementOptions { SearchRoot = XamlRoot.Content });
            return;
        }
        if (args.Key != VirtualKey.Enter || TransferKeyDown(VirtualKey.Menu))
            return;
        if (TransferKeyDown(VirtualKey.Control))
        {
            args.Handled = true;
            if (!TransferName.IsSuggestionListOpen && TransferSave.IsEnabled)
                _ = ViewModel!.SaveCommand.ExecuteAsync(null);
            return;
        }
        // 通常のEnter・候補の確定は標準AutoSuggestBoxのQuerySubmittedに任せる。
    }
    private void TransferNameKeyUp(object sender, KeyRoutedEventArgs args)
    {
        if (transferNameCompositionPending && !transferKeyboard.IsComposing)
        {
            transferNameCompositionPending = false;
            if (!transferSuggestionsSuppressed && !TransferFrozen)
                _ = SearchTransferNamesAsync(true);
        }
    }
    private void StopTransferAuthentication()
    {
        ViewModel?.RequireAuthentication();
    }
    private void TransferDateConfirmed(object sender, RoutedEventArgs args)
    {
        // 共通コントロールの実際の離脱検証だけを採用する（取消・IME変換中は確定しない）。
        var invalid = TransferDate.Description is not null;
        TransferDate.Description = null;
        if (!TransferFrozen)
        {
            SynchronizeInput(confirmDate: invalid);
            RefreshChoices();
            RefreshPresentation();
        }
    }
    private void TransferTimeConfirmed(object sender, RoutedEventArgs args)
    {
        var invalid = TransferTime.Description is not null;
        TransferTime.Description = null;
        SynchronizeInput(confirmTime: invalid);
    }
    private void TransferAmountFocused(object sender, RoutedEventArgs args)
    {
        if (!TransferFrozen && !transferRestoringRecoveryView)
            FormatTransferAmount("D");
    }
    private void TransferAmountLostFocus(object sender, RoutedEventArgs args)
    {
        // 補完待ちの一時無効化は利用者の欄確定ではない。401復帰用の選択位置もずらさない。
        if (!TransferFrozen && !transferRestoringRecoveryView && ViewModel?.IsPreparingSave == false)
            FormatTransferAmount("N0");
    }
    private void FormatTransferAmount(string format)
    {
        if (transferRendering)
            return;
        // TextChangedの遅延中に直前の未確定入力を上書きしない。
        SynchronizeInput();
        if (transferEditor?.Draft is { UnresolvedAmountText: null, Amount: int amount })
            TransferAmount.Text = amount.ToString(format, CultureInfo.InvariantCulture);
    }
}
