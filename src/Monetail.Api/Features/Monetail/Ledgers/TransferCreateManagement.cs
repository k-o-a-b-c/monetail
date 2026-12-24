using Monetail.Domain.Masters;
using Microsoft.EntityFrameworkCore;
using Monetail.Authentication;
using Monetail.Api.Features.Monetail.Operations;
using Monetail.Api.Features.Monetail.Transfers;

namespace Monetail.Api.Features.Monetail.Ledgers;

public sealed partial class LedgerManagementService
{
    internal Task<object> CreateTransferAsync(Guid ledger, LedgerPayload payload, BusinessRequestId requestKey, CurrentSession actor, CancellationToken token)
    {
        var owners = new HashSet<Guid>();
        bool Permission(LedgerMember member) => CanWriteRecord(member, owners);
        return InLedgerAsync(ledger, actor, Permission, async _ =>
        {
            var input = TransferCreateInput.Decode(payload, requestKey);
            var hash = OperationRequest.Hash(ledger.ToString("N"), input.Canonical());
            var previous = await PreviousAsync(input.RequestId, "transfer.create", hash, actor, token);
            if (previous is not null)
                return new TransferCreatedResult(previous.ResultId);
            await ReceiptPaymentAccessAsync(ledger, input.FromPaymentMethodId, owners, actor, token, "fromPaymentMethodId");
            await ReceiptPaymentAccessAsync(ledger, input.ToPaymentMethodId, owners, actor, token, "toPaymentMethodId");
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
            await ReceiptPaymentAccessAsync(ledger, input.FromPaymentMethodId, owners, actor, token, "fromPaymentMethodId");
            await ReceiptPaymentAccessAsync(ledger, input.ToPaymentMethodId, owners, actor, token, "toPaymentMethodId");
            await ValidateTransferPeriodsAsync(ledger, input, token);
            return new TransferCreatedResult(id);
        }, token);
    }

    private async Task ValidateTransferPeriodsAsync(Guid ledger, TransferCreateInput input, CancellationToken token, LedgerTransfer? old = null)
    {
        var day = DateOnly.FromDateTime(input.TransactionAt);
        foreach (var (id, saved, field) in new[] { (input.FromPaymentMethodId, old?.FromPaymentMethodId, "fromPaymentMethodId"), (input.ToPaymentMethodId, old?.ToPaymentMethodId, "toPaymentMethodId") })
        {
            var payment = await context.Set<LedgerPaymentMethod>().AsNoTracking().SingleOrDefaultAsync(row => row.LedgerId == ledger && row.Id == id, token) ?? throw MissingInputReference(field);
            var person = await context.Set<LedgerPerson>().AsNoTracking().SingleOrDefaultAsync(row => row.LedgerId == ledger && row.Id == payment.OwnerPersonId, token) ?? throw MissingInputReference(field);
            if (!PaymentMethodAvailability.IsActiveOn(day, (payment.ValidFrom, payment.ValidTo), (person.ValidFrom, person.ValidTo)))
                throw MasterValueError(field, old?.TransactionAt.Date == input.TransactionAt.Date && saved == id,
                    "取引日に有効な支払方法・所有人物を指定してください。");
        }
    }
}
