using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Monetail.Windows.Presentation.Management;
using Monetail.WinUI.Input;

namespace Monetail.WinUI.Views.Management;
public sealed partial class ParticipantEditorDialog : ContentDialog
{
    public ParticipantsManagementViewModel ViewModel { get; }

    private readonly FormKeyboard keyboard;
    private bool suspended;
    public ParticipantEditorDialog(ParticipantsManagementViewModel model)
    {
        ViewModel = model;
        InitializeComponent();
        keyboard = FormKeyboard.ForDialog(this, SaveShortcutAsync);
        ViewModel.PropertyChanged += ModelChanged;
        RenderPeople();
    }

    private void RenderPeople()
    {
        ParticipantPerson.SelectionChanged -= SelectPerson;
        ParticipantPerson.ItemsSource = ViewModel.PersonChoices.Select(choice => new ComboBoxItem
        {
            Content = choice.Name,
            Tag = choice,
            IsEnabled = choice.IsSelectable
        }).ToArray();
        RenderPersonSelection();
    }

    private void RenderPersonSelection()
    {
        ParticipantPerson.SelectionChanged -= SelectPerson;
        ParticipantPerson.SelectedItem = ParticipantPerson.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(item => Equals(item.Tag, ViewModel.SelectedPerson));
        ParticipantPerson.SelectionChanged += SelectPerson;
    }

    private void ModelChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(ViewModel.PersonChoices))
            RenderPeople();
        else if (args.PropertyName == nameof(ViewModel.SelectedPerson))
            RenderPersonSelection();
    }

    private void SelectPerson(object sender, SelectionChangedEventArgs args) => ViewModel.SelectedPerson =
        (ParticipantPerson.SelectedItem as ComboBoxItem)?.Tag as ParticipantPersonChoice;

    private void ParticipantDialogClosing(ContentDialog sender, ContentDialogClosingEventArgs args) => args.Cancel = ViewModel.Context.IsBusy && !suspended;
    private async void SaveParticipant(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        args.Cancel = true;
        var deferral = args.GetDeferral();
        try
        {
            if (ViewModel.Context.CanRetryPermissionCheck)
                await ViewModel.RetryPermissionCheckAsync();
            else if (ViewModel.CanRetryEditorRead)
                await ViewModel.RetryEditorReadAsync();
            else
                args.Cancel = keyboard.IsComposing || !await ViewModel.SaveEditorAsync();
        }
        finally
        {
            deferral.Complete();
        }
    }

    private async Task SaveShortcutAsync()
    {
        if (!ViewModel.IsExcluding && !keyboard.IsComposing && await ViewModel.SaveEditorAsync())
            Hide();
    }

    private async void ReloadParticipantClick(object sender, RoutedEventArgs args)
    {
        await ViewModel.ReloadConflictCommand.ExecuteAsync(null);
        if (!ViewModel.HasEditor && !suspended)
            Hide();
    }

    public void Suspend()
    {
        suspended = true;
        Hide();
    }

    public void Resuming() => suspended = false;
    public void Release()
    {
        ViewModel.PropertyChanged -= ModelChanged;
        ParticipantPerson.SelectionChanged -= SelectPerson;
        Suspend();
        Bindings.StopTracking();
    }

    private bool Not(bool value) => !value;
    private Visibility Show(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
    private Visibility Hide(bool value) => Show(!value);
    private bool HasError(string? value) => !string.IsNullOrEmpty(value);
    private Visibility Error(string? value) => Show(HasError(value));
    private ContentDialogButton Default(bool excluding) => excluding ? ContentDialogButton.Close : ContentDialogButton.None;
}
