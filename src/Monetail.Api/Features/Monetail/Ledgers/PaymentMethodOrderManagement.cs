using Microsoft.EntityFrameworkCore;
using Monetail.Authentication;
using Monetail.Domain.Masters;

namespace Monetail.Api.Features.Monetail.Ledgers;

public sealed partial class LedgerManagementService
{
    public Task<object> SavePaymentOrderAsync(Guid id, LedgerPayload input, CurrentSession actor, CancellationToken token) =>
        InLedgerAsync(id, actor, CanWriteRecords, async member =>
        {
            var owner = input.Uuid("ownerPersonId");
            var revision = input.Uuid("revision");
            var ids = input.UuidList("paymentMethodIds", "支払方法の一覧を指定してください。", "支払方法の一覧を確認してください。");
            RequirePaymentOwner(member, owner);
            var person = await context.Set<LedgerPerson>().AsNoTracking()
                .SingleOrDefaultAsync(row => row.LedgerId == id && row.Id == owner, token) ?? throw Missing();
            LedgerPayload.RequireDistinctIds(ids, "paymentMethodIds");
            if (person.PaymentOrderRevision != revision) throw Conflict();
            var payments = context.Set<LedgerPaymentMethod>().Where(row => row.LedgerId == id && row.OwnerPersonId == owner);
            var rows = await payments.OrderBy(row => row.DisplayOrder).ThenBy(row => row.Id)
                .Select(row => new StoredPosition(row.Id, row.DisplayOrder)).ToArrayAsync(token);
            var decision = MasterOrder.Evaluate(rows.Select(row => row.Id).ToArray(), ids);
            if (decision == MasterOrderDecision.Invalid)
                throw LedgerPayload.Bad("対象人物の全支払方法を重複なく指定してください。", "paymentMethodIds");
            if (decision == MasterOrderDecision.Changed)
            {
                var count = await context.Set<LedgerPerson>()
                    .Where(row => row.LedgerId == id && row.Id == owner && row.PaymentOrderRevision == revision)
                    .ExecuteUpdateAsync(set => set.SetProperty(row => row.PaymentOrderRevision, Version()), token);
                if (count != 1) throw await PaymentOrderConflictAsync(id, owner, token);
                await StoredPosition.UpdateChangedAsync(rows, ids, (key, position) => payments.Where(row => row.Id == key)
                    .ExecuteUpdateAsync(set => set.SetProperty(row => row.DisplayOrder, position), token));
            }
            return await PaymentsAsync(id, token);
        }, token);

    private async Task<LedgerApiFault> PaymentOrderConflictAsync(Guid id, Guid owner, CancellationToken token)
    {
        if (!await context.Set<LedgerPerson>().AnyAsync(row => row.LedgerId == id && row.Id == owner, token))
            throw Missing();
        return Conflict();
    }
}
