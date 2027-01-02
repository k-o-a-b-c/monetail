using System.ComponentModel;
using System.Net;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Transport;

namespace Monetail.Windows.Presentation.Reports;

public sealed partial class ReportsViewModel
{
    private CategoryBreakdownViewModel? breakdown;
    public CategoryBreakdownViewModel? Breakdown { get => breakdown; private set => SetProperty(ref breakdown, value); }

    public Task OpenBreakdownAsync(ReportTableRow row, int column, bool details = false)
    {
        if (disposed || Breakdown is not null || Filters.Kind != ReportKind.Categories || column is < 0 or > 12 ||
            Table is not { CategoryScope: { } scope } table || !table.Rows.Any(item => ReferenceEquals(item, row)))
            return Task.CompletedTask;
        int? month = column == 12 ? null : column + 1;
        var (year, owner, filters) = scope;
        return OpenBreakdownAsync(year, month, row.Name, details, (mode, cursor, token) =>
            api.GetCategoryBreakdownAsync(ledgerId, year, owner, filters.People, filters.ExactMatch,
                filters.OnePerson, month, row.CategoryId, mode, cursor, token));
    }

    public Task OpenCashFlowBreakdownAsync(CashFlowBreakdownKind kind, int column, bool details = false)
    {
        if (disposed || Breakdown is not null || Filters.Kind != ReportKind.CashFlow || Report is null ||
            column is < 0 or > 12)
            return Task.CompletedTask;
        var year = AppliedYear;
        var owner = OwnerPersonId;
        int? month = column == 12 ? null : column + 1;
        var name = kind switch
        {
            CashFlowBreakdownKind.Income => "収入",
            CashFlowBreakdownKind.Expense => "支出",
            CashFlowBreakdownKind.Net => "差引",
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        return OpenBreakdownAsync(year, month, name, details, (mode, cursor, token) =>
            api.GetCashFlowBreakdownAsync(ledgerId, year, owner, kind, month, mode, cursor, token));
    }

    private Task OpenBreakdownAsync(int year, int? month, string name, bool details,
        Func<bool, string?, CancellationToken, Task<CategoryBreakdownInfo>> fetch)
    {
        var title = $"{year:D4}年 {(month is int m ? $"{m}月" : "年計")}・{name}の内訳";
        var detail = new CategoryBreakdownViewModel(title, fetch, () => api.LedgerPermissions(ledgerId)?.MyPersonId);
        detail.PropertyChanged += BreakdownChanged;
        Breakdown = detail;
        return detail.SetModeAsync(details);
    }

    private void BreakdownChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(CategoryBreakdownViewModel.Failure) || sender is not CategoryBreakdownViewModel detail ||
            !ReferenceEquals(detail, Breakdown) || detail.Failure is not { } error)
            return;
        // 本人・参加の変化だけをShellへ通知する。通常の通信失敗は内訳内でのみ再試行する。
        if (error is AuthenticationRejectedException or AuthenticationContextChangedException ||
            error is LedgerRequestException { StatusCode: HttpStatusCode.NotFound } ||
            api.LedgerPermissions(ledgerId)?.CurrentRole is null)
        {
            detail.HideRows();
            Table = null;
            Report = null;
            Failure = error;
            if (error is not (AuthenticationRejectedException or AuthenticationContextChangedException))
                CloseBreakdown();
        }
    }

    public void CloseBreakdown()
    {
        if (Breakdown is not { } detail)
            return;
        detail.PropertyChanged -= BreakdownChanged;
        Breakdown = null;
        detail.Dispose();
    }
}
