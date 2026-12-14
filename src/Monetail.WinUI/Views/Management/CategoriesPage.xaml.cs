using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Monetail.Windows.Presentation.Management;
using Monetail.WinUI.Input;

namespace Monetail.WinUI.Views.Management;
public sealed partial class CategoriesPage : Page, IManagementFeature
{
    public CategoriesManagementViewModel ViewModel { get; private set; } = null!;

    private CancellationTokenSource? reads;
    private CategoryEditorDialog? dialog;
    private Task dialogTask = Task.CompletedTask;
    private bool suspended;
    public CategoriesPage() => InitializeComponent();
    protected override void OnNavigatedTo(NavigationEventArgs args)
    {
        base.OnNavigatedTo(args);
        ViewModel = (CategoriesManagementViewModel)args.Parameter;
        ViewModel.EditorRequested += OpenEditorAsync;
        ViewModel.PropertyChanged += ModelChanged;
        reads = CancellationTokenSource.CreateLinkedTokenSource(ViewModel.Context.Token);
        Bindings.Update();
    }

    public Task LoadAsync() => ViewModel.LoadAsync(reads!.Token);
    public event EventHandler? ReturnRequested;
    public bool CanStay => ViewModel.CanView;
    public bool HasDialog => dialog is not null;
    public bool CanRestoreAuthentication => ViewModel.CanRestoreAuthentication;

    private async Task OpenEditorAsync()
    {
        dialog ??= new(ViewModel)
        {
            XamlRoot = XamlRoot
        };
        var current = dialog;
        dialogTask = ShowDialogAsync(current);
        await dialogTask;
    }

    private async Task ShowDialogAsync(CategoryEditorDialog current)
    {
        try
        {
            await current.ShowAsync();
        }
        finally
        {
            if (!suspended && ReferenceEquals(dialog, current))
            {
                current.Release();
                dialog = null;
                ViewModel.CloseEditor();
                if (!CanStay)
                    ReturnRequested?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public void SuspendForAuthentication()
    {
        suspended = true;
        reads?.Cancel();
        dialog?.Suspend();
    }

    public async Task ResumeAsync(CancellationToken token, Action reveal)
    {
        await dialogTask;
        token.ThrowIfCancellationRequested();
        await ViewModel.ResumeAsync(token);
        token.ThrowIfCancellationRequested();
        reveal();
        suspended = false;
        if (dialog is not null)
            dialogTask = ShowDialogAsync(dialog);
    }

    private void ModelChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(ViewModel.SelectedOrder) && ViewModel.IsOrdering && CategoryOrderList is not null && ViewModel.SelectedOrder is { } row)
            CategoryOrderList.ScrollIntoView(row);
        if (args.PropertyName == nameof(ViewModel.IsOrdering) && !ViewModel.IsOrdering && !CanStay)
            ReturnRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OrderLoaded(object sender, RoutedEventArgs args) => _ = new FormKeyboard(CategoryOrderContent, SaveCategoryOrderButton, () => ViewModel.SaveOrderCommand.ExecuteAsync(null));
    private void CloseNotice(InfoBar sender, InfoBarClosedEventArgs args) => ViewModel.ClearListError();
    private void CloseError(InfoBar sender, InfoBarClosedEventArgs args) => ViewModel.ClearOrderNotice();
    private Visibility Show(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
    private Visibility Hide(bool value) => Show(!value);
    private Visibility Empty(int count) => Show(count == 0);
    private Visibility Error(string? value) => Show(HasError(value));
    private bool HasError(string? value) => !string.IsNullOrEmpty(value);
    private InfoBarSeverity Severity(bool informational) => informational ? InfoBarSeverity.Informational : InfoBarSeverity.Error;
    public void Release()
    {
        reads?.Cancel();
        reads?.Dispose();
        reads = null;
        dialog?.Release();
        dialog = null;
        ViewModel.EditorRequested -= OpenEditorAsync;
        ViewModel.PropertyChanged -= ModelChanged;
        ViewModel.Leave();
        ReturnRequested = null;
        Bindings.StopTracking();
    }
}
