using Monetail.Domain.Transfers;
using Monetail.Domain.Text;
using Monetail.Windows.Client.Transport;

namespace Monetail.Windows.Client.Ledgers;

public sealed record TransferSnapshot(DateTime TransactionAt, string Name, Guid FromPaymentMethodId, Guid ToPaymentMethodId, int Amount, string? Memo);
public enum TransferWriteOperation { Create, Update, Delete }

/// <summary>一操作の家計簿・対象・版・JSONを固定する。結果不明時は同じ要求を再送する。</summary>
public sealed class TransferWriteRequest
{
    public Guid RequestId { get; } = Guid.NewGuid();
    public Guid LedgerId { get; }
    public Guid? TransferId { get; }
    public Guid? Revision { get; }
    public TransferWriteOperation Operation { get; }
    internal byte[]? Body { get; }

    private TransferWriteRequest(Guid ledgerId, Guid? transferId, Guid? revision, TransferWriteOperation operation, TransferSnapshot? snapshot)
    {
        TransferQueries.Id(ledgerId, "ledgerId");
        if (transferId is Guid id) TransferQueries.Id(id, "transferId");
        if (revision is Guid version) TransferQueries.Id(version, "revision");
        LedgerId = ledgerId;
        TransferId = transferId;
        Revision = revision;
        Operation = operation;
        Body = snapshot is null ? null : SerializeBody(revision, snapshot);
    }

    public int BodyByteCount => Body?.Length ?? 0;
    public static int MeasureBody(Guid? revision, TransferSnapshot snapshot) => SerializeBody(revision, snapshot).Length;

    private static byte[] SerializeBody(Guid? revision, TransferSnapshot snapshot)
    {
        var memo = ValidateSnapshot(snapshot);
        var body = new Dictionary<string, object?>();
        if (revision is not null)
            body["revision"] = revision;
        body["transactionAt"] = snapshot.TransactionAt;
        body["name"] = SavedText.Normalize(snapshot.Name);
        body["fromPaymentMethodId"] = snapshot.FromPaymentMethodId;
        body["toPaymentMethodId"] = snapshot.ToPaymentMethodId;
        body["amount"] = snapshot.Amount;
        body["memo"] = memo;
        return TransferJson.Serialize(body);
    }

    public static TransferWriteRequest Create(Guid ledgerId, TransferSnapshot snapshot) => new(ledgerId, null, null, TransferWriteOperation.Create, snapshot ?? throw new ArgumentNullException(nameof(snapshot)));
    public static TransferWriteRequest Update(Guid ledgerId, Guid transferId, Guid revision, TransferSnapshot snapshot) => new(ledgerId, transferId, revision, TransferWriteOperation.Update, snapshot ?? throw new ArgumentNullException(nameof(snapshot)));
    public static TransferWriteRequest Delete(Guid ledgerId, Guid transferId, Guid revision) => new(ledgerId, transferId, revision, TransferWriteOperation.Delete, null);
    internal void CheckTarget(Guid ledgerId, TransferWriteOperation operation)
    {
        if (LedgerId != ledgerId || Operation != operation) throw new TransferInputException("requestId", "元の家計簿・操作の要求を使用してください。");
    }
    internal static string? ValidateSnapshot(TransferSnapshot snapshot)
    {
        static void Check(bool valid, string field)
        {
            if (!valid)
                throw new TransferInputException(field, "入力内容を確認してください。");
        }
        Check(snapshot.TransactionAt.Ticks % TimeSpan.TicksPerSecond == 0, "transactionAt");
        Check(SavedText.TryNormalize(snapshot.Name, required: true, out _), "name");
        TransferQueries.Id(snapshot.FromPaymentMethodId, "fromPaymentMethodId");
        TransferQueries.Id(snapshot.ToPaymentMethodId, "toPaymentMethodId");
        Check(TransferMovement.HasDistinctEndpoints(snapshot.FromPaymentMethodId, snapshot.ToPaymentMethodId), "toPaymentMethodId");
        Check(TransferMovement.IsValidAmount(snapshot.Amount), "amount");
        Check(SavedText.TryNormalize(snapshot.Memo, required: false, out var memo), "memo");
        return memo;
    }
}
