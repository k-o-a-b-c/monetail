using Monetail.Domain.Ledgers;
using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Monetail.Api.Features.Monetail.Balances;
using Monetail.Authentication;
using Monetail.Api.Features.Monetail.Operations;

namespace Monetail.Api.Features.Monetail.Ledgers;

public sealed record PaymentMethodInfo(Guid PaymentMethodId, Guid OwnerPersonId, string Name, DateOnly? ValidFrom, DateOnly? ValidTo, bool HasValuation, Guid Revision);
public sealed record PaymentOwnerOrder(Guid OwnerPersonId, Guid OrderRevision);
public sealed record PaymentMethodsResponse(PaymentMethodInfo[] PaymentMethods, PaymentOwnerOrder[] OwnerOrderRevisions);

public sealed partial class LedgerManagementService
{
    private static void RequirePaymentOwner(LedgerMember member, Guid owner)
    {
        if (!LedgerWriteRules.CanWriteForPaymentOwner(member.Role, member.PersonId, owner))
            throw Forbidden();
    }

    private static PaymentMethodInfo PaymentInfo(LedgerPaymentMethod row) => new(row.Id, row.OwnerPersonId, row.Name, row.ValidFrom, row.ValidTo, row.HasValuation, row.Revision);
    private async Task<PaymentMethodsResponse> PaymentsAsync(Guid id, CancellationToken token)
    {
        var owners = await context.Set<LedgerPerson>().AsNoTracking().Where(row => row.LedgerId == id).OrderBy(row => row.Id)
            .Select(row => new PaymentOwnerOrder(row.Id, row.PaymentOrderRevision)).ToArrayAsync(token);
        var rows = await context.Set<LedgerPaymentMethod>().AsNoTracking().Where(row => row.LedgerId == id)
            .OrderBy(row => row.OwnerPersonId).ThenBy(row => row.DisplayOrder).ThenBy(row => row.Id).ToArrayAsync(token);
        return new(rows.Select(PaymentInfo).ToArray(), owners);
    }
    public Task<object> GetPaymentMethodsAsync(Guid id, string? unexpectedQueryName, CurrentSession actor, CancellationToken token) =>
        ReadInLedgerAsync(id, actor, _ => true, async _ =>
        {
            LedgerPayload.RequireEmptyQuery(unexpectedQueryName);
            return await PaymentsAsync(id, token);
        }, token);

    internal Task<object> CreatePaymentMethodAsync(Guid id, LedgerPayload input, BusinessRequestId requestKey, CurrentSession actor, CancellationToken token) =>
        InLedgerAsync(id, actor, CanWriteRecords, async member =>
        {
            var owner = input.Uuid("ownerPersonId");
            var rawName = input.Text("name");
            var from = input.Date("validFrom");
            var to = input.Date("validTo");
            var hasValuation = input.OptionalBoolean("hasValuation") ?? false;
            RequirePaymentOwner(member, owner);
            var request = requestKey.Require();
            var name = PaymentName(rawName);
            Period(from, to);
            // 省略・falseは従来の成功記録と同一。trueの場合だけ正規化済み入力に識別値を加える。
            string?[] values = [id.ToString("N"), owner.ToString("N"), name,
                from?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), to?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)];
            var hash = OperationRequest.Hash(hasValuation ? [.. values, "true"] : values);
            var previous = await PreviousAsync(request, "payment_method.create", hash, actor, token);
            if (previous is not null)
            {
                if (!await context.Set<LedgerPaymentMethod>().AnyAsync(row => row.LedgerId == id && row.Id == previous.ResultId, token))
                    throw new LedgerApiFault(409, "created_result_deleted", "作成した支払方法は削除されています。");
                return new LedgerCreatedBody(await PaymentsAsync(id, token), true);
            }
            if (!await context.Set<LedgerPerson>().AnyAsync(row => row.LedgerId == id && row.Id == owner, token))
                throw LedgerPayload.Bad("同じ家計簿の所有者を指定してください。", "ownerPersonId");
            await UniquePaymentNameAsync(id, owner, null, name, token);
            await AdvancePaymentOrderAsync(id, owner, token);
            var last = await context.Set<LedgerPaymentMethod>().Where(row => row.LedgerId == id && row.OwnerPersonId == owner).MaxAsync(row => (int?)row.DisplayOrder, token);
            if (last == int.MaxValue) throw LedgerPayload.Bad("表示順の上限に達しています。");
            var row = new LedgerPaymentMethod { LedgerId = id, Id = Version(), OwnerPersonId = owner, Name = name, ValidFrom = from, ValidTo = to, HasValuation = hasValuation, DisplayOrder = (last ?? -1) + 1, Revision = Version() };
            context.Add(row); Record(request, "payment_method.create", hash, row.Id, actor);
            try { await context.SaveChangesAsync(token); }
            catch (DbUpdateException error) when (PaymentNameCollision(error)) { throw DuplicatePaymentName(); }
            return new LedgerCreatedBody(await PaymentsAsync(id, token), false);
        }, token);

    internal Task<object> UpdatePaymentMethodAsync(Guid id, Guid key, MasterPatchInput input, bool? hasValuation, CurrentSession actor, CancellationToken token) =>
        InLedgerAsync(id, actor, CanWriteRecords, async member =>
        {
            var row = await PaymentRowAsync(id, key, token);
            RequirePaymentOwner(member, row.OwnerPersonId);

            var name = input.Name is null ? row.Name : PaymentName(input.Name);
            Period(input.ValidFrom, input.ValidTo);
            if (row.Revision != input.Revision)
                throw Conflict();

            var (from, to) = input.MergePeriod(row.ValidFrom, row.ValidTo);
            Period(from, to);
            if (hasValuation == false && row.HasValuation && await context.Set<LedgerBalance>()
                .AnyAsync(b => b.LedgerId == id && b.PaymentMethodId == key && b.ValuationAmount != null, token))
                throw new LedgerApiFault(409, "payment_method_valuation_conflict", "評価額の記録があるため、評価額なしに変更できません。", "hasValuation");
            var invalidField = await FindPaymentMethodPeriodViolationAsync(id, key, from, to, token);
            if (invalidField is not null)
                throw ReferencePeriodConflict(invalidField);
            var valuation = hasValuation ?? row.HasValuation;
            if (name != row.Name || from != row.ValidFrom || to != row.ValidTo || valuation != row.HasValuation)
            {
                await UniquePaymentNameAsync(id, row.OwnerPersonId, key, name, token);
                try
                {
                    var count = await context.Set<LedgerPaymentMethod>().Where(p => p.LedgerId == id && p.Id == key && p.Revision == input.Revision)
                        .ExecuteUpdateAsync(set => set.SetProperty(p => p.Name, name).SetProperty(p => p.ValidFrom, from).SetProperty(p => p.ValidTo, to)
                            .SetProperty(p => p.HasValuation, valuation).SetProperty(p => p.Revision, Version()), token);
                    if (count != 1) throw await PaymentConflictAsync(id, key, token);
                }
                catch (SqliteException error) when (PaymentNameCollision(error)) { throw DuplicatePaymentName(); }
            }
            // 実値不変時は書き込まない。InLedgerAsyncのSQLite書込トランザクション内で旧版を照合済み。
            return await PaymentsAsync(id, token);
        }, token);

    internal Task<object> DeletePaymentMethodAsync(Guid id, Guid key, BusinessDeleteInput input, CurrentSession actor, CancellationToken token) =>
        InLedgerAsync(id, actor, CanWriteRecords, async member =>
        {
            var revision = input.RequireRevision();
            var row = await PaymentRowAsync(id, key, token);
            RequirePaymentOwner(member, row.OwnerPersonId);
            if (row.Revision != revision) throw Conflict();
            await AdvancePaymentOrderAsync(id, row.OwnerPersonId, token);
            // 将来の業務表は作らない。参照表追加後も実際のRESTRICT違反をここで変換する。
            try
            {
                var count = await context.Set<LedgerPaymentMethod>().Where(p => p.LedgerId == id && p.Id == key && p.Revision == revision).ExecuteDeleteAsync(token);
                if (count != 1) throw await PaymentConflictAsync(id, key, token);
            }
            catch (SqliteException error) when (error.SqliteExtendedErrorCode == 787 || error.SqliteExtendedErrorCode == 1811 && error.Message.Contains("FOREIGN KEY constraint failed", StringComparison.Ordinal))
            { throw new LedgerApiFault(409, "referenced", "この支払方法は参照されているため削除できません。"); }
            return await PaymentsAsync(id, token);
        }, token);
    private async Task<LedgerApiFault> PaymentConflictAsync(Guid id, Guid key, CancellationToken token)
    {
        if (!await context.Set<LedgerPaymentMethod>().AnyAsync(row => row.LedgerId == id && row.Id == key, token))
            throw Missing();
        return Conflict();
    }

    private async Task<LedgerPaymentMethod> PaymentRowAsync(Guid id, Guid key, CancellationToken token) =>
        await context.Set<LedgerPaymentMethod>().AsNoTracking().SingleOrDefaultAsync(row => row.LedgerId == id && row.Id == key, token) ?? throw Missing();
    private async Task AdvancePaymentOrderAsync(Guid ledgerId, Guid ownerId, CancellationToken token)
    {
        var count = await context.Set<LedgerPerson>().Where(row => row.LedgerId == ledgerId && row.Id == ownerId)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.PaymentOrderRevision, Version()), token);
        if (count != 1)
            throw new InvalidOperationException("支払方法の順序版を保存できませんでした。");
    }
    private static string PaymentName(string value) =>
        LedgerPayload.SavedName(value, "支払方法名は1〜100文字で入力してください。");
    private static LedgerApiFault DuplicatePaymentName() => new(409, "duplicate_name", "同じ所有者に同名の支払方法があります。", "name");
    private async Task UniquePaymentNameAsync(Guid id, Guid owner, Guid? key, string name, CancellationToken token)
    {
        if (await context.Set<LedgerPaymentMethod>().AnyAsync(row => row.LedgerId == id && row.OwnerPersonId == owner && row.Id != key && row.Name == name, token)) throw DuplicatePaymentName();
    }
    private static bool PaymentNameCollision(Exception error) => (error is DbUpdateException ? error.InnerException : error) is SqliteException sqlite && sqlite.SqliteExtendedErrorCode == 2067 && sqlite.Message.Contains("ledger_payment_methods.ledger_id, ledger_payment_methods.owner_person_id, ledger_payment_methods.name", StringComparison.Ordinal);
}
