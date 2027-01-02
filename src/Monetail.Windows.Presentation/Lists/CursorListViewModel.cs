using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Monetail.Windows.Presentation.Lists;

/// <summary>行と選択、カーソル取得の寿命を所有する。検索条件と通信契約は派生VMに残す。</summary>
public abstract partial class CursorListViewModel<TItem, TKey> : ObservableObject, IRecordListState, IDisposable
    where TItem : class where TKey : struct, IEquatable<TKey>
{
    public bool HasStarted => HasQuery;
    public ListViewportPosition ViewPosition { get; set; }
    private readonly ObservableCollection<TItem> rows = [];
    private ReadOnlyObservableCollection<TItem>? readOnlyRows;
    public ReadOnlyObservableCollection<TItem> Rows => readOnlyRows ??= new(rows);
    private TItem? selectedItem;
    public TItem? SelectedItem
    {
        get => selectedItem;
        set
        {
            if (SetProperty(ref selectedItem, value))
                SelectionChanged();
        }
    }
    protected virtual void SelectionChanged()
    {
    }
    protected abstract bool HasQuery
    {
        get;
    }
    protected abstract TKey RowId(TItem row);
    protected TKey? SelectionAfterLoad { get; private set; }
    private bool showSavedSelection;
    protected TKey? PendingSavedTarget => showSavedSelection ? SelectionAfterLoad : null;
    public bool IsFindingSaved => showSavedSelection && SelectionAfterLoad is not null && IsLoading;
    protected abstract Task<CursorPage<TItem>> LoadPageAsync(string? cursor, CancellationToken token);
    protected abstract ReadFailure ClassifyFailure(Exception error);
    public abstract string ErrorText
    {
        get;
    }
    public bool IsLoading
    {
        get; private set;
    }
    public bool HasLoaded
    {
        get; private set;
    }
    public bool IsInitialLoading => IsLoading && !HasLoaded;
    public bool IsContinuationLoading => IsLoading && HasLoaded;
    public Exception? Failure
    {
        get; private set;
    }
    public bool IsInitialFailure => Failure is not null && !HasLoaded;
    public bool IsContinuationFailure => Failure is not null && HasLoaded;
    public string? NextCursor
    {
        get; private set;
    }
    public int AutomaticFillCount
    {
        get; private set;
    }
    public bool ViewportFilled
    {
        get; private set;
    }
    private HashSet<TKey>? shownIds;
    private bool appendedNoRows;
    protected virtual bool UsesViewport => true;
    public bool CanContinue => HasLoaded && !IsLoading && Failure is null && NextCursor is not null &&
        (!UsesViewport || (ViewportFilled ? appendedNoRows : AutomaticFillCount >= 2));
    internal bool NeedsResume => !IsLoading && Failure is null && HasQuery && (interruptedRead is not null || !HasLoaded);
    internal event Action<bool>? ReadCompleted;
    public bool CanRetry => Failure is not null && !IsLoading;
    public bool IsEmpty => HasLoaded && Rows.Count == 0 && Failure is null && !IsLoading;
    private CancellationTokenSource? cancellation;
    private long generation;
    private bool recoveredCursor, suspended;
    private sealed record PendingRead(bool Append, bool AutomaticFill);
    private PendingRead? activeRead, interruptedRead;

    protected void ResetPages(TKey? selectAfterLoad = null, bool showSaved = false)
    {
        Stop(false, false);
        suspended = false;
        ClearRows();
        ViewPosition = default;
        Failure = null;
        ViewportFilled = false;
        recoveredCursor = false;
        SelectionAfterLoad = selectAfterLoad;
        showSavedSelection = showSaved;
    }
    protected void ClearRows()
    {
        // 実行中の参加確認は取り消さず、捨てた行に対応する続き位置も破棄する。
        NextCursor = null;
        HasLoaded = false;
        AutomaticFillCount = 0;
        shownIds = null;
        appendedNoRows = false;
        rows.Clear();
        SelectedItem = default;
    }
    // 別画面で変更された一覧は、元の検索条件のまま再表示時に一度だけ先頭から取得する。
    internal void InvalidateForReturn()
    {
        ResetPages(SelectedItem is { } selected ? RowId(selected) : SelectionAfterLoad);
        Suspend();
    }

    public void Suspend() => Stop(true, true);
    private void Stop(bool remember, bool notify)
    {
        var wasLoading = IsLoading;
        if (!remember)
            interruptedRead = null;
        else if (wasLoading)
            interruptedRead = activeRead;
        generation++;
        suspended = true;
        cancellation?.Cancel();
        cancellation?.Dispose();
        cancellation = null;
        activeRead = null;
        IsLoading = false;
        if (notify && wasLoading)
            NotifyState();
    }
    public async Task ObserveViewportAsync(int lastVisible, bool filled, bool userScrolled, CancellationToken token = default)
    {
        if (!UsesViewport)
            return;
        if (ViewportFilled != filled)
        {
            ViewportFilled = filled;
            OnPropertyChanged(nameof(ViewportFilled));
            OnPropertyChanged(nameof(CanContinue));
            ContinueCommand.NotifyCanExecuteChanged();
        }
        if (suspended || !HasLoaded || IsLoading || Failure is not null || NextCursor is null)
            return;
        if (userScrolled)
        {
            if (lastVisible >= 0 && Rows.Count - 1 - lastVisible <= 20)
                await ReadAsync(true, token);
        }
        else if (!filled && AutomaticFillCount < 2)
            await ReadAsync(true, token, automaticFill: true);
    }
    [RelayCommand(CanExecute = nameof(CanContinue))]
    public Task ContinueAsync(CancellationToken token = default) => CanContinue ? ReadAsync(true, token) : Task.CompletedTask;
    [RelayCommand(CanExecute = nameof(CanRetry))]
    public Task RetryAsync(CancellationToken token = default) => Failure is null ? Task.CompletedTask
        : ReadAsync(HasLoaded, token);
    public Task ResumeAsync(CancellationToken token = default)
    {
        if (IsLoading)
            return Task.CompletedTask;
        suspended = false;
        if (!NeedsResume)
            return Task.CompletedTask;
        if (interruptedRead is { } pending)
        {
            interruptedRead = null;
            return ReadAsync(pending.Append, token, pending.AutomaticFill);
        }
        return ReadAsync(false, token);
    }
    protected async Task ReadAsync(bool append, CancellationToken token, bool automaticFill = false)
    {
        if (suspended || IsLoading || !HasQuery || append && NextCursor is null)
            return;
        var epoch = generation;
        bool? outcome = null;
        cancellation?.Dispose();
        cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var ct = cancellation.Token;
        activeRead = new(append, automaticFill);
        IsLoading = true;
        Failure = null;
        NotifyState();
        try
        {
            while (true)
            {
                var cursor = append ? NextCursor : null;
                try
                {
                    activeRead = new(append, automaticFill && append);
                    var page = await LoadPageAsync(cursor, ct);
                    if (epoch != generation || ct.IsCancellationRequested)
                        return;
                    // 復帰した補充も成功時に一度だけ数え、カーソル復旧の先頭ページは数えない。
                    if (automaticFill && append)
                        AutomaticFillCount++;
                    var previousCount = rows.Count;
                    if (append)
                        shownIds ??= rows.Select(RowId).ToHashSet();
                    foreach (var row in page.Rows)
                    {
                        if (!append || shownIds!.Add(RowId(row)))
                            rows.Add(row);
                    }
                    appendedNoRows = append && rows.Count == previousCount;
                    NextCursor = page.NextCursor;
                    HasLoaded = true;
                    if (SelectionAfterLoad is TKey id)
                    {
                        SelectedItem = rows.FirstOrDefault(row => RowId(row).Equals(id));
                        SelectionAfterLoad = null;
                    }
                    outcome = true;
                    return;
                }
                catch (Exception error) when (ClassifyFailure(error) != ReadFailure.Unhandled)
                {
                    if (epoch != generation || ct.IsCancellationRequested)
                        return;
                    var failure = ClassifyFailure(error);
                    if (failure == ReadFailure.Failure)
                    {
                        Failure = error;
                        outcome = false;
                        return;
                    }
                    ClearRows();
                    if (recoveredCursor || cursor is null)
                    {
                        Failure = error;
                        outcome = false;
                        return;
                    }
                    recoveredCursor = true;
                    append = false;
                    activeRead = new(false, false);
                    NotifyState();
                }
            }
        }
        catch (OperationCanceledException) when (epoch != generation || ct.IsCancellationRequested)
        {
        }
        finally
        {
            if (epoch == generation)
            {
                IsLoading = false;
                activeRead = null;
                if (outcome is bool succeeded)
                    ReadCompleted?.Invoke(succeeded);
                NotifyState();
            }
        }
    }
    protected virtual void NotifyState()
    {
        foreach (var name in new[] { nameof(IsLoading), nameof(HasLoaded), nameof(IsInitialLoading), nameof(IsContinuationLoading),
            nameof(Failure), nameof(IsInitialFailure), nameof(IsContinuationFailure), nameof(NextCursor), nameof(AutomaticFillCount),
            nameof(ViewportFilled), nameof(CanContinue), nameof(CanRetry), nameof(IsEmpty), nameof(ErrorText), nameof(IsFindingSaved) })
            OnPropertyChanged(name);
        RetryCommand.NotifyCanExecuteChanged();
        ContinueCommand.NotifyCanExecuteChanged();
    }
    public void Dispose()
    {
        Stop(false, false);
        // 退避はSuspend、破棄はDispose。nullのバインド更新だけでは古い表示行が残り得る。
        ClearRows();
    }
}

/// <summary>通信DTOではなく、表示行と不透明な次カーソルだけを受け取る。</summary>
public sealed record CursorPage<TItem>(IEnumerable<TItem> Rows, string? NextCursor);

public enum ReadFailure
{
    Unhandled, Failure, InvalidCursor
}
