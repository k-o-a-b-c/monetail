using Microsoft.EntityFrameworkCore;
using Monetail.Authentication;
using Monetail.Domain.Masters;

namespace Monetail.Api.Features.Monetail.Ledgers;

public sealed partial class LedgerManagementService
{
    public Task<object> SaveCategoryOrderAsync(Guid id, LedgerPayload input, CurrentSession actor, CancellationToken token) =>
        InLedgerAsync(id, actor, CategoryAdmin, async _ =>
        {
            var revision = input.Uuid("revision");
            var ids = input.UuidList("categoryIds", "科目の一覧を指定してください。", "科目の一覧を確認してください。");
            LedgerPayload.RequireDistinctIds(ids, "categoryIds");
            var current = await context.Set<Ledger>().AsNoTracking().Where(row => row.Id == id)
                .Select(row => row.CategoryOrderRevision).SingleAsync(token);
            if (current != revision) throw Conflict((await CategoriesAsync(id, actor, token)).OrderSnapshot());
            var rows = await context.Set<LedgerCategory>().Where(row => row.LedgerId == id)
                .OrderBy(row => row.DisplayOrder).ThenBy(row => row.Id).ToArrayAsync(token);
            var decision = MasterOrder.Evaluate(rows.Select(row => row.Id).ToArray(), ids);
            if (decision == MasterOrderDecision.Invalid)
                throw LedgerPayload.Bad("現在の全科目を重複なく指定してください。", "categoryIds");
            await RequireMemberAsync(id, actor, CategoryAdmin, token);
            if (decision == MasterOrderDecision.Unchanged)
                return await CategoriesAsync(id, actor, token);
            var count = await context.Set<Ledger>().Where(row => row.Id == id && row.CategoryOrderRevision == revision)
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.CategoryOrderRevision, Version()), token);
            if (count != 1) throw Conflict((await CategoriesAsync(id, actor, token)).OrderSnapshot());
            var positions = ids.Select((key, index) => (key, index)).ToDictionary(value => value.key, value => value.index);
            foreach (var row in rows) row.DisplayOrder = positions[row.Id];
            await RequireMemberAsync(id, actor, CategoryAdmin, token);
            await context.SaveChangesAsync(token);
            return await CategoriesAsync(id, actor, token);
        }, token);
}
