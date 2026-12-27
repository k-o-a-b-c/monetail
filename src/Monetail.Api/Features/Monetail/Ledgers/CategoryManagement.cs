using Monetail.Domain.Ledgers;
using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Monetail.Authentication;
using Monetail.Api.Features.Monetail.Operations;
using Monetail.Domain.Masters;

namespace Monetail.Api.Features.Monetail.Ledgers;

public sealed record CategoryInfo(Guid CategoryId, string Name, string IncomeExpense, string TaxCategoryCode,
    DateOnly? ValidFrom, DateOnly? ValidTo, Guid Revision);
public sealed record CategoriesResponse(CategoryInfo[] Categories, Guid OrderRevision, string CurrentRole);

/// <summary>科目のCRUDを、共通の参加・認証再検証とSQLite書込トランザクション内で実行する。</summary>
public sealed partial class LedgerManagementService
{
    private static bool CategoryAdmin(LedgerMember member) => member.Role == LedgerRole.Admin;
    private static CategoryInfo Category(LedgerCategory row) => new(row.Id, row.Name, row.IncomeExpense.ToString(),
        row.TaxCategoryCode, row.ValidFrom, row.ValidTo, row.Revision);

    private async Task<CategoriesResponse> CategoriesAsync(Guid id, CurrentSession actor, CancellationToken token, LedgerMember? member = null)
    {
        member ??= await RequireMemberAsync(id, actor, _ => true, token);
        var rows = await context.Set<LedgerCategory>().AsNoTracking().Where(row => row.LedgerId == id)
            .OrderBy(row => row.DisplayOrder).ThenBy(row => row.Id).ToArrayAsync(token);
        var revision = await context.Set<Ledger>().Where(row => row.Id == id).Select(row => row.CategoryOrderRevision).SingleAsync(token);
        return new(rows.Select(Category).ToArray(), revision, member.Role.ToString());
    }

    public Task<object> GetCategoriesAsync(Guid id, string? unexpectedQueryName, CurrentSession actor, CancellationToken token) =>
        ReadInLedgerAsync(id, actor, _ => true, async member =>
        {
            LedgerPayload.RequireEmptyQuery(unexpectedQueryName);
            return await CategoriesAsync(id, actor, token, member);
        }, token);

    internal Task<object> CreateCategoryAsync(Guid id, LedgerPayload input, BusinessRequestId requestKey, CurrentSession actor, CancellationToken token) =>
        InLedgerAsync(id, actor, CategoryAdmin, async _ =>
        {
            var name = CategoryName(input.Text("name"));
            var income = CategoryIncome(input.Text("incomeExpense"));
            var tax = CategoryTax(input.Text("taxCategoryCode"));
            var from = input.Date("validFrom"); var to = input.Date("validTo");
            Period(from, to);
            var request = requestKey.Require();
            var hash = OperationRequest.Hash(id.ToString("N"), name, income.ToString(), tax, from?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), to?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            var previous = await PreviousAsync(request, "category.create", hash, actor, token);
            if (previous is not null)
            {
                if (!await context.Set<LedgerCategory>().AnyAsync(row => row.LedgerId == id && row.Id == previous.ResultId, token))
                    throw new LedgerApiFault(409, "created_result_deleted", "作成した科目は削除されています。");
                return new LedgerCreatedBody(await CategoriesAsync(id, actor, token), true);
            }
            await UniqueCategoryNameAsync(id, null, name, token);
            var last = await context.Set<LedgerCategory>().Where(row => row.LedgerId == id).MaxAsync(row => (int?)row.DisplayOrder, token);
            if (last == int.MaxValue) throw LedgerPayload.Bad("表示順の上限に達しています。");
            await AdvanceCategoryOrderAsync(id, actor, token);
            var row = new LedgerCategory { LedgerId = id, Id = Version(), Name = name, IncomeExpense = income,
                TaxCategoryCode = tax, ValidFrom = from, ValidTo = to, DisplayOrder = (last ?? -1) + 1, Revision = Version() };
            context.Add(row);
            Record(request, "category.create", hash, row.Id, actor);
            await RequireMemberAsync(id, actor, CategoryAdmin, token);
            try { await context.SaveChangesAsync(token); }
            catch (DbUpdateException error) when (CategoryNameCollision(error)) { throw DuplicateCategoryName(); }
            return new LedgerCreatedBody(await CategoriesAsync(id, actor, token), false);
        }, token);

    public Task<object> UpdateCategoryAsync(Guid id, Guid key, LedgerPayload input, CurrentSession actor, CancellationToken token) =>
        InLedgerAsync(id, actor, CategoryAdmin, async _ =>
        {
            var patch = new MasterPatchInput(input);
            var requestedName = patch.Name is null ? null : CategoryName(patch.Name);
            var requestedTax = input.Has("taxCategoryCode") ? CategoryTax(input.Text("taxCategoryCode")) : null;
            IncomeExpenseKind? requestedIncome = input.Has("incomeExpense") ? CategoryIncome(input.Text("incomeExpense")) : null;
            Period(patch.ValidFrom, patch.ValidTo);

            var row = await CategoryRowAsync(id, key, token);
            if (row.Revision != patch.Revision)
                throw Conflict();

            var name = requestedName ?? row.Name;
            var tax = requestedTax ?? row.TaxCategoryCode;
            var income = requestedIncome ?? row.IncomeExpense;
            if (income != row.IncomeExpense && await context.Set<global::Monetail.Api.Features.Monetail.Receipts.LedgerReceiptGroup>()
                .AnyAsync(group => group.LedgerId == id && group.CategoryId == key, token))
                throw new LedgerApiFault(409, "category_income_expense_conflict", "使用済み科目の収支区分は変更できません。", "incomeExpense");
            var (from, to) = patch.MergePeriod(row.ValidFrom, row.ValidTo);
            Period(from, to);
            var invalidField = await FindCategoryPeriodViolationAsync(id, key, from, to, token);
            if (invalidField is not null)
                throw ReferencePeriodConflict(invalidField);
            if (name != row.Name || tax != row.TaxCategoryCode || income != row.IncomeExpense || from != row.ValidFrom || to != row.ValidTo)
            {
                await UniqueCategoryNameAsync(id, key, name, token);
                await RequireMemberAsync(id, actor, CategoryAdmin, token);
                try
                {
                    var count = await context.Set<LedgerCategory>().Where(p => p.LedgerId == id && p.Id == key && p.Revision == patch.Revision)
                        .ExecuteUpdateAsync(set => set.SetProperty(p => p.Name, name).SetProperty(p => p.TaxCategoryCode, tax)
                            .SetProperty(p => p.IncomeExpense, income).SetProperty(p => p.ValidFrom, from)
                            .SetProperty(p => p.ValidTo, to).SetProperty(p => p.Revision, Version()), token);
                    if (count != 1) throw await CategoryConflictAsync(id, key, token);
                }
                catch (SqliteException error) when (CategoryNameCollision(error)) { throw DuplicateCategoryName(); }
            }
            // 実値不変時は書き込まない。旧版は共通SQLite書込トランザクション内で照合済み。
            return await CategoriesAsync(id, actor, token);
        }, token);

    internal Task<object> DeleteCategoryAsync(Guid id, Guid key, BusinessDeleteInput input, CurrentSession actor, CancellationToken token) =>
        InLedgerAsync(id, actor, CategoryAdmin, async _ =>
        {
            var revision = input.RequireRevision();
            var row = await CategoryRowAsync(id, key, token);
            if (row.Revision != revision) throw Conflict();
            await AdvanceCategoryOrderAsync(id, actor, token);
            await RequireMemberAsync(id, actor, CategoryAdmin, token);
            try
            {
                var count = await context.Set<LedgerCategory>().Where(p => p.LedgerId == id && p.Id == key && p.Revision == revision).ExecuteDeleteAsync(token);
                if (count != 1) throw await CategoryConflictAsync(id, key, token);
            }
            catch (SqliteException error) when (error.SqliteExtendedErrorCode == 787 || error.SqliteExtendedErrorCode == 1811 &&
                error.Message.Contains("FOREIGN KEY constraint failed", StringComparison.Ordinal))
            { throw new LedgerApiFault(409, "referenced", "この科目は参照されているため削除できません。"); }
            return await CategoriesAsync(id, actor, token);
        }, token);

    private async Task<LedgerApiFault> CategoryConflictAsync(Guid id, Guid key, CancellationToken token)
    {
        if (!await context.Set<LedgerCategory>().AnyAsync(row => row.LedgerId == id && row.Id == key, token))
            throw Missing();
        return Conflict();
    }

    private async Task<LedgerCategory> CategoryRowAsync(Guid id, Guid key, CancellationToken token) =>
        await context.Set<LedgerCategory>().AsNoTracking().SingleOrDefaultAsync(row => row.LedgerId == id && row.Id == key, token) ?? throw Missing();
    private async Task AdvanceCategoryOrderAsync(Guid id, CurrentSession actor, CancellationToken token)
    {
        await RequireMemberAsync(id, actor, CategoryAdmin, token);
        var count = await context.Set<Ledger>().Where(row => row.Id == id)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.CategoryOrderRevision, Version()), token);
        if (count != 1)
            throw new InvalidOperationException("科目の順序版を保存できませんでした。");
    }
    private static string CategoryName(string value) =>
        LedgerPayload.SavedName(value, "科目名は1〜100文字で入力してください。");
    private static IncomeExpenseKind CategoryIncome(string value) => value switch
    {
        "Income" => IncomeExpenseKind.Income, "Expense" => IncomeExpenseKind.Expense,
        _ => throw LedgerPayload.Bad("収支区分を選択してください。", "incomeExpense")
    };
    private static string CategoryTax(string value) => TaxCategoryCodes.IsKnown(value)
        ? value : throw LedgerPayload.Bad("税区分を選択してください。", "taxCategoryCode");
    private static LedgerApiFault DuplicateCategoryName() => new(409, "duplicate_name", "この家計簿には同名の科目があります。", "name");
    private async Task UniqueCategoryNameAsync(Guid id, Guid? key, string name, CancellationToken token)
    {
        if (await context.Set<LedgerCategory>().AnyAsync(row => row.LedgerId == id && row.Id != key && row.Name == name, token)) throw DuplicateCategoryName();
    }
    private static bool CategoryNameCollision(Exception error) => (error is DbUpdateException ? error.InnerException : error) is SqliteException sqlite &&
        sqlite.SqliteExtendedErrorCode == 2067 && sqlite.Message.Contains("ledger_categories.ledger_id, ledger_categories.name", StringComparison.Ordinal);
}
