using System.Globalization;
using System.Net;
using CommunityToolkit.Mvvm.ComponentModel;
using Monetail.Domain.Masters;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Receipts;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Lists;
using Monetail.Windows.Presentation.Workspace;

namespace Monetail.Windows.Presentation.Reports;

/// <summary>確定年・支払者は記録と共有する。画面の寿命を越えて表・取得要求は保持しない。</summary>
public sealed class CashFlowViewModel(Guid ledgerId, MonetailApiClient api, ReceiptSearchState shared) : ObservableObject, IDisposable
{
    private CancellationTokenSource? pending;
    private bool disposed, readingPeople;
    private string yearText = Format(shared.Month.Year);
    private string? yearError;
    private Exception? failure;
    private CashFlowInfo? report;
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
        CashFlowRequestException reportError => reportError.StatusCode,
        LedgerRequestException ledgerError => ledgerError.StatusCode,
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
        return clear;
    }

    public Task MastersChangedAsync()
    {
        if (disposed || readingPeople) return Task.CompletedTask;
        var permissions = api.LedgerPermissions(ledgerId);
        if (permissions is not { CurrentRole: not null })
        {
            // 確認不能と参加解除の確定を区別する。確認GET実行中なら、その結果を取得元で扱う。
            Report = null;
            if (pending is null)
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
        pending?.Cancel();
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(token);
        pending = wait;
        Report = null; Failure = null; readingPeople = true;
        OnPropertyChanged(nameof(IsLoading));
        try
        {
            // 以前の参加確認が失敗した場合だけ個別GETをやり直す。未確認のままマスタを使わない。
            if (api.LedgerPermissions(ledgerId) is null)
                await api.GetLedgerAsync(ledgerId, wait.Token);
            var people = await api.GetCashFlowPeopleAsync(ledgerId, wait.Token);
            wait.Token.ThrowIfCancellationRequested();
            readingPeople = false;
            RefreshOwners(people);
            var result = await api.GetCashFlowAsync(ledgerId, AppliedYear, OwnerPersonId, wait.Token);
            wait.Token.ThrowIfCancellationRequested();
            Report = result;
        }
        catch (Exception) when (wait.IsCancellationRequested) { }
        catch (Exception error) when (error is CashFlowRequestException || RecordReadError.Classify(error) != ReadFailure.Unhandled)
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

    public void Dispose()
    {
        disposed = true;
        pending?.Cancel();
        Report = null;
    }
}
