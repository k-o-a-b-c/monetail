using Monetail.Domain.Ledgers;
using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Monetail.Authentication;
using Monetail.Domain.Masters;
using Monetail.Api.Features.Monetail.Operations;

namespace Monetail.Api.Features.Monetail.Ledgers;

/// <summary>作成と再送でHTTP状態を分け、本文は共通の一覧形式に保つ。</summary>
public sealed record LedgerCreatedBody(object Body, bool Replayed);

public sealed partial class LedgerManagementService
{
    public Task<object> GetPeopleAsync(Guid id, string? unexpectedQueryName, CurrentSession actor, CancellationToken token) =>
        ReadInLedgerAsync(id, actor, _ => true, async _ =>
        {
            LedgerPayload.RequireEmptyQuery(unexpectedQueryName);
            return await PeopleAsync(id, token);
        }, token);

    internal Task<object> CreatePersonAsync(Guid id, LedgerPayload input, BusinessRequestId requestKey, CurrentSession actor, CancellationToken token) =>
        InLedgerAsync(id, actor, member => member.Role == LedgerRole.Admin, async _ =>
        {
            var name = PersonName(input.Text("name"));
            var from = input.Date("validFrom");
            var to = input.Date("validTo");
            Period(from, to);
            var requestId = requestKey.Require();
            var hash = OperationRequest.Hash(id.ToString("N"), name, from?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), to?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            var previous = await PreviousAsync(requestId, "person.create", hash, actor, token);
            if (previous is not null)
            {
                if (!await context.Set<LedgerPerson>().AnyAsync(row => row.LedgerId == id && row.Id == previous.ResultId, token))
                    throw new LedgerApiFault(409, "created_result_deleted", "作成した人物は削除されています。");
                return new LedgerCreatedBody(await PeopleAsync(id, token), true);
            }
            await UniqueNameAsync(id, null, name, token);
            var last = await context.Set<LedgerPerson>().Where(row => row.LedgerId == id).MaxAsync(row => (int?)row.DisplayOrder, token);
            if (last == int.MaxValue)
                throw LedgerPayload.Bad("表示順の上限に達しています。");
            var person = new LedgerPerson
            {
                LedgerId = id, Id = Version(), Name = name, ValidFrom = from, ValidTo = to,
                DisplayOrder = (last ?? -1) + 1, Revision = Version(), PaymentOrderRevision = Version()
            };
            context.Add(person);
            await ChangeOrderVersionAsync(id, token);
            Record(requestId, "person.create", hash, person.Id, actor);
            await context.SaveChangesAsync(token);
            return new LedgerCreatedBody(await PeopleAsync(id, token), false);
        }, token);

    internal Task<object> UpdatePersonAsync(Guid id, Guid personId, MasterPatchInput input, CurrentSession actor, CancellationToken token) =>
        InLedgerAsync(id, actor, member => LedgerWriteRules.CanRenamePerson(member.Role, member.PersonId, personId) &&
            (member.Role == LedgerRole.Admin || !input.HasValidFrom && !input.HasValidTo), async _ =>
        {
            var requestedName = input.Name is null ? null : PersonName(input.Name);
            Period(input.ValidFrom, input.ValidTo);

            var person = await context.Set<LedgerPerson>().SingleOrDefaultAsync(row => row.LedgerId == id && row.Id == personId, token) ?? throw Missing();
            if (person.Revision != input.Revision)
                throw Conflict();

            var name = requestedName ?? person.Name;
            var (from, to) = input.MergePeriod(person.ValidFrom, person.ValidTo);
            Period(from, to);
            await UniqueNameAsync(id, personId, name, token);
            var invalidField = await FindPersonPeriodViolationAsync(id, personId, from, to, token);
            if (invalidField is not null)
                throw ReferencePeriodConflict(invalidField);
            if (person.Name != name || person.ValidFrom != from || person.ValidTo != to)
            {
                person.Name = name;
                person.ValidFrom = from;
                person.ValidTo = to;
                person.Revision = Version();
                await context.SaveChangesAsync(token);
            }
            return await PeopleAsync(id, token);
        }, token);

    internal Task<object> DeletePersonAsync(Guid id, Guid personId, BusinessDeleteInput input, CurrentSession actor, CancellationToken token) =>
        InLedgerAsync(id, actor, member => member.Role == LedgerRole.Admin, async _ =>
        {
            var revision = input.RequireRevision();
            var person = await context.Set<LedgerPerson>().SingleOrDefaultAsync(row => row.LedgerId == id && row.Id == personId, token) ?? throw Missing();
            if (person.Revision != revision) throw Conflict();
            context.Remove(person);
            await ChangeOrderVersionAsync(id, token);
            try { await context.SaveChangesAsync(token); }
            catch (DbUpdateException error) when (error.InnerException is SqliteException sqlite &&
                (sqlite.SqliteExtendedErrorCode == 787 || sqlite.SqliteExtendedErrorCode == 1811 &&
                    sqlite.Message.Contains("FOREIGN KEY constraint failed", StringComparison.Ordinal)))
            {
                // RESTRICTによる拒否だけを参照エラーとし、他の保存障害は業務共通境界へ渡す。
                throw new LedgerApiFault(409, "referenced", "この人物は参照されているため削除できません。");
            }
            return await PeopleAsync(id, token);
        }, token);

    public Task<object> SaveOrderAsync(Guid id, LedgerPayload input, CurrentSession actor, CancellationToken token) =>
        InLedgerAsync(id, actor, member => member.Role == LedgerRole.Admin, async _ =>
        {
            var revision = input.Uuid("revision");
            var ids = input.UuidList("personIds", "人物の一覧を指定してください。", "人物の一覧を確認してください。");
            LedgerPayload.RequireDistinctIds(ids, "personIds");
            var current = await context.Set<Ledger>().Where(row => row.Id == id)
                .Select(row => row.PeopleOrderRevision).SingleAsync(token);
            if (current != revision)
                throw Conflict();
            var people = context.Set<LedgerPerson>().Where(row => row.LedgerId == id);
            var rows = await people.OrderBy(row => row.DisplayOrder).ThenBy(row => row.Id)
                .Select(row => new StoredPosition(row.Id, row.DisplayOrder)).ToArrayAsync(token);
            var decision = MasterOrder.Evaluate(rows.Select(row => row.Id).ToArray(), ids);
            if (decision == MasterOrderDecision.Invalid)
                throw LedgerPayload.Bad("現在の全人物を重複なく指定してください。", "personIds");
            if (decision == MasterOrderDecision.Unchanged)
                return await PeopleAsync(id, token);

            var count = await context.Set<Ledger>().Where(row => row.Id == id && row.PeopleOrderRevision == revision)
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.PeopleOrderRevision, Version()), token);
            if (count != 1)
                throw Conflict();
            await StoredPosition.UpdateChangedAsync(rows, ids, (key, position) => people.Where(row => row.Id == key)
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.DisplayOrder, position), token));
            return await PeopleAsync(id, token);
        }, token);

    private async Task ChangeOrderVersionAsync(Guid ledgerId, CancellationToken token)
    {
        var count = await context.Set<Ledger>().Where(row => row.Id == ledgerId)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.PeopleOrderRevision, Version()), token);
        if (count != 1)
            throw new InvalidOperationException("人物の順序版を保存できませんでした。");
    }

    private static string PersonName(string value) =>
        LedgerPayload.SavedName(value, "人物名は100文字以内で入力してください。", emptyError: "人物名を入力してください。");
    private static void Period(DateOnly? from, DateOnly? to)
    {
        if (!ValidityPeriod.IsOrdered(from, to)) throw LedgerPayload.Bad("有効開始日は有効終了日以前の日付にしてください。", "validTo");
    }
    private async Task UniqueNameAsync(Guid id, Guid? personId, string name, CancellationToken token)
    {
        if (await context.Set<LedgerPerson>().AnyAsync(row => row.LedgerId == id && row.Id != personId && row.Name == name, token))
            throw new LedgerApiFault(409, "duplicate_name", "同じ名前の人物が登録されています。", "name");
    }
}
