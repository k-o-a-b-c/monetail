using Microsoft.EntityFrameworkCore;
using Monetail.Authentication;
using Monetail.Api.Features.Monetail.Operations;
using Monetail.Api.Features.Monetail.Transfers;

namespace Monetail.Api.Features.Monetail.Ledgers;

public sealed partial class LedgerManagementService
{
    public Task<object> DeleteTransferAsync(Guid ledger, Guid id, Guid requestId, Guid revision, CurrentSession actor, CancellationToken token)
    {
        return InLedgerAsync(ledger, actor, CanWriteRecords, async member =>
        {
            var hash = OperationRequest.Hash(ledger.ToString("N"), id.ToString("N"), revision.ToString("N"));
            // 成功再送は、削除済み対象の所有権を根拠にせず現在の参加・ロールで確認する。
            if (await PreviousAsync(requestId, "transfer.delete", hash, actor, token) is not null) return new object();
            var row = await context.Set<LedgerTransfer>().AsNoTracking().SingleOrDefaultAsync(row => row.LedgerId == ledger && row.Id == id, token) ?? throw Missing();
            var payments = await RecordPaymentsAsync(ledger, token, row.FromPaymentMethodId, row.ToPaymentMethodId);
            RequireRecordPayment(payments, row.FromPaymentMethodId, member);
            RequireRecordPayment(payments, row.ToPaymentMethodId, member);
            if (row.Revision != revision) throw Conflict();
            var count = await context.Set<LedgerTransfer>().Where(row => row.LedgerId == ledger && row.Id == id && row.Revision == revision).ExecuteDeleteAsync(token);
            if (count != 1) throw await TransferWriteMissAsync(ledger, id, token);
            Record(requestId, "transfer.delete", hash, id, actor);
            await context.SaveChangesAsync(token);
            return new object();
        }, token);
    }
}
