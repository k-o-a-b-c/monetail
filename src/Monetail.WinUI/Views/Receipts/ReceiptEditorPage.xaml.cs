using Monetail.Domain.Receipts;
using System.ComponentModel;
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Monetail.WinUI.Input;
using Monetail.Windows.Client.Input;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Receipts;
using Monetail.Windows.Presentation.Receipts;

namespace Monetail.WinUI.Views.Receipts;

/// <summary>レシート入力の実コントロール、描画、フォーカス、IMEを所有する。</summary>
public sealed partial class ReceiptEditorPage : Page
{
    public ReceiptEditorViewModel? ViewModel
    {
        get; private set;
    }
    protected override void OnNavigatedTo(NavigationEventArgs args)
    {
        base.OnNavigatedTo(args);
        ViewModel = (ReceiptEditorViewModel)args.Parameter;
        ModelChanged(null, ViewModel);
        Populate();
    }
    protected override void OnNavigatedFrom(NavigationEventArgs args)
    {
        Release();
        base.OnNavigatedFrom(args);
    }
    private void ModelChanged(ReceiptEditorViewModel? previous, ReceiptEditorViewModel? current)
    {
        if (previous is not null)
        {
            previous.PropertyChanged -= ModelPropertyChanged;
            previous.ConfirmationRequested -= ConfirmAsync;
            previous.ActionRequested -= RunActionAsync;
            previous.AuthenticationRequired -= RequireLogin;
            previous.HistoryApplied -= RenderReceiptAutofill;
            previous.HistoryMembershipLost -= RetryMastersAsync;
        }
        if (current is not null)
        {
            current.PropertyChanged += ModelPropertyChanged;
            current.ConfirmationRequested += ConfirmAsync;
            current.ActionRequested += RunActionAsync;
            current.AuthenticationRequired += RequireLogin;
            current.HistoryApplied += RenderReceiptAutofill;
            current.HistoryMembershipLost += RetryMastersAsync;
        }
        Bindings.Update();
    }
    private void ModelPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(ReceiptEditorViewModel.IsReadOnly) && ReferenceEquals(sender, ViewModel))
            UpdateEditingControls();
        if (args.PropertyName != nameof(ReceiptEditorViewModel.DetailInput) || !ReferenceEquals(sender, ViewModel) || ViewModel is not { } model)
            return;
        CloseHistoryInputs();
        var groupChanged = (ReceiptCategories.SelectedItem as ReceiptCategoryRow)?.Key != model.Editor.SelectedGroupKey;
        if (!ReferenceEquals(ReceiptCategories.ItemsSource, model.Groups))
            RenderReceiptGroups();
        else if (groupChanged)
            SelectReceiptGroupPresentation();
        else
            LoadReceiptDetailForm();
        if (groupChanged)
        {
            if (model.Editor.SelectedGroup is null)
                ReceiptCategoryChoice.Focus(FocusState.Programmatic);
            else
                ReceiptItemName.Focus(FocusState.Programmatic);
        }
    }
    public Func<DependencyObject?, bool>? IsCancellationTarget
    {
        get; set;
    }
    private bool rendering;
    private readonly FormKeyboard receiptEditorKeyboard;
    private TextBox[] TextInputs => [ReceiptDate, ReceiptTime, ReceiptInterval, ReceiptMemo, ReceiptCategoryMemo, ReceiptItemPrice, ReceiptItemQuantity, ReceiptItemDiscount, ReceiptItemRateDiscount, ReceiptItemMemo];
    public ReceiptEditorPage()
    {
        InitializeComponent();
        foreach (var input in new[] { ReceiptMemo, ReceiptCategoryMemo, ReceiptItemMemo })
            SingleLineTextPaste.Attach(input);
        receiptEditorKeyboard = FormKeyboard.ForPage(this, () => ViewModel is { IsReadOnly: false, IsTransitioning: false } && !HasDialog, () => SaveReceiptAsync(false), TextInputs);
        InitializeHistoryInputs();
        ReceiptDate.IsCancellationTarget = ReceiptTime.IsCancellationTarget = element =>
        {
            for (; element is not null; element = VisualTreeHelper.GetParent(element))
                if (ReferenceEquals(element, ReceiptBack) || IsCancellationTarget?.Invoke(element) == true)
                    return true;
            return false;
        };
    }
    private DateOnly? ConfirmedDay => DateOnly.TryParseExact(ReceiptDate.Text, "yyyy/MM/dd", CultureInfo.InvariantCulture,
        DateTimeStyles.None, out var day) ? day : null;
    private bool IsHeaderConfirmed => ConfirmedDay is not null && TimeOnly.TryParseExact(ReceiptTime.Text, "HH:mm:ss",
        CultureInfo.InvariantCulture, DateTimeStyles.None, out _) && ReceiptRecurrenceInput.Parse(ReceiptInterval.Text, Choice(ReceiptUnit)).IsValid;
    private bool HasUnresolvedInput => ViewModel?.HasUnresolvedInput(ReceiptDate.Text, ReceiptTime.Text, ReceiptInterval.Text, Choice(ReceiptUnit)) == true;
    public bool NeedsLeaveConfirmation => ViewModel is { } model && (model.Editor.NeedsLeaveConfirmation || model.HasUnappliedInput || HasUnresolvedInput);
    private void Populate()
    {
        if (ViewModel is not { } model)
            return;
        rendering = true;
        try
        {
            var header = model.Editor.Header;
            ReceiptDate.Text = DateTimeInput.FormatDate(header.TransactionAt is DateTime at ? DateOnly.FromDateTime(at) : null);
            ReceiptTime.Text = DateTimeInput.FormatTime(header.TransactionAt is DateTime time ? TimeOnly.FromDateTime(time) : null);
            ReceiptProvisional.IsChecked = header.IsProvisional;
            ReceiptShopName.Text = header.ShopName;
            ReceiptShopLocation.Text = header.ShopLocation ?? "";
            ReceiptMemo.Text = header.Memo ?? "";
            RenderTaxValues();
            ReceiptInterval.Text = header.RecurrenceInterval?.ToString(CultureInfo.InvariantCulture) ?? "";
            ReceiptUnit.SelectedItem = ReceiptUnit.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string?)i.Tag == (header.RecurrenceUnit?.ToString() ?? nameof(RecurrenceUnit.Month)));
            model.Refresh();
        }
        finally { rendering = false; }
        model.RebuildGroups();
        model.LoadDetailInput();
        model.RebuildDetails();
        RefreshMasters();
        RenderReceiptGroups();
        RefreshRecovery();
    }
    // 補完の反映では、明細・科目選択・フォーカス・未確定の日時を描き直さない。
    private void RenderReceiptAutofill()
    {
        if (ViewModel is not { } model)
            return;
        var header = model.Editor.Header;
        var previous = rendering;
        rendering = true;
        try
        {
            if (ReceiptShopName.Text != header.ShopName)
                ReceiptShopName.Text = header.ShopName;
            if (ReceiptShopLocation.Text != (header.ShopLocation ?? ""))
            {
                DismissHistory(ReceiptShopLocation);
                ReceiptShopLocation.Text = header.ShopLocation ?? "";
            }
            RefreshHistoryErrors();
            if ((ReceiptEditorPayment.SelectedItem as ReceiptPaymentChoice)?.Id != header.PaymentMethodId)
                UpdatePaymentChoices(model.PaymentChoices());
            RenderTaxValues();
        }
        finally { rendering = previous; }
        RefreshReceiptCalculation();
    }
    internal void RenderTaxValues()
    {
        if (ViewModel is not { } model)
            return;
        var previous = rendering;
        rendering = true;
        try
        {
            ReceiptTaxIncluded.IsChecked = model.Editor.Header.TaxInclusionMode == TaxInclusionMode.Inclusive;
            ReceiptTaxExcluded.IsChecked = model.Editor.Header.TaxInclusionMode == TaxInclusionMode.Exclusive;
            ReceiptTaxFloor.IsChecked = model.Editor.Header.TaxRoundingMode == TaxRoundingMode.Floor;
            ReceiptTaxHalfUp.IsChecked = model.Editor.Header.TaxRoundingMode == TaxRoundingMode.HalfUp;
        }
        finally { rendering = previous; }
    }
    private void SynchronizeParent()
    {
        if (rendering || ViewModel is not { IsReadOnly: false } model)
            return;
        var shop = HistoryText(ReceiptShopName);
        var location = HistoryText(ReceiptShopLocation);
        if (shop != model.Editor.Header.ShopName)
            model.ShopTextEdited();
        if (location != (model.Editor.Header.ShopLocation ?? ""))
        {
            editedHistory = ReceiptShopLocation;
            model.MarkLocationManual();
        }
        var changed = model.UpdateHeader(ReceiptDate.Text, ReceiptTime.Text, shop, location, ReceiptMemo.Text,
            (ReceiptEditorPayment.SelectedItem as ReceiptPaymentChoice)?.Id,
            ReceiptTaxIncluded.IsChecked == true ? TaxInclusionMode.Inclusive : ReceiptTaxExcluded.IsChecked == true ? TaxInclusionMode.Exclusive : null,
            ReceiptTaxFloor.IsChecked == true ? TaxRoundingMode.Floor : ReceiptTaxHalfUp.IsChecked == true ? TaxRoundingMode.HalfUp : null,
            ReceiptInterval.Text, Choice(ReceiptUnit), ReceiptProvisional.IsChecked == true);
        if (changed)
            RefreshMasters();
        else
            RefreshReceiptCalculation();
    }
    private void UpdatePaymentChoices(ReceiptPaymentChoice[] choices)
    {
        var previous = rendering;
        rendering = true;
        try
        {
            ReceiptEditorPayment.ItemsSource = choices;
            ReceiptEditorPayment.SelectedItem = choices.FirstOrDefault(c => c.Id == ViewModel?.Editor.Header.PaymentMethodId);
        }
        finally { rendering = previous; }
    }
    private void RefreshRecovery()
    {
        ViewModel?.Refresh();
        UpdateEditingControls();
        RenderReceiptDetailList();
    }
    private void UpdateEditingControls()
    {
        var readOnly = ViewModel?.IsReadOnly != false;
        foreach (var text in TextInputs)
            text.IsReadOnly = readOnly;
        UpdateHistoryReadOnly(readOnly);
        foreach (var choice in new Control[] { ReceiptProvisional, ReceiptEditorPayment, ReceiptUnit, ReceiptTaxIncluded, ReceiptTaxExcluded, ReceiptTaxFloor, ReceiptTaxHalfUp, ReceiptCategoryChoice })
            choice.IsEnabled = !readOnly;
        foreach (var choice in new[] { ReceiptItemTax, ReceiptItemExpense, ReceiptItemOccurrence })
            choice.IsEnabled = !readOnly && ViewModel?.DetailInput is not null;
        foreach (var box in ReceiptDetailPeople.Children.OfType<CheckBox>())
            box.IsEnabled = !readOnly;
        UpdateReceiptCategoryActions();
    }
    private void SuppressCompletion(bool suppress) => ReceiptDate.SuppressCompletion = ReceiptTime.SuppressCompletion = suppress;
    private void Clear()
    {
        rendering = true;
        try
        {
            foreach (var input in TextInputs)
                input.Text = "";
            ReceiptShopName.Text = ReceiptShopLocation.Text = ReceiptItemName.Text = "";
            ReceiptEditorPayment.ItemsSource = ReceiptCategoryChoice.ItemsSource = null;
            ReceiptCategories.ItemsSource = ReceiptDetailsList.ItemsSource = null;
            ReceiptDetailPeople.Children.Clear();
            ReceiptItemTax.Items.Clear();
        }
        finally { rendering = false; }
    }
    private static string? Choice(ComboBox box) => (box.SelectedItem as ComboBoxItem)?.Tag as string;
    private string BackText(bool missing) => missing ? "一覧に戻る" : "← 戻る";
    private Visibility ShowNew(bool isNew, bool showSave) => Show(isNew && showSave);
    private Visibility Show(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
    private void ReceiptParentTextChanged(object sender, TextChangedEventArgs args) => SynchronizeParent();
    private void ReceiptParentChoiceChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!rendering && sender == ReceiptEditorPayment && ViewModel is { IsReadOnly: false } model &&
            ReceiptEditorPayment.SelectedItem is ReceiptPaymentChoice payment)
            model.SelectPayment(payment.Id);
        SynchronizeParent();
    }
    private void ReceiptProvisionalChanged(object sender, RoutedEventArgs args) => SynchronizeParent();
    private void ReceiptTaxChecked(object sender, RoutedEventArgs args) => SynchronizeParent();
    private void ReceiptTaxSelected(object sender, RoutedEventArgs args)
    {
        if (rendering || ViewModel is not { IsReadOnly: false } model || sender is not RadioButton radio)
            return;
        if (radio.GroupName == "ReceiptInclusion")
            model.ParentInput.SelectTaxInclusion(radio == ReceiptTaxIncluded ? TaxInclusionMode.Inclusive : TaxInclusionMode.Exclusive);
        else
            model.ParentInput.SelectTaxRounding(radio == ReceiptTaxFloor ? TaxRoundingMode.Floor : TaxRoundingMode.HalfUp);
        SynchronizeParent();
    }
    private void ParentSizeChanged(object sender, SizeChangedEventArgs args)
    {
        var narrow = args.NewSize.Width < 780;
        foreach (var grid in new[] { ReceiptHeaderRow1, ReceiptHeaderRow2, ReceiptHeaderRow3, ReceiptHeaderRow4 })
            for (var i = 0; i < grid.Children.Count; i++)
            {
                Grid.SetRow((FrameworkElement)grid.Children[i], narrow ? i : 0);
                Grid.SetColumn((FrameworkElement)grid.Children[i], narrow ? 0 : i);
                Grid.SetColumnSpan((FrameworkElement)grid.Children[i], narrow ? grid.ColumnDefinitions.Count : 1);
            }
        for (var i = 0; i < ReceiptCategoryArea.Children.Count; i++)
        {
            Grid.SetRow((FrameworkElement)ReceiptCategoryArea.Children[i], narrow ? i : 0);
            Grid.SetColumn((FrameworkElement)ReceiptCategoryArea.Children[i], narrow ? 0 : i);
            Grid.SetColumnSpan((FrameworkElement)ReceiptCategoryArea.Children[i], narrow ? ReceiptCategoryArea.ColumnDefinitions.Count : 1);
        }
    }
}
