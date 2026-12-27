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
        return InLedgerAsync(ledger, actor, CanWriteRecords, async member =>
        {
            var input = TransferCreateInput.Decode(payload, requestKey);
            var hash = OperationRequest.Hash(ledger.ToString("N"), input.Canonical());
            var previous = await PreviousAsync(input.RequestId, "transfer.create", hash, actor, token);
            if (previous is not null)
                return new TransferCreatedResult(previous.ResultId);
            var payments = await RecordPaymentsAsync(ledger, token, input.FromPaymentMethodId, input.ToPaymentMethodId);
            var from = RequireRecordPayment(payments, input.FromPaymentMethodId, member, "fromPaymentMethodId");
            var to = RequireRecordPayment(payments, input.ToPaymentMethodId, member, "toPaymentMethodId");
            var amount = input.ValidateValues();
            await ValidateTransferPeriodsAsync(ledger, input, from, to, token);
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
            return new TransferCreatedResult(id);
        }, token);
    }

    private async Task ValidateTransferPeriodsAsync(Guid ledger, TransferCreateInput input, LedgerPaymentMethod from, LedgerPaymentMethod to,
        CancellationToken token, LedgerTransfer? old = null)
    {
        var day = DateOnly.FromDateTime(input.TransactionAt);
        foreach (var (payment, saved, field) in new[] { (from, old?.FromPaymentMethodId, "fromPaymentMethodId"), (to, old?.ToPaymentMethodId, "toPaymentMethodId") })
        {
            var person = await context.Set<LedgerPerson>().AsNoTracking().SingleOrDefaultAsync(row => row.LedgerId == ledger && row.Id == payment.OwnerPersonId, token) ?? throw MissingInputReference(field);
            if (!PaymentMethodAvailability.IsActiveOn(day, (payment.ValidFrom, payment.ValidTo), (person.ValidFrom, person.ValidTo)))
                throw MasterValueError(field, old?.TransactionAt.Date == input.TransactionAt.Date && saved == payment.Id,
                    "取引日に有効な支払方法・所有人物を指定してください。");
        }
    }
}
