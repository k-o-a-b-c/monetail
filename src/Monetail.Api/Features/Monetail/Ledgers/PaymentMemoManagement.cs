using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Monetail.Api.Features.Monetail.Operations;
using Monetail.Api.Features.Monetail.PaymentMemos;
using Monetail.Authentication;
using Monetail.Domain.Ledgers;
using Monetail.Domain.PaymentMemos;
using Monetail.Domain.Text;

namespace Monetail.Api.Features.Monetail.Ledgers;

public sealed partial class LedgerManagementService
{
    internal Task<object> ListPaymentMemosAsync(Guid ledger, string? unexpectedQuery, CurrentSession actor, CancellationToken token) =>
        ReadInLedgerAsync(ledger, actor, _ => true, async _ =>
        {
            LedgerPayload.RequireEmptyQuery(unexpectedQuery);
            return await PaymentMemosAsync(ledger, token);
        }, token);

    private async Task<object> PaymentMemosAsync(Guid ledger, CancellationToken token) =>
        new
        {
            paymentMemos = await context.Set<LedgerPaymentMemo>().AsNoTracking().Where(row => row.LedgerId == ledger)
                .Select(row => new { row.PaymentMethodId, row.CheckDate, row.Memo, row.Revision }).ToArrayAsync(token)
        };

    internal Task<object> SavePaymentMemosAsync(Guid ledger, Guid key, PaymentMemoChange[] changes,
        CurrentSession actor, CancellationToken token) => InLedgerAsync(ledger, actor, CanWriteRecords, async member =>
    {
        const string operation = "payment_memo.batch";
        var hash = OperationRequest.Hash(ledger.ToString("N"), JsonSerializer.Serialize(changes));
        if (await PreviousAsync(key, operation, hash, actor, token) is not null)
            return await PaymentMemosAsync(ledger, token);
        if (!LedgerWriteRules.CanStartPaymentRecord(member.Role, member.PersonId))
            throw Forbidden();
        if (changes.Length == 0)
            throw PaymentMemoChange.Invalid("paymentMemos");

        var ids = changes.Select(c => c.PaymentMethodId).Distinct().ToArray();
        var payments = await RecordPaymentsAsync(ledger, token, ids);
        foreach (var id in ids)
            RequireRecordPayment(payments, id, member);

        var seen = new HashSet<Guid>();
        for (var i = 0; i < changes.Length; i++)
        {
            if (!seen.Add(changes[i].PaymentMethodId))
                throw PaymentMemoChange.Invalid($"paymentMemos[{i}].paymentMethodId");
            if (!SavedText.IsValidNormalized(changes[i].Memo, required: false))
                throw PaymentMemoChange.Invalid($"paymentMemos[{i}].memo");
        }

        var saved = await context.Set<LedgerPaymentMemo>().Where(row => row.LedgerId == ledger && ids.Contains(row.PaymentMethodId))
            .ToDictionaryAsync(row => row.PaymentMethodId, token);
        for (var i = 0; i < changes.Length; i++)
        {
            var change = changes[i];
            if (saved.GetValueOrDefault(change.PaymentMethodId)?.Revision != change.Revision)
                throw new LedgerApiFault(409, "revision_conflict", "ほかの操作で支払メモが変更されています。", $"paymentMemos[{i}].revision");
        }
        foreach (var change in changes)
            ApplyPaymentMemo(ledger, change, saved.GetValueOrDefault(change.PaymentMethodId), actor);

        Record(key, operation, hash, ledger, actor);
        await context.SaveChangesAsync(token);
        // 成功応答の一覧もこの書込に含め、取得失敗時には再送記録ごとロールバックする。
        return await PaymentMemosAsync(ledger, token);
    }, token);

    private void ApplyPaymentMemo(Guid ledger, PaymentMemoChange change, LedgerPaymentMemo? old, CurrentSession actor)
    {
        var action = PaymentMemoRegistration.Decide(old is null ? null : (old.CheckDate, old.Memo), change.CheckDate, change.Memo);
        if (action == PaymentMemoAction.NoChange)
            return;
        if (action == PaymentMemoAction.Delete)
        {
            context.Remove(old!);
            return;
        }

        var now = Now;
        var row = old ?? new LedgerPaymentMemo
        {
            LedgerId = ledger, PaymentMethodId = change.PaymentMethodId, CreatedAtUtc = now, CreatedByAuthUserId = actor.AuthUserId
        };
        row.CheckDate = change.CheckDate;
        row.Memo = change.Memo;
        row.Revision = Version();
        row.UpdatedAtUtc = now;
        row.UpdatedByAuthUserId = actor.AuthUserId;
        if (old is null)
            context.Add(row);
    }
}
