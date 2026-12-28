using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Monetail.Api.Features.Monetail.Balances;
using Monetail.Api.Features.Monetail.Operations;
using Monetail.Authentication;
using Monetail.Domain.Balances;
using Monetail.Domain.Ledgers;
using Monetail.Domain.Masters;
using Monetail.Domain.Text;

namespace Monetail.Api.Features.Monetail.Ledgers;

public sealed partial class LedgerManagementService
{
    internal Task SaveBalancesAsync(Guid ledger, Guid key, BalanceChange[] changes, CurrentSession actor, CancellationToken token) =>
        InLedgerAsync(ledger, actor, CanWriteRecords, async member =>
        {
            const string operation = "balance.batch";
            var hash = OperationRequest.Hash(ledger.ToString("N"), JsonSerializer.Serialize(changes));
            if (await PreviousAsync(key, operation, hash, actor, token) is not null)
                return new object();
            if (!LedgerWriteRules.CanStartPaymentRecord(member.Role, member.PersonId))
                throw Forbidden();

            var ids = changes.Where(c => c.BalanceId.HasValue).Select(c => c.BalanceId!.Value).Distinct().ToArray();
            Dictionary<Guid, LedgerBalance> saved = ids.Length == 0 ? [] : await context.Set<LedgerBalance>().Where(b => b.LedgerId == ledger && ids.Contains(b.Id))
                .ToDictionaryAsync(b => b.Id, token);
            var paymentIds = changes.Where(c => c.HasAmounts).Select(c => c.PaymentMethodId)
                .Concat(saved.Values.Select(b => b.PaymentMethodId)).Distinct().ToArray();
            Dictionary<Guid, LedgerPaymentMethod> payments = paymentIds.Length == 0 ? [] : await RecordPaymentsAsync(ledger, token, paymentIds);

            // すべての対象の存在・所有権を確認するまで、どの行の入力制約・版も返さない。
            for (var i = 0; i < changes.Length; i++)
            {
                var c = changes[i];
                if (c.BalanceId is { } id)
                {
                    if (!saved.TryGetValue(id, out var old))
                        throw Missing();
                    RequireRecordPayment(payments, old.PaymentMethodId, member);
                }
                if (c.HasAmounts && member.Role == LedgerRole.Editor)
                    RequireRecordPayment(payments, c.PaymentMethodId, member, $"balances[{i}].paymentMethodId");
            }

            ValidateBalanceValues(changes);
            for (var i = 0; i < changes.Length; i++)
                if (changes[i].BalanceId is { } id && saved[id].Revision != changes[i].Revision)
                    throw BalanceConflict(i);

            var owners = changes.Where(c => c.HasAmounts && payments.ContainsKey(c.PaymentMethodId))
                .Select(c => payments[c.PaymentMethodId].OwnerPersonId).Distinct().ToArray();
            Dictionary<Guid, LedgerPerson> people = owners.Length == 0 ? [] : await context.Set<LedgerPerson>().AsNoTracking().Where(p => p.LedgerId == ledger && owners.Contains(p.Id))
                .ToDictionaryAsync(p => p.Id, token);
            for (var i = 0; i < changes.Length; i++)
            {
                var c = changes[i];
                if (!c.HasAmounts)
                    continue;
                var field = $"balances[{i}].paymentMethodId";
                if (!payments.TryGetValue(c.PaymentMethodId, out var payment) || !people.TryGetValue(payment.OwnerPersonId, out var owner))
                    throw MissingInputReference(field);
                if (!PaymentMethodAvailability.IsActiveOn(c.Date, (payment.ValidFrom, payment.ValidTo), (owner.ValidFrom, owner.ValidTo)))
                    throw LedgerPayload.Bad("登録日に有効な支払方法と所有人物を指定してください。", field);
                if (!BalanceRegistration.CanRecordValuation(payment.HasValuation, c.ValuationAmount))
                    throw LedgerPayload.Bad("この支払方法には評価額を登録できません。", $"balances[{i}].valuationAmount");
            }

            // UNIQUEは最終状態ではなく各操作の時点で評価する。同じトランザクションで順番に保存する。
            for (var i = 0; i < changes.Length; i++)
            {
                var c = changes[i];
                if (!ApplyBalanceChange(ledger, c, c.BalanceId is { } id ? saved[id] : null, actor))
                    continue;
                try
                {
                    await context.SaveChangesAsync(token);
                }
                catch (DbUpdateConcurrencyException)
                {
                    if (!await context.Set<LedgerBalance>().AnyAsync(b => b.LedgerId == ledger && b.Id == c.BalanceId, token))
                        throw Missing();
                    throw BalanceConflict(i);
                }
                catch (DbUpdateException error) when (error.InnerException is SqliteException { SqliteExtendedErrorCode: 2067 } sql &&
                    sql.Message.Contains("ledger_balances.ledger_id, ledger_balances.date, ledger_balances.payment_method_id", StringComparison.Ordinal))
                {
                    throw new LedgerApiFault(409, "duplicate_balance", "同じ日付・支払方法の残高が既にあります。", $"balances[{i}]");
                }
            }
            Record(key, operation, hash, ledger, actor);
            await context.SaveChangesAsync(token);
            return new object();
        }, token);

    private static void ValidateBalanceValues(BalanceChange[] changes)
    {
        if (changes.Length == 0)
            throw BalanceChange.Invalid("balances");
        var seen = new HashSet<Guid>();
        for (var i = 0; i < changes.Length; i++)
        {
            var c = changes[i];
            if (c.BalanceId is { } id && !seen.Add(id))
                throw BalanceChange.Invalid($"balances[{i}].balanceId");
            if (!SavedText.IsValidNormalized(c.Memo, required: false) ||
                BalanceRegistration.Decide(c.BalanceId.HasValue, c.Balance, c.ValuationAmount, c.Memo is not null) ==
                    BalanceRegistrationAction.RejectMemoOnly)
                throw BalanceChange.Invalid($"balances[{i}].memo");
        }
    }

    private bool ApplyBalanceChange(Guid ledger, BalanceChange c, LedgerBalance? old, CurrentSession actor)
    {
        if (!c.HasAmounts)
        {
            if (old is null)
                return false;
            context.Remove(old);
            return true;
        }
        if (old is not null && old.Date == c.Date && old.PaymentMethodId == c.PaymentMethodId &&
            old.Balance == c.Balance && old.ValuationAmount == c.ValuationAmount && old.Memo == c.Memo)
            return false;

        var now = Now;
        var row = old ?? new LedgerBalance
        {
            LedgerId = ledger, Id = Guid.CreateVersion7(), CreatedByAuthUserId = actor.AuthUserId, CreatedAtUtc = now
        };
        row.Date = c.Date;
        row.PaymentMethodId = c.PaymentMethodId;
        row.Balance = c.Balance;
        row.ValuationAmount = c.ValuationAmount;
        row.Memo = c.Memo;
        row.Revision = Version();
        row.UpdatedByAuthUserId = actor.AuthUserId;
        row.UpdatedAtUtc = now;
        if (old is null)
            context.Add(row);
        return true;
    }

    private static LedgerApiFault BalanceConflict(int index) =>
        new(409, "revision_conflict", "ほかの操作で残高が変更されています。", $"balances[{index}].revision");
}
