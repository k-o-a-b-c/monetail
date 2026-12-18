using Microsoft.EntityFrameworkCore;
using Monetail.Api.Features.Monetail.Receipts;
using Monetail.Api.Features.Monetail.Taxes;
using ParsedReceipt = Monetail.Domain.Receipts.ParsedReceipt;
using SharedReceiptValidation = Monetail.Domain.Receipts.ReceiptValidation;
using TaxRatePeriod = Monetail.Domain.Receipts.TaxRatePeriod;

namespace Monetail.Api.Features.Monetail.Ledgers;

public sealed partial class LedgerManagementService
{
    private static (ReceiptAmounts Amounts, ParsedReceipt Parsed) CalculateReceiptForSave(ReceiptCalculationInput input, ReceiptMasterData master)
    {
        var amounts = ReceiptValidation.ValidateForSave(input, master, out var parsed);
        return (amounts, parsed);
    }

    private async Task<TResult> ValidateReceiptAsync<TResult>(Guid ledger, ReceiptPayload input, ReceiptGraph? old,
        Func<ReceiptCalculationInput, ReceiptMasterData, TResult> validate, CancellationToken token)
    {
        DateTime at;
        try
        {
            at = SharedReceiptValidation.ParseHeader(input.Calculation);
        }
        catch (ReceiptValidationException error)
        {
            throw LedgerPayload.Bad(error.Message, error.Field);
        }
        var day = DateOnly.FromDateTime(at);
        var prior = old?.Root.TransactionAt.Date == at.Date ? old : null;
        var categories = await context.Set<LedgerCategory>().AsNoTracking().Where(row => row.LedgerId == ledger).ToDictionaryAsync(row => row.Id, token);
        var people = await context.Set<LedgerPerson>().AsNoTracking().Where(row => row.LedgerId == ledger).ToDictionaryAsync(row => row.Id, token);
        var payment = await context.Set<LedgerPaymentMethod>().AsNoTracking().SingleOrDefaultAsync(row => row.LedgerId == ledger && row.Id == input.PaymentMethodId, token) ?? throw Missing();
        if (!people.TryGetValue(payment.OwnerPersonId, out var owner)) throw Missing();
        if (!InPeriod(day, payment.ValidFrom, payment.ValidTo) || !InPeriod(day, owner.ValidFrom, owner.ValidTo))
            throw ReceiptMasterError("paymentMethodId", prior?.Root.PaymentMethodId == input.PaymentMethodId);
        var periods = await context.Set<TaxRateHistory>().AsNoTracking().Select(row => new TaxRatePeriod(row.TaxCategoryCode, row.ValidFrom, row.ValidTo, row.Rate)).ToArrayAsync(token);
        var master = new ReceiptMasterData(categories.ToDictionary(pair => pair.Key, pair => pair.Value.IncomeExpense), periods);
        // 金額・費用区分・税率の共通検証を使用し、DB参照の有効期間/所属と最初のfieldを統合する。
        ReceiptValidationException? common = null;
        TResult result = default!;
        try
        {
            result = validate(input.Calculation, master);
        }
        catch (ReceiptValidationException error)
        {
            common = error;
        }
        for (var i = 0; i < input.Groups.Length; i++)
        {
            var group = input.Groups[i];
            var path = $"groups[{i}]";
            if (!categories.TryGetValue(group.CategoryId, out var category)) throw Missing();
            if (!InPeriod(day, category.ValidFrom, category.ValidTo)) throw ReceiptMasterError(path + ".categoryId", prior?.Groups.Any(row => row.Id == group.Id && row.CategoryId == group.CategoryId) == true);
            if (common is not null && (common.Field == path || common.Field == path + ".details")) throw LedgerPayload.Bad(common.Message, common.Field);
            for (var j = 0; j < group.Details.Length; j++)
            {
                var field = $"{path}.details[{j}]";
                var detail = group.Details[j];
                // 共通検証の同じ明細の入力/税率/費用エラーは対象人物より前に返す。
                if (common is not null && (common.Field == field || common.Field.StartsWith(field + ".", StringComparison.Ordinal)))
                {
                    if (common.Field == field + ".taxRate" || common.Field == field + ".expenseType")
                    {
                        var saved = prior?.Details.SingleOrDefault(row => row.Id == detail.Id);
                        var unchanged = saved is not null && (common.Field == field + ".taxRate"
                            ? !detail.Calculation.InvalidTaxRate && saved.TaxRate == detail.Calculation.TaxRate
                            : saved.ExpenseType.ToString() == detail.Calculation.ExpenseType &&
                                prior!.Groups.Any(row => row.Id == saved.GroupId && row.CategoryId == group.CategoryId));
                        throw ReceiptMasterError(common.Field, unchanged, common.Message);
                    }
                    throw LedgerPayload.Bad(common.Message, common.Field);
                }
                for (var k = 0; k < detail.PersonIds.Length; k++)
                {
                    var personId = detail.PersonIds[k];
                    if (!people.TryGetValue(personId, out var person)) throw Missing();
                    if (!InPeriod(day, person.ValidFrom, person.ValidTo))
                    {
                        var saved = prior?.Details.SingleOrDefault(row => row.Id == detail.Id);
                        var unchanged = saved is not null && prior!.People.Any(row => row.DetailId == saved.Id && row.PersonId == personId);
                        throw ReceiptMasterError($"{field}.personIds[{k}]", unchanged);
                    }
                }
            }
        }
        if (common is not null) throw LedgerPayload.Bad(common.Message, common.Field);
        return result;
    }

    private static bool InPeriod(DateOnly day, DateOnly? from, DateOnly? to) => (from is null || from <= day) && (to is null || day <= to);

    private static LedgerApiFault ReceiptMasterError(string field, bool unchanged, string message = "取引日に有効なマスタを指定してください。") =>
        new(400, "invalid_input", message, field, reason: unchanged ? "master_changed" : null);
}
