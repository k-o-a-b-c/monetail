using Monetail.Domain.Ledgers;
using Monetail.Domain.Masters;
using Monetail.Domain.Receipts;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;

namespace Monetail.Windows.Presentation.Receipts;

public sealed partial class ReceiptEditorViewModel
{
    private static bool EligiblePayment(DateOnly day, PaymentMethodInfo method, PersonInfo owner, PeoplePermissions permissions) =>
        LedgerWriteRules.CanWriteForPaymentOwner(permissions.CurrentRole, permissions.MyPersonId, owner.PersonId) &&
        PaymentMethodAvailability.IsActiveOn(day, (method.ValidFrom, method.ValidTo), (owner.ValidFrom, owner.ValidTo));

    public ReceiptPaymentChoice[] PaymentChoices()
    {
        var (people, payments, _, permissions) = Masters;
        var selected = Editor.Header.PaymentMethodId;
        var choices = new List<ReceiptPaymentChoice>();
        var canJudge = false;
        if (people is not null && payments is not null && ConfirmedDate is DateOnly day &&
            permissions is { CurrentRole: LedgerRole.Admin or LedgerRole.Editor })
        {
            canJudge = true;
            var owned = payments.PaymentMethods.ToLookup(p => p.OwnerPersonId);
            foreach (var owner in people.People.OrderByDescending(p => p.PersonId == permissions.MyPersonId))
                foreach (var method in owned[owner.PersonId])
                    if (EligiblePayment(day, method, owner, permissions))
                        choices.Add(new(method.PaymentMethodId, paymentName?.Invoke(method.PaymentMethodId) ?? method.Name));
        }
        var outside = selected is Guid id && !choices.Any(c => c.Id == id);
        PaymentInvalid = canJudge && outside;
        if (selected is Guid retained && outside)
        {
            var known = payments?.PaymentMethods.FirstOrDefault(p => p.PaymentMethodId == retained);
            choices.Add(new(retained, known is null ? "支払方法名未取得" : paymentName?.Invoke(retained) ?? known.Name));
        }
        return choices.ToArray();
    }

    public ReceiptPaymentChoice[] CategoryChoices()
    {
        if (ConfirmedDate is not DateOnly day || Masters.Categories is not { } categories)
            return [];
        var added = Editor.Groups.Select(g => g.CategoryId).ToHashSet();
        return categories.Categories.Where(c => !added.Contains(c.CategoryId) && ValidityPeriod.Contains(day, c.ValidFrom, c.ValidTo))
            .Select(c => new ReceiptPaymentChoice(c.CategoryId, c.Name)).ToArray();
    }

    public bool CanAddCategory(Guid? id) => !IsReadOnly && id is Guid key && ConfirmedDate is DateOnly day &&
        Editor.Groups.All(g => g.CategoryId != key) &&
        Masters.Categories?.Categories.Any(c => c.CategoryId == key && ValidityPeriod.Contains(day, c.ValidFrom, c.ValidTo)) == true;

    private string CategoryLabel(CategoryInfo? category, bool loaded)
    {
        var name = category?.Name ?? "科目名未取得";
        return loaded && ConfirmedDate is DateOnly day && (category is null || !ValidityPeriod.Contains(day, category.ValidFrom, category.ValidTo))
            ? name + "（要修正）" : name;
    }

    public void RebuildGroups()
    {
        var source = Masters.Categories;
        var categories = (source?.Categories ?? []).Select((c, index) => (c, index)).ToDictionary(p => p.c.CategoryId);
        Groups = Editor.Groups.OrderBy(g => categories.TryGetValue(g.CategoryId, out var entry) ? entry.index : int.MaxValue).ThenBy(g => g.CategoryId)
            .Select(g => new ReceiptCategoryRow(g.Key, g.CategoryId, CategoryLabel(categories.GetValueOrDefault(g.CategoryId).c, source is not null))).ToArray();
    }

    public void RefreshNames()
    {
        var categories = Masters.Categories?.Categories.ToDictionary(c => c.CategoryId);
        foreach (var row in Groups)
            row.SetName(CategoryLabel(categories?.GetValueOrDefault(row.CategoryId), categories is not null));
    }

    public IEnumerable<(Guid Id, string Name)> PeopleChoices()
    {
        var m = Masters;
        var selected = DetailInput?.Values.PersonIds.ToHashSet() ?? [];
        foreach (var person in (m.People?.People ?? []).OrderByDescending(p => p.PersonId == m.Permissions?.MyPersonId))
        {
            var retained = selected.Remove(person.PersonId);
            var eligible = ConfirmedDate is DateOnly day && ValidityPeriod.Contains(day, person.ValidFrom, person.ValidTo);
            if (eligible || retained)
                yield return (person.PersonId, person.Name + (!eligible && ConfirmedDate.HasValue ? "（要再選択）" : ""));
        }
        foreach (var id in selected)
            yield return (id, m.People is not null && ConfirmedDate.HasValue ? "人物名未取得（要再選択）" : "人物名未取得");
    }

    // PrepareSaveの入口で反映済みの全科目・全明細を検証する。
    private void ValidateReferences(ReceiptSnapshot snapshot)
    {
        if (ConfirmedDate is not DateOnly day || day != DateOnly.FromDateTime(snapshot.TransactionAt))
            throw new ReceiptInputException("transactionAt", "取引日を確認してください。");
        var (people, payments, categories, permissions) = Masters;
        if (IsReadOnly || people is null || payments is null || categories is null || permissions?.CurrentRole is null || TaxHistory is null)
            throw new ReceiptInputException("masters", "権限・マスタ情報を確認できるまで保存できません。");
        var persons = people.People.ToDictionary(p => p.PersonId);
        var method = payments.PaymentMethods.FirstOrDefault(p => p.PaymentMethodId == snapshot.PaymentMethodId);
        if (method is null || !persons.TryGetValue(method.OwnerPersonId, out var owner) || !EligiblePayment(day, method, owner, permissions))
            throw new ReceiptInputException("paymentMethodId", "支払方法を選び直してください。");
        var active = categories.Categories.Where(c => ValidityPeriod.Contains(day, c.ValidFrom, c.ValidTo)).ToDictionary(c => c.CategoryId);
        var rates = ReceiptTaxRates.TaxedOn(day, TaxHistory.Rates);
        for (var i = 0; i < snapshot.Groups.Count; i++)
        {
            var group = snapshot.Groups[i];
            if (!active.TryGetValue(group.CategoryId, out var category))
                throw new ReceiptInputException($"groups[{i}].categoryId", "取引日に適用できない科目を修正してください。");
            for (var j = 0; j < group.Details.Count; j++)
            {
                var detail = group.Details[j];
                if (!ReceiptExpenseType.IsAllowed(category.IncomeExpense, detail.ExpenseType))
                    throw new ReceiptInputException($"groups[{i}].details[{j}].expenseType", "科目の収支区分に合う費用区分を選択してください。");
                if (!ReceiptTaxRates.IsAllowed(detail.TaxRate, rates))
                    throw new ReceiptInputException($"groups[{i}].details[{j}].taxRate", "税率を選び直してください。");
                for (var k = 0; k < detail.PersonIds.Count; k++)
                    if (!persons.TryGetValue(detail.PersonIds[k], out var person) || !ValidityPeriod.Contains(day, person.ValidFrom, person.ValidTo))
                        throw new ReceiptInputException($"groups[{i}].details[{j}].personIds[{k}]", "対象人物を選び直してください。");
            }
        }
    }
}
