using Monetail.Windows.Client.Ledgers;

namespace Monetail.Windows.Presentation.Workspace;

public sealed partial class RecordHomeViewModel
{
    private enum ReadState { Unrelated, Pending, Failed }

    // 確定済みの書込は保持しない。必要だった一覧の読取結果を、同じ適用条件で復旧するまで保持する。
    private sealed record WriteRefresh(ReceiptListQuery ReceiptQuery, TransferListQuery TransferQuery,
        bool Deleted, ReadState Receipt, ReadState Transfer, ReadState Balance);
    private WriteRefresh? writeRefresh;

    public string? WriteNotice => writeRefresh is { } refresh &&
        (refresh.Receipt == ReadState.Failed || refresh.Transfer == ReadState.Failed || refresh.Balance == ReadState.Failed)
        ? refresh.Deleted ? "削除しました。一覧を更新できませんでした" : "保存しました。一覧を更新できませんでした"
        : null;

    private void ObserveWriteRefresh()
    {
        Receipts.ReadCompleted += ReceiptReadCompleted;
        Transfers.ReadCompleted += TransferReadCompleted;
        Balances.ReadCompleted += BalanceReadCompleted;
    }

    private void BeginWriteRefresh(RecordKind written, bool deleted)
    {
        ClearChangedWriteRefresh();
        var receipt = Search.Receipts.Query();
        var transfer = Search.TransferQuery();
        SetWriteRefresh(new(receipt, transfer, deleted,
            NextRead(writeRefresh?.Receipt, written == RecordKind.Receipt || receipt != Receipts.Conditions || Receipts.NeedsResume),
            NextRead(writeRefresh?.Transfer, written == RecordKind.Transfer || transfer != Transfers.Conditions || Transfers.NeedsResume),
            NextRead(writeRefresh?.Balance, written == RecordKind.Balance || Search.BalanceQuery() != Balances.Conditions || Balances.NeedsResume)));
    }

    // 同じ条件では、直前の書込に伴う一覧の失敗も、実際に取得成功するまでは残す。
    private static ReadState NextRead(ReadState? current, bool required) =>
        current is ReadState.Failed or ReadState.Pending ? current.Value : required ? ReadState.Pending : ReadState.Unrelated;

    private void ClearChangedWriteRefresh()
    {
        if (writeRefresh is { } refresh &&
            (refresh.ReceiptQuery != Search.Receipts.Query() || refresh.TransferQuery != Search.TransferQuery()))
            SetWriteRefresh(null);
    }

    private void ReceiptReadCompleted(bool success)
    {
        if (writeRefresh is { Receipt: not ReadState.Unrelated } refresh)
            SetWriteRefresh(refresh with { Receipt = success ? ReadState.Unrelated : ReadState.Failed });
    }

    private void TransferReadCompleted(bool success)
    {
        if (writeRefresh is { Transfer: not ReadState.Unrelated } refresh)
            SetWriteRefresh(refresh with { Transfer = success ? ReadState.Unrelated : ReadState.Failed });
    }

    private void BalanceReadCompleted(bool success)
    {
        if (writeRefresh is { Balance: not ReadState.Unrelated } refresh)
            SetWriteRefresh(refresh with { Balance = success ? ReadState.Unrelated : ReadState.Failed });
    }

    private void SetWriteRefresh(WriteRefresh? next)
    {
        var previous = WriteNotice;
        writeRefresh = next is { Receipt: ReadState.Unrelated, Transfer: ReadState.Unrelated, Balance: ReadState.Unrelated } ? null : next;
        if (previous != WriteNotice)
            OnPropertyChanged(nameof(WriteNotice));
    }
}
