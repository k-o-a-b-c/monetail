using Monetail.Windows.Client.Ledgers;

namespace Monetail.Windows.Presentation.Workspace;

public sealed partial class RecordHomeViewModel
{
    private enum ReadState { Unrelated, Pending, Failed }

    // 確定済みの書込は保持しない。今回必要だった一覧の読取結果だけを、その適用条件に結び付ける。
    private sealed record WriteRefresh(ReceiptListQuery ReceiptQuery, TransferListQuery TransferQuery,
        bool Deleted, ReadState Receipt, ReadState Transfer);
    private WriteRefresh? writeRefresh;

    public string? WriteNotice => writeRefresh is { } refresh &&
        (refresh.Receipt == ReadState.Failed || refresh.Transfer == ReadState.Failed)
        ? refresh.Deleted ? "削除しました。一覧を更新できませんでした" : "保存しました。一覧を更新できませんでした"
        : null;

    private void ObserveWriteRefresh()
    {
        Receipts.ReadCompleted += ReceiptReadCompleted;
        Transfers.ReadCompleted += TransferReadCompleted;
    }

    private void BeginTransferRefresh(bool deleted)
    {
        var receipt = Search.Receipts.Query();
        var readReceipt = receipt != Receipts.Conditions || Receipts.NeedsResume;
        SetWriteRefresh(new(receipt, Search.TransferQuery(), deleted,
            readReceipt ? ReadState.Pending : ReadState.Unrelated, ReadState.Pending));
    }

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

    private void SetWriteRefresh(WriteRefresh? next)
    {
        var previous = WriteNotice;
        writeRefresh = next is { Receipt: ReadState.Unrelated, Transfer: ReadState.Unrelated } ? null : next;
        if (previous != WriteNotice)
            OnPropertyChanged(nameof(WriteNotice));
    }
}
