using Monetail.Domain.Ledgers;
using Monetail.Domain.Masters;
using Microsoft.EntityFrameworkCore;
using Monetail.Authentication;
using Monetail.Api.Features.Monetail.Operations;
using Monetail.Api.Features.Monetail.Transfers;

namespace Monetail.Api.Features.Monetail.Ledgers;

public sealed partial class LedgerManagementService
{
    public Task<object> CreateTransferAsync(Guid ledger, LedgerPayload payload, CurrentSession actor, CancellationToken token)
    {
        var owners = new HashSet<Guid>();
        bool Permission(LedgerMember member) => member.Role == LedgerRole.Admin || member.Role == LedgerRole.Editor && owners.All(owner => owner == member.PersonId);
        return InLedgerAsync(ledger, actor, Permission, async _ =>
        {
            var input = TransferCreateInput.Decode(payload);
            var hash = OperationRequest.Hash(ledger.ToString("N"), input.Canonical());
            var previous = await PreviousAsync(input.RequestId, "transfer.create", hash, actor, token);
            if (previous is not null)
                return new TransferCreatedResult(previous.ResultId);
            await ReceiptPaymentAccessAsync(ledger, input.FromPaymentMethodId, owners, actor, token);
            await ReceiptPaymentAccessAsync(ledger, input.ToPaymentMethodId, owners, actor, token);
            var amount = input.ValidateValues();
            await ValidateTransferPeriodsAsync(ledger, input, token);
            await RequireMemberAsync(ledger, actor, Permission, token);
            var id = Guid.CreateVersion7(); var now = Now;
            context.Add(new LedgerTransfer
            {
                LedgerId = ledger, Id = id, TransactionAt = input.TransactionAt, Name = input.Name,
                FromPaymentMethodId = input.FromPaymentMethodId, ToPaymentMethodId = input.ToPaymentMethodId,
                Amount = amount, Memo = input.Memo, Revision = Version(),
                CreatedByAuthUserId = actor.AuthUserId, UpdatedByAuthUserId = actor.AuthUserId,
                CreatedAtUtc = now, UpdatedAtUtc = now
            });
            await context.SaveChangesAsync(token);
            Record(input.RequestId, "transfer.create", hash, id, actor); await context.SaveChangesAsync(token);
            // 記録INSERTによる変化も含め、確定前に最新の本人対応・所有者・期間を取り直す。
            await ReceiptPaymentAccessAsync(ledger, input.FromPaymentMethodId, owners, actor, token);
            await ReceiptPaymentAccessAsync(ledger, input.ToPaymentMethodId, owners, actor, token);
            await ValidateTransferPeriodsAsync(ledger, input, token);
            return new TransferCreatedResult(id);
        }, token);
    }

    private async Task ValidateTransferPeriodsAsync(Guid ledger, TransferCreateInput input, CancellationToken token)
    {
        var day = DateOnly.FromDateTime(input.TransactionAt);
        foreach (var (id, field) in new[] { (input.FromPaymentMethodId, "fromPaymentMethodId"), (input.ToPaymentMethodId, "toPaymentMethodId") })
        {
            var payment = await context.Set<LedgerPaymentMethod>().AsNoTracking().SingleOrDefaultAsync(row => row.LedgerId == ledger && row.Id == id, token) ?? throw Missing();
            var person = await context.Set<LedgerPerson>().AsNoTracking().SingleOrDefaultAsync(row => row.LedgerId == ledger && row.Id == payment.OwnerPersonId, token) ?? throw Missing();
            if (!ValidityPeriod.Contains(day, payment.ValidFrom, payment.ValidTo) || !ValidityPeriod.Contains(day, person.ValidFrom, person.ValidTo))
                throw LedgerPayload.Bad("取引日に有効な支払方法・所有人物を指定してください。", field);
        }
    }
}
