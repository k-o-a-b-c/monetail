namespace Monetail.Domain.Receipts;

/// <summary>入力単独の検証。呼出元の追加検証を既存の判定順序で挿入できる。I/Oは行わない。</summary>
public static class ReceiptValidation
{
    public static ParsedReceipt Parse(ReceiptCalculationInput input, IReceiptValidationChecks? checks = null)
    {
        var at = ParseHeader(input);
        var day = DateOnly.FromDateTime(at);
        checks?.Initialize(day);
        var groups = new List<ParsedGroup>(); var categories = new HashSet<Guid>(); var regular = false;
        for (var i = 0; i < input.Groups.Count; i++)
        {
            var group = input.Groups[i]; var field = $"groups[{i}]";
            if (group is null) throw Invalid(field, "科目を指定してください。");
            if (group.CategoryId == Guid.Empty || !categories.Add(group.CategoryId))
                throw Invalid(field + ".categoryId", "科目を重複なく指定してください。");
            checks?.ValidateCategory(group.CategoryId, field + ".categoryId");
            if (group.Details is null || group.Details.Count == 0) throw Invalid(field + ".details", "明細を1件以上指定してください。");
            var details = new List<ParsedDetail>();
            for (var j = 0; j < group.Details.Count; j++)
            {
                var detail = group.Details[j]; var path = $"{field}.details[{j}]";
                if (detail is null) throw Invalid(path, "明細を指定してください。");
                Int32(detail.DisplayOrder, path + ".displayOrder", nonNegative: true);
                Text(detail.Name, path + ".name", required: true);
                var price = Int32(detail.UnitPrice, path + ".unitPrice");
                var quantity = ParseQuantity(detail.Quantity, path + ".quantity");
                var discountAmount = Int32(detail.DiscountAmount, path + ".discountAmount");
                var discountRate = detail.DiscountRate ?? throw InvalidDecimal(path + ".discountRate");
                if (discountRate is < 0m or > 100m) throw Invalid(path + ".discountRate", "値引率は0〜100を指定してください。");
                if (detail.InvalidTaxRate) throw InvalidDecimal(path + ".taxRate");
                var taxRate = detail.TaxRate;
                checks?.ValidateTaxRate(taxRate, path + ".taxRate");
                if (!ReceiptExpenseType.IsKnown(detail.ExpenseType)) throw Invalid(path + ".expenseType", "費用区分を指定してください。");
                checks?.ValidateExpenseType(group.CategoryId, detail.ExpenseType, path + ".expenseType");
                if (detail.OccurrenceType is not ("Regular" or "Irregular" or "Temporary")) throw Invalid(path + ".occurrenceType", "発生区分を指定してください。");
                regular |= detail.OccurrenceType == "Regular";
                details.Add(new(price, quantity, discountAmount, discountRate, taxRate));
            }
            groups.Add(new(group.CategoryId, details.AsReadOnly()));
        }
        if (input.RecurrenceInterval is not null && !regular) throw Invalid("groups", "周期を設定する場合は定期の明細が必要です。");
        return new(at, input.TaxInclusionMode, input.TaxRoundingMode, groups.AsReadOnly());
    }

    public static DateTime ParseHeader(ReceiptCalculationInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.TransactionAt is not DateTime at || at.Ticks % TimeSpan.TicksPerSecond != 0)
            throw Invalid("transactionAt", "有効なローカル日時を秒まで指定してください。");
        Text(input.ShopName, "shopName", required: true, nonEmpty: true);
        Text(input.ShopLocation, "shopLocation", required: false);
        if (input.TaxInclusionMode is not (0 or 1)) throw Invalid("taxInclusionMode", "税込または税抜を指定してください。");
        if (input.TaxRoundingMode is not ("floor" or "half_up")) throw Invalid("taxRoundingMode", "税端数方式を指定してください。");
        if (input.RecurrenceInterval is long interval && (interval < 1 || interval > int.MaxValue))
            throw Invalid("recurrenceInterval", "周期の間隔は1以上のInt32整数を指定してください。");
        if (input.RecurrenceInterval is null && input.RecurrenceUnit is not null || input.RecurrenceInterval is not null && input.RecurrenceUnit is null)
            throw Invalid("recurrenceUnit", "周期の間隔と単位を両方指定するか、両方未設定にしてください。");
        if (input.RecurrenceUnit is not (null or "Week" or "Month" or "Year"))
            throw Invalid("recurrenceUnit", "週・月・年のいずれかを指定してください。");
        if (input.Groups is null || input.Groups.Count == 0) throw Invalid("groups", "科目を1件以上指定してください。");
        return DateTime.SpecifyKind(at, DateTimeKind.Unspecified);
    }

    private static void Text(string? value, string field, bool required, bool nonEmpty = false)
    {
        if (required && value is null || nonEmpty && value?.Length == 0 || value?.Length > 100)
            throw Invalid(field, "文字列は100 UTF-16コード単位以内で指定してください。");
        // Trim・空白除去・メモ上限等、未承認の書換えや入力条件は追加しない。
    }

    public static int ParseQuantity(long value, string field)
    {
        var quantity = Int32(value, field);
        if (quantity < 1)
            throw Invalid(field, "数量は1以上を指定してください。");
        return quantity;
    }

    private static int Int32(long value, string field, bool nonNegative = false)
    {
        if (value < (nonNegative ? 0 : int.MinValue) || value > int.MaxValue)
            throw Invalid(field, "Int32の範囲内の整数を指定してください。");
        return (int)value;
    }

    private static ReceiptValidationException InvalidDecimal(string field) =>
        Invalid(field, "正確にDecimalで表現できる数値文字列を指定してください。");

    public static ReceiptValidationException Invalid(string field, string message) => new(field, message);
}
