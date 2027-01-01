using System.Globalization;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Lists;

namespace Monetail.Windows.Presentation.Reports;

public sealed record CategoryBreakdownItem(CategoryBreakdownRow Row, string PaymentName)
{
    public bool IsDetail => Row.DetailId.HasValue;
    public string Date => Row.TransactionAt.ToString("yyyy/MM/dd HH:mm:ss", CultureInfo.InvariantCulture);
    public string Shop => Row.IsProvisional ? $"［仮登録］{Row.ShopName}" : Row.ShopName;
    public string Amount => Row.ReferenceAmount?.ToString("N0", CultureInfo.CurrentCulture) ?? "—";
    public string Quantity => Row.Quantity?.ToString(CultureInfo.CurrentCulture) ?? "";
}

public sealed class CategoryBreakdownViewModel(string title,
    Func<bool, string?, CancellationToken, Task<CategoryBreakdownInfo>> fetch,
    Func<Guid?> myPerson) : CursorListViewModel<CategoryBreakdownItem, Guid>
{
    public string Title { get; } = title;
    public bool Details { get; private set; }
    protected override bool HasQuery => true;
    protected override bool UsesViewport => false;
    protected override Guid RowId(CategoryBreakdownItem item) => item.Row.DetailId ?? item.Row.GroupId;
    public override string ErrorText => RecordReadError.Describe(Failure, (Failure as ReportRequestException)?.StatusCode);
    protected override ReadFailure ClassifyFailure(Exception error) => error is ReportRequestException request
        ? RecordReadError.ClassifyRequest(request.StatusCode, request.Code)
        : RecordReadError.Classify(error);

    internal void HideRows() => ClearRows();

    public Task SetModeAsync(bool details)
    {
        if (Details == details && (HasLoaded || IsLoading))
            return Task.CompletedTask;
        Details = details;
        ResetPages();
        OnPropertyChanged(nameof(Details));
        return ReadAsync(false, default);
    }

    protected override async Task<CursorPage<CategoryBreakdownItem>> LoadPageAsync(string? cursor, CancellationToken token)
    {
        var page = await fetch(Details, cursor, token);
        var mine = myPerson();
        return new(page.Rows.Select(row => new CategoryBreakdownItem(row,
            MonetailApiClient.FormatPaymentName(row.PaymentMethodName, row.OwnerPersonId == mine ? null : row.OwnerName))), page.NextCursor);
    }
}
