using Monetail.Windows.Authentication;
using Monetail.Windows.Presentation.Lists;
using CommunityToolkit.Mvvm.Input;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;

namespace Monetail.Windows.Presentation.Receipts;

/// <summary>一覧の行・選択・取得世代を一元管理し、WinUIの可視範囲だけを受け取る。</summary>
public sealed partial class ReceiptListViewModel(
    Func<ReceiptListQuery, CancellationToken, Task<ReceiptListInfo>> load,
    RecordSearchState search,
    Func<Guid, string> paymentName) : CursorListViewModel<ReceiptListItem>
{
    protected override void SelectionChanged() => OnPropertyChanged(nameof(SelectedReceiptId));
    public Guid? SelectedReceiptId => SelectedItem?.ReceiptId;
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
    // 取消済みの旧入力GETが未完了でも再度開けるよう、実際の二重起動はWindowの入口ガードで防ぐ。
    [RelayCommand(CanExecute = nameof(CanRegister), AllowConcurrentExecutions = true)]
    private Task RegisterAsync() => OpenRequested?.Invoke(null) ?? Task.CompletedTask;
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task EditAsync(Guid receiptId) => OpenRequested?.Invoke(receiptId) ?? Task.CompletedTask;
    public string PaymentDisplayName(Guid id) => paymentName(id);
    public void RefreshNames()
    {
        foreach (var row in Rows)
            row.RefreshName();
    }
    public override string ErrorText => Failure switch
    {
        ApiConnectionException { SizeFailure: ResponseSizeFailure.FixedResponse } => "取得データ量が上限を超えています。",
        ApiConnectionException { SizeFailure: ResponseSizeFailure.SearchResult } => "取得データ量が上限を超えています。検索条件を絞り込んでください。",
        ReceiptRequestException { StatusCode: HttpStatusCode.NotFound } => "この家計簿は開けません。参加状態を確認してください。",
        ReceiptRequestException { StatusCode: HttpStatusCode.Forbidden } => "この操作を行う権限がありません。",
        ReceiptRequestException { StatusCode: HttpStatusCode.ServiceUnavailable } => "サーバーが一時的に利用できません。",
        ReceiptRequestException { StatusCode: HttpStatusCode.TooManyRequests } => "操作回数の上限に達しました。しばらく待って再試行してください。",
        PeopleRequestException or PaymentMethodRequestException => "マスタ情報を取得できませんでした。参加状態と権限を確認してください。",
        _ => RecordReadError.Describe(Failure)
    };
    internal ReceiptListQuery? Conditions { get; private set; }
    protected override bool HasQuery => Conditions is not null;
    public Task StartAsync(ReceiptListQuery query, CancellationToken token = default, bool keepSelection = false) =>
        PendingSavedTarget is Guid id && query == Conditions
            ? ReadSavedMonthAsync(query, id, token)
            : StartReadAsync(query, token, keepSelection && query == Conditions ? SelectedReceiptId ?? SelectionAfterLoad : null);

    private Task StartReadAsync(ReceiptListQuery query, CancellationToken token, Guid? selectAfterLoad = null, bool showSaved = false)
    {
        ResetPages(selectAfterLoad, showSaved);
        Conditions = new(query.Month, query.OwnerPersonId, query.PaymentMethodId, query.Q);
        return ReadAsync(false, token);
    }

    public Task ShowDeletedAsync(CancellationToken token = default) => StartReadAsync(search.Receipts.Query(), token);

    public Task ShowSavedAsync(Guid receiptId, CancellationToken token = default) =>
        ReadSavedMonthAsync(search.Receipts.Query(), receiptId, token);

    private Task ReadSavedMonthAsync(ReceiptListQuery query, Guid id, CancellationToken token)
    {
        if (query.Month == "all") throw new ArgumentException("保存したレシートの取引月が必要です。", nameof(query));
        return StartReadAsync(query, token, id, showSaved: true);
    }

    protected override Guid RowId(ReceiptListItem row) => row.ReceiptId;
    protected override async Task<CursorPage<ReceiptListItem>> LoadPageAsync(string? cursor, CancellationToken token)
    {
        var query = Conditions!;
        var page = await load(new(query.Month, query.OwnerPersonId, query.PaymentMethodId, query.Q, cursor), token);
        return new(page.Receipts.Select(row => new ReceiptListItem(row, paymentName)), page.NextCursor);
    }
    protected override ReadFailure ClassifyFailure(Exception error) => error switch
    {
        ReceiptRequestException { StatusCode: HttpStatusCode.BadRequest, Code: "invalid_cursor" } => ReadFailure.InvalidCursor,
        ApiConnectionException or LedgerRequestException or ReceiptRequestException or AuthenticationRejectedException or AuthenticationContextChangedException
            or PeopleRequestException or PaymentMethodRequestException or CategoryRequestException or IOException or HttpRequestException
            or OperationCanceledException or UnauthorizedAccessException or CryptographicException or SocketException => ReadFailure.Failure,
        _ => ReadFailure.Unhandled
    };
}
