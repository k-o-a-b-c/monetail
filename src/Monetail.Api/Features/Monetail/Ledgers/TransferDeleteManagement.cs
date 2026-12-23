using Microsoft.EntityFrameworkCore;
using Monetail.Authentication;
using Monetail.Api.Features.Monetail.Operations;
using Monetail.Api.Features.Monetail.Transfers;

namespace Monetail.Api.Features.Monetail.Ledgers;

public sealed partial class LedgerManagementService
{
    public Task<object> DeleteTransferAsync(Guid ledger, Guid id, Guid requestId, Guid revision, CurrentSession actor, CancellationToken token)
    {
        var owners = new HashSet<Guid>();
        bool Permission(LedgerMember member) => CanWriteRecord(member, owners);
        return InLedgerAsync(ledger, actor, Permission, async _ =>
        {
            var hash = OperationRequest.Hash(ledger.ToString("N"), id.ToString("N"), revision.ToString("N"));
            // 成功再送は、削除済み対象の所有権を根拠にせず現在の参加・ロールで確認する。
            if (await PreviousAsync(requestId, "transfer.delete", hash, actor, token) is not null) return new object();
            var row = await context.Set<LedgerTransfer>().AsNoTracking().SingleOrDefaultAsync(row => row.LedgerId == ledger && row.Id == id, token) ?? throw Missing();
            await ReceiptPaymentAccessAsync(ledger, row.FromPaymentMethodId, owners, actor, token);
            await ReceiptPaymentAccessAsync(ledger, row.ToPaymentMethodId, owners, actor, token);
            if (row.Revision != revision) throw await TransferConflictAsync(ledger, id, owners, actor, token);
            var count = await context.Set<LedgerTransfer>().Where(row => row.LedgerId == ledger && row.Id == id && row.Revision == revision).ExecuteDeleteAsync(token);
            if (count != 1) throw await TransferConflictAsync(ledger, id, owners, actor, token);
            Record(requestId, "transfer.delete", hash, id, actor);
            await context.SaveChangesAsync(token);
            // 初回削除では成功記録INSERT後も両側の現在の所有権を照合し、確定前の変化を戻す。
            await ReceiptPaymentAccessAsync(ledger, row.FromPaymentMethodId, owners, actor, token);
            await ReceiptPaymentAccessAsync(ledger, row.ToPaymentMethodId, owners, actor, token);
            return new object();
        }, token);
    }
}
