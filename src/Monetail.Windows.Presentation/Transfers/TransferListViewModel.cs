using Monetail.Windows.Presentation.Lists;
using CommunityToolkit.Mvvm.Input;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;

namespace Monetail.Windows.Presentation.Transfers;

/// <summary>振替一覧の行・選択・取得世代を一元管理する。WinUIの観測値だけを受け取る。</summary>
public sealed partial class TransferListViewModel(
    Func<TransferListQuery, CancellationToken, Task<TransferListInfo>> load,
    RecordSearchState search,
    Func<Guid, string> paymentName) : CursorListViewModel<TransferListItem, Guid>
{
    protected override void SelectionChanged() => OnPropertyChanged(nameof(SelectedTransferId));
    public Guid? SelectedTransferId => SelectedItem?.TransferId;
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
    public event Func<Guid?, Task>? OpenRequested;
    // 旧入力要求の取消後、古いTaskが完了する前でもWindowの入口ガードを通して再操作できる。
    [RelayCommand(CanExecute = nameof(CanRegister), AllowConcurrentExecutions = true)]
    private Task RegisterAsync() => OpenRequested?.Invoke(null) ?? Task.CompletedTask;
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task EditAsync(Guid transferId) => OpenRequested?.Invoke(transferId) ?? Task.CompletedTask;
    public void RefreshNames()
    {
        foreach (var row in Rows)
            row.RefreshName();
    }
    public override string ErrorText => RecordReadError.Describe(Failure, (Failure as TransferRequestException)?.StatusCode);
    internal TransferListQuery? Conditions { get; private set; }
    protected override bool HasQuery => Conditions is not null;
    public Task StartAsync(TransferListQuery query, CancellationToken token = default, bool keepSelection = false) =>
        PendingSavedTarget is Guid id && query == Conditions
            ? ReadSavedMonthAsync(query, id, token)
            : StartReadAsync(query, token, keepSelection && query == Conditions ? SelectedTransferId ?? SelectionAfterLoad : null);

    private Task StartReadAsync(TransferListQuery query, CancellationToken token, Guid? selectAfterLoad = null, bool showSaved = false)
    {
        ResetPages(selectAfterLoad, showSaved);
        Conditions = new(query.Month, query.OwnerPersonId, query.PaymentMethodId, query.Q);
        return ReadAsync(false, token);
    }

    public Task ShowDeletedAsync(CancellationToken token = default) => StartReadAsync(search.TransferQuery(), token);

    public Task ShowSavedAsync(Guid transferId, CancellationToken token = default) =>
        ReadSavedMonthAsync(search.TransferQuery(), transferId, token);

    private Task ReadSavedMonthAsync(TransferListQuery query, Guid id, CancellationToken token)
    {
        if (query.Month == "all") throw new ArgumentException("保存した振替の取引月が必要です。", nameof(query));
        return StartReadAsync(query, token, id, showSaved: true);
    }

    protected override Guid RowId(TransferListItem row) => row.TransferId;
    protected override async Task<CursorPage<TransferListItem>> LoadPageAsync(string? cursor, CancellationToken token)
    {
        var query = Conditions!;
        var page = await load(new(query.Month, query.OwnerPersonId, query.PaymentMethodId, query.Q, cursor), token);
        return new(page.Transfers.Select(row => new TransferListItem(row, paymentName)), page.NextCursor);
    }
    protected override ReadFailure ClassifyFailure(Exception error) => error is TransferRequestException request
        ? RecordReadError.ClassifyRequest(request.StatusCode, request.Code)
        : RecordReadError.Classify(error);
}
