using Microsoft.EntityFrameworkCore;
using Monetail.Authentication;
using Monetail.Api.Features.Monetail.Operations;
using Monetail.Api.Features.Monetail.Receipts;
using Monetail.Api.Features.Monetail.Transfers;

namespace Monetail.Api.Features.Monetail.Ledgers;

public sealed partial class LedgerManagementService
{
    internal Task<object> UpdateTransferAsync(Guid ledger, Guid id, LedgerPayload payload, BusinessRequestId requestKey, CurrentSession actor, CancellationToken token)
    {
        var owners = new HashSet<Guid>();
        bool Permission(LedgerMember member) => CanWriteRecord(member, owners);
        async Task Access(Guid from, Guid to, bool inputReference = false)
        {
            await ReceiptPaymentAccessAsync(ledger, from, owners, actor, token, inputReference ? "fromPaymentMethodId" : null);
            await ReceiptPaymentAccessAsync(ledger, to, owners, actor, token, inputReference ? "toPaymentMethodId" : null);
        }
        return InLedgerAsync(ledger, actor, Permission, async _ =>
        {
            var update = TransferUpdateInput.Decode(payload, requestKey);
            var input = update.Values;
            var hash = OperationRequest.Hash(ledger.ToString("N"), id.ToString("N"), update.Revision.ToString("N"), input.Canonical());
            if (await PreviousAsync(input.RequestId, "transfer.update", hash, actor, token) is not null)
                return new object();
            var old = await context.Set<LedgerTransfer>().AsNoTracking()
                .SingleOrDefaultAsync(row => row.LedgerId == ledger && row.Id == id, token) ?? throw Missing();
            await Access(old.FromPaymentMethodId, old.ToPaymentMethodId);
            await Access(input.FromPaymentMethodId, input.ToPaymentMethodId, inputReference: true);
            var amount = input.ValidateValues();
            if (old.Revision != update.Revision) throw await TransferConflictAsync(ledger, id, owners, actor, token);
            await ValidateTransferPeriodsAsync(ledger, input, token, old);
            await RequireMemberAsync(ledger, actor, Permission, token);
            var changed = old.TransactionAt != input.TransactionAt || old.Name != input.Name ||
                old.FromPaymentMethodId != input.FromPaymentMethodId || old.ToPaymentMethodId != input.ToPaymentMethodId ||
                old.Amount != amount || ReceiptPayload.NormalizeMemo(old.Memo) != input.Memo;
            if (changed)
            {
                var revision = Version(); var now = Now;
                var count = await context.Set<LedgerTransfer>().Where(row => row.LedgerId == ledger && row.Id == id && row.Revision == update.Revision)
                    .ExecuteUpdateAsync(set => set.SetProperty(row => row.TransactionAt, input.TransactionAt).SetProperty(row => row.Name, input.Name)
                        .SetProperty(row => row.FromPaymentMethodId, input.FromPaymentMethodId).SetProperty(row => row.ToPaymentMethodId, input.ToPaymentMethodId)
                        .SetProperty(row => row.Amount, amount).SetProperty(row => row.Memo, input.Memo).SetProperty(row => row.Revision, revision)
                        .SetProperty(row => row.UpdatedByAuthUserId, actor.AuthUserId).SetProperty(row => row.UpdatedAtUtc, now), token);
                if (count != 1) throw await TransferConflictAsync(ledger, id, owners, actor, token);
                Record(input.RequestId, "transfer.update", hash, id, actor); await context.SaveChangesAsync(token);
            }
            else
            {
                // 行をUPDATEせず、保存済み版が一致するときだけ成功記録を挿入する。
                var count = await context.Database.ExecuteSqlAsync($"""
                    INSERT INTO operation_requests(request_id,operation_type,actor_auth_user_id,request_hash,result_id,created_at_utc)
                    SELECT {input.RequestId},{"transfer.update"},{actor.AuthUserId},{hash},{id},{Now}
                    WHERE EXISTS(SELECT 1 FROM ledger_transfers WHERE ledger_id={ledger} AND id={id} AND revision={update.Revision})
                    """, token);
                if (count != 1) throw await TransferConflictAsync(ledger, id, owners, actor, token);
            }
            await Access(old.FromPaymentMethodId, old.ToPaymentMethodId);
            await Access(input.FromPaymentMethodId, input.ToPaymentMethodId, inputReference: true);
            await ValidateTransferPeriodsAsync(ledger, input, token, old);
            return new object();
        }, token);
    }

    private async Task<LedgerApiFault> TransferConflictAsync(Guid ledger, Guid id, HashSet<Guid> owners, CurrentSession actor, CancellationToken token)
    {
        var latest = await context.Set<LedgerTransfer>().AsNoTracking().Where(row => row.LedgerId == ledger && row.Id == id)
            .Select(row => new { row.FromPaymentMethodId, row.ToPaymentMethodId }).SingleOrDefaultAsync(token) ?? throw Missing();
        await ReceiptPaymentAccessAsync(ledger, latest.FromPaymentMethodId, owners, actor, token);
        await ReceiptPaymentAccessAsync(ledger, latest.ToPaymentMethodId, owners, actor, token);
        return Conflict();
    }
}
