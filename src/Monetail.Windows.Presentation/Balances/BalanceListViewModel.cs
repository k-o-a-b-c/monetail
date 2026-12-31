using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Lists;

namespace Monetail.Windows.Presentation.Balances;

public sealed record BalanceListItem(DateOnly Date)
{
    public string DisplayDate => Date.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture);
}

public sealed partial class BalanceListViewModel(Func<BalanceListQuery, CancellationToken, Task<BalanceListInfo>> load)
    : CursorListViewModel<BalanceListItem, DateOnly>
{
    private bool canRegister;
    public bool CanRegister
    {
        get => canRegister;
        set
        {
            if (SetProperty(ref canRegister, value))
                RegisterCommand.NotifyCanExecuteChanged();
        }
    }

    public event Func<DateOnly?, Task>? OpenRequested;
    [RelayCommand(CanExecute = nameof(CanRegister), AllowConcurrentExecutions = true)]
    private Task RegisterAsync() => OpenRequested?.Invoke(null) ?? Task.CompletedTask;
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task EditAsync(DateOnly date) => OpenRequested?.Invoke(date) ?? Task.CompletedTask;
    public DateOnly? SelectedDate => SelectedItem?.Date;
    protected override void SelectionChanged() => OnPropertyChanged(nameof(SelectedDate));
    internal BalanceListQuery? Conditions { get; private set; }
    protected override bool HasQuery => Conditions is not null;
    public Task StartAsync(BalanceListQuery query, CancellationToken token = default, bool keepSelection = false) =>
        PendingSavedTarget is DateOnly date && query == Conditions
            ? StartReadAsync(query, date, showSaved: true, token)
            : StartReadAsync(query, keepSelection && query == Conditions ? SelectedDate ?? SelectionAfterLoad : null, false, token);

    internal Task AfterWriteAsync(BalanceListQuery query, DateOnly? savedDate, CancellationToken token) =>
        StartReadAsync(query, savedDate, showSaved: savedDate.HasValue, token);

    private Task StartReadAsync(BalanceListQuery query, DateOnly? selection, bool showSaved, CancellationToken token)
    {
        ResetPages(selection, showSaved);
        Conditions = new(query.Month, query.OwnerPersonId, query.PaymentMethodId);
        return ReadAsync(false, token);
    }

    protected override DateOnly RowId(BalanceListItem row) => row.Date;

    protected override async Task<CursorPage<BalanceListItem>> LoadPageAsync(string? cursor, CancellationToken token)
    {
        var query = Conditions!;
        var page = await load(new(query.Month, query.OwnerPersonId, query.PaymentMethodId, cursor), token);
        return new(page.Balances.Select(row => row.Date).Distinct().Select(date => new BalanceListItem(date)), page.NextCursor);
    }

    public override string ErrorText => RecordReadError.Describe(Failure, (Failure as BalanceRequestException)?.StatusCode);

    protected override ReadFailure ClassifyFailure(Exception error) => error is BalanceRequestException request
        ? RecordReadError.ClassifyRequest(request.StatusCode, request.Code)
        : RecordReadError.Classify(error);
}
