using System.Globalization;
using System.Net;
using CommunityToolkit.Mvvm.ComponentModel;
using Monetail.Domain.Analytics;
using Monetail.Domain.Masters;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Receipts;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Lists;
using Monetail.Windows.Presentation.Workspace;

namespace Monetail.Windows.Presentation.Reports;

public enum ReportKind { Categories, CashFlow, Balances }

public sealed record ReportFilters(ReportKind Kind, IReadOnlySet<Guid> People, bool ExactMatch, bool OnePerson, bool Valuation = false)
{
    public static ReportFilters Initial => new(ReportKind.Categories, new HashSet<Guid>(), false, false);
    public bool CanShare => DetailPersonFilter.AllowsOnePersonShare(People, ExactMatch);
}

public sealed record ReportTableRow(string Name, string[] Cells, string? OtherOwnerName = null, Guid? CategoryId = null)
{
    public string DisplayName => MonetailApiClient.FormatPaymentName(Name, OtherOwnerName);
}
public sealed record CategoryReportScope(int Year, Guid? OwnerPersonId, ReportFilters Filters);
public sealed record AnnualReportTable(ReportTableRow[] Rows, int? ComparisonMonth = null, CategoryReportScope? CategoryScope = null);

/// <summary>確定年・支払者は記録と共有する。画面の寿命を越えて表・取得要求は保持しない。</summary>
public sealed partial class ReportsViewModel(Guid ledgerId, MonetailApiClient api, ReceiptSearchState shared) : ObservableObject, IDisposable
{
    private CancellationTokenSource? pending;
    private bool disposed, readingPeople;
    private string yearText = Format(shared.Month.Year);
    private string? yearError;
    private Exception? failure;
    private CashFlowInfo? report;
    private AnnualReportTable? table;
    private ReportFilters filters = ReportFilters.Initial;
    public ReportFilters Filters { get => filters; init => filters = value; }
    public AnnualReportTable? Table { get => table; private set => SetProperty(ref table, value); }

    public Task SelectReportAsync(ReportKind kind)
    {
        if (disposed || Filters.Kind == kind)
            return Task.CompletedTask;
        filters = Filters with { Kind = kind };
        OnPropertyChanged(nameof(Filters));
        return LoadAsync();
    }

    public Task SetValuationAsync(bool valuation)
    {
        if (disposed || Filters.Kind != ReportKind.Balances || Filters.Valuation == valuation)
            return Task.CompletedTask;
        filters = Filters with { Valuation = valuation };
        OnPropertyChanged(nameof(Filters));
        return LoadAsync();
    }

    public Task FilterDetailsAsync(IEnumerable<Guid> selected, bool exact, bool share)
    {
        if (disposed || Filters.Kind != ReportKind.Categories)
            return Task.CompletedTask;
        var ids = selected.ToHashSet();
        share &= DetailPersonFilter.AllowsOnePersonShare(ids, exact);
        if (ids.SetEquals(Filters.People) && exact == Filters.ExactMatch && share == Filters.OnePerson)
            return Task.CompletedTask;
        filters = Filters with { People = ids, ExactMatch = exact, OnePerson = share };
        OnPropertyChanged(nameof(Filters));
        return LoadAsync();
    }

    private IReadOnlyList<RecordFilterChoice> owners = [];
    public int AppliedYear => shared.Month.Year;
    public string YearText { get => yearText; set => SetProperty(ref yearText, value); }
    public string? YearError { get => yearError; private set => SetProperty(ref yearError, value); }
    public bool CanPreviousYear => AppliedYear > 1;
    public bool CanNextYear => AppliedYear < 9999;
    public Guid? OwnerPersonId => shared.OwnerPersonId;
    public IReadOnlyList<RecordFilterChoice> Owners => owners;
    public bool IsLoading => pending is not null;
    public CashFlowInfo? Report { get => report; private set => SetProperty(ref report, value); }
    public Exception? Failure
    {
        get => failure;
        private set { if (SetProperty(ref failure, value)) OnPropertyChanged(nameof(ErrorText)); }
    }
    public string ErrorText => RecordReadError.Describe(Failure, Failure switch
    {
        ReportRequestException reportError => reportError.StatusCode,
        LedgerRequestException ledgerError => ledgerError.StatusCode,
        CategoryRequestException categoryError => categoryError.StatusCode,
        PeopleRequestException peopleError => peopleError.StatusCode,
        _ => null
    });

    private static string Format(int year) => year.ToString("D4", CultureInfo.InvariantCulture);

    public Task ApplyYearAsync()
    {
        if (disposed) return Task.CompletedTask;
        if (YearText.Length != 4 || !int.TryParse(YearText, NumberStyles.None, CultureInfo.InvariantCulture, out var year)
            || year is < 1 or > 9999 || YearText != Format(year))
        {
            YearError = "年を0001～9999の4桁で入力してください。";
            return Task.CompletedTask;
        }
        return SetYearAsync(year, true);
    }

    public Task MoveYearAsync(int delta)
    {
        if (disposed || delta is not (1 or -1) || AppliedYear + delta is < 1 or > 9999) return Task.CompletedTask;
        return SetYearAsync(AppliedYear + delta, YearText == Format(AppliedYear));
    }

    private Task SetYearAsync(int year, bool updateText)
    {
        shared.SetReportYear(year);
        if (updateText) { YearText = Format(year); YearError = null; }
        OnPropertyChanged(nameof(AppliedYear));
        OnPropertyChanged(nameof(CanPreviousYear));
        OnPropertyChanged(nameof(CanNextYear));
        return LoadAsync();
    }

    public Task SelectOwnerAsync(Guid? id)
    {
        if (disposed || id == shared.OwnerPersonId || !Owners.Any(choice => choice.Id == id)) return Task.CompletedTask;
        shared.OwnerPersonId = id;
        OnPropertyChanged(nameof(OwnerPersonId));
        return LoadAsync();
    }

    private bool RefreshOwners(PeopleInfo people)
    {
        var year = new ValidityPeriod(new(AppliedYear, 1, 1), new(AppliedYear, 12, 31));
        var myself = api.LedgerPermissions(ledgerId)?.MyPersonId;
        IReadOnlyList<RecordFilterChoice> choices = [new(null, "全員"), .. people.People
            .Where(p => year.Overlaps(new(p.ValidFrom, p.ValidTo))).OrderByDescending(p => p.PersonId == myself)
            .Select(p => new RecordFilterChoice(p.PersonId, p.Name))];
        var clear = !choices.Any(p => p.Id == shared.OwnerPersonId);
        if (clear) shared.OwnerPersonId = null;
        if (!owners.SequenceEqual(choices)) { owners = choices; OnPropertyChanged(nameof(Owners)); }
        if (clear) OnPropertyChanged(nameof(OwnerPersonId));
        var remaining = choices.Where(c => c.Id.HasValue && Filters.People.Contains(c.Id.Value))
            .Select(c => c.Id!.Value).ToHashSet();
        if (remaining.Count != Filters.People.Count)
        {
            filters = Filters with { People = remaining, OnePerson = false };
            OnPropertyChanged(nameof(Filters));
            return clear || Filters.Kind == ReportKind.Categories;
        }
        return clear;
    }

    public Task MastersChangedAsync()
    {
        if (disposed || readingPeople) return Task.CompletedTask;
        var permissions = api.LedgerPermissions(ledgerId);
        if (permissions is not { CurrentRole: not null })
        {
            // 確認不能と参加解除の確定を区別する。確認GET実行中なら、その結果を取得元で扱う。
            // 内訳GETに続く参加確認は途中で取り消さない。ただし過去の行も親表も表示しない。
            var checkingDetail = Breakdown is { IsLoading: true } && permissions is null;
            if (checkingDetail)
                Breakdown!.HideRows();
            else
                CloseBreakdown();
            Table = null;
            Report = null;
            if (pending is null && !checkingDetail)
            {
                if (permissions is { CurrentRole: null }) Failure = new LedgerRequestException(HttpStatusCode.NotFound);
                else Failure ??= new ApiConnectionException();
            }
            return Task.CompletedTask;
        }
        return api.CachedPeople(ledgerId) is { } people && RefreshOwners(people) ? LoadAsync() : Task.CompletedTask;
    }

    public async Task LoadAsync(CancellationToken token = default)
    {
        if (disposed) return;
        CloseBreakdown();
        pending?.Cancel();
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(token);
        pending = wait;
        Table = null;
        Report = null;
        Failure = null;
        readingPeople = true;
        OnPropertyChanged(nameof(IsLoading));
        try
        {
            // 以前の参加確認が失敗した場合だけ個別GETをやり直す。未確認のままマスタを使わない。
            if (api.LedgerPermissions(ledgerId) is null)
                await api.GetLedgerAsync(ledgerId, wait.Token);
            var people = await api.GetReportPeopleAsync(ledgerId, wait.Token);
            wait.Token.ThrowIfCancellationRequested();
            readingPeople = false;
            RefreshOwners(people);
            if (Filters.Kind != ReportKind.CashFlow)
            {
                var result = Filters.Kind == ReportKind.Categories ? await LoadCategoriesAsync(wait.Token) : await LoadBalancesAsync(wait.Token);
                wait.Token.ThrowIfCancellationRequested();
                Table = result;
            }
            else
            {
                var result = await api.GetCashFlowAsync(ledgerId, AppliedYear, OwnerPersonId, wait.Token);
                wait.Token.ThrowIfCancellationRequested();
                Report = result;
            }
        }
        catch (Exception) when (wait.IsCancellationRequested) { }
        catch (Exception error) when (error is ReportRequestException || RecordReadError.Classify(error) != ReadFailure.Unhandled)
        {
            Failure = error;
        }
        finally
        {
            if (ReferenceEquals(pending, wait))
            {
                pending = null; readingPeople = false;
                OnPropertyChanged(nameof(IsLoading));
            }
        }
    }

    private async Task<AnnualReportTable> LoadCategoriesAsync(CancellationToken token)
    {
        var scope = new CategoryReportScope(AppliedYear, OwnerPersonId, Filters);
        var data = await api.GetCategoryReportAsync(ledgerId, scope.Year, scope.OwnerPersonId,
            scope.Filters.People, scope.Filters.ExactMatch, scope.Filters.OnePerson, token);
        token.ThrowIfCancellationRequested();
        // 表の対象と行順は集計応答を使い、名称だけを採用済みマスタで解決する。
        var names = Names();
        if (data.Categories.Any(row => !names.ContainsKey(row.CategoryId)))
        {
            await api.ListCategoriesAsync(ledgerId, token);
            token.ThrowIfCancellationRequested();
            names = Names();
        }
        if (api.LedgerPermissions(ledgerId)?.CurrentRole is null)
            throw new ApiConnectionException();
        var rows = new ReportTableRow[data.Categories.Length + 1];
        for (var i = 0; i < data.Categories.Length; i++)
        {
            var row = data.Categories[i];
            if (!names.TryGetValue(row.CategoryId, out var name))
                throw new ApiConnectionException();
            rows[i] = new(name, row.Months.Append(row.Annual).Select(FormatAmount).ToArray(), CategoryId: row.CategoryId);
        }
        rows[^1] = new("計", data.Total.Months.Append(data.Total.Annual).Select(FormatAmount).ToArray());
        return new(rows, CategoryScope: scope);

        Dictionary<Guid, string> Names() =>
            api.CachedCategories(ledgerId)?.Categories.ToDictionary(c => c.CategoryId, c => c.Name) ?? [];
    }

    private async Task<AnnualReportTable> LoadBalancesAsync(CancellationToken token)
    {
        var data = await api.GetBalanceReportAsync(ledgerId, AppliedYear, OwnerPersonId, Filters.Valuation, token);
        token.ThrowIfCancellationRequested();
        var myself = api.LedgerPermissions(ledgerId)?.MyPersonId;
        var rows = data.PaymentMethods.Select(method => new ReportTableRow(method.Name,
            Cells(method.Months, method.YearOverYear, false), method.OwnerPersonId == myself ? null : method.OwnerName)).Append(
                new("計", Cells(data.Total.Months, data.Total.YearOverYear, true))).ToArray();
        return new(rows, data.ComparisonMonth);

        static string[] Cells(BalanceReportCell[] months, BalanceReportCell change, bool total) =>
            months.Append(change).Select(cell => FormatAmount(cell.Amount) + (cell.Source switch
            {
                "estimated" => total ? "（推算含む）" : "（推算）",
                "carried" => total ? "（繰越含む）" : "（繰越）",
                "estimated_and_carried" => "（推算・繰越含む）",
                _ => ""
            })).ToArray();
    }

    private static string FormatAmount(long? amount) => amount?.ToString("N0", CultureInfo.CurrentCulture) ?? "—";

    public void Dispose()
    {
        disposed = true;
        CloseBreakdown();
        pending?.Cancel();
        Report = null;
        Table = null;
    }
}
