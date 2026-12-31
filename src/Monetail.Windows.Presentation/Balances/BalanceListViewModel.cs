using System.Globalization;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Lists;

namespace Monetail.Windows.Presentation.Balances;

public sealed record BalanceListItem(DateOnly Date)
{
    public string DisplayDate => Date.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture);
}

public sealed class BalanceListViewModel(Func<BalanceListQuery, CancellationToken, Task<BalanceListInfo>> load)
    : CursorListViewModel<BalanceListItem, DateOnly>
{
    public DateOnly? SelectedDate => SelectedItem?.Date;
    protected override void SelectionChanged() => OnPropertyChanged(nameof(SelectedDate));
    internal BalanceListQuery? Conditions { get; private set; }
    protected override bool HasQuery => Conditions is not null;
    public Task StartAsync(BalanceListQuery query, CancellationToken token = default, bool keepSelection = false)
    {
        ResetPages(keepSelection && query == Conditions ? SelectedDate ?? SelectionAfterLoad : null);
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
