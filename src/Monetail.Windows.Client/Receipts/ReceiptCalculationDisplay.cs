using Monetail.Windows.Client.Ledgers;
using Monetail.Domain.Receipts;
using Monetail.Windows.Client.Transport;

namespace Monetail.Windows.Client.Receipts;

/// <summary>全件が計算可能な時だけ正式額を公開する。下書き・選択・ID・更新版は変更しない。</summary>
public sealed record ReceiptCalculationDisplay(ReceiptAmounts? Amounts, string? Field, string? Message,
    IReadOnlyDictionary<Guid, ReceiptTaxValidity> Taxes, IReadOnlyDictionary<Guid, int> Groups, IReadOnlyDictionary<Guid, int> Details)
{
    public static ReceiptCalculationDisplay Evaluate(ReceiptEditorState editor, TaxRatesInfo? history, DateOnly? day, bool headerConfirmed, bool viewingSavedReceipt = false)
    {
        var rates = ReceiptTaxRules.TaxedOn(history, day);
        var taxes = editor.Groups.SelectMany(g => g.Details).ToDictionary(d => d.Key, d => ReceiptTaxRules.Check(rates, d.Values.Tax));
        ReceiptCalculationDisplay Failed(string? field, string message) => new(null, field, message, taxes, new Dictionary<Guid, int>(), new Dictionary<Guid, int>());
        if (history is null) return Failed(null, "税率履歴を取得できていません。");
        if (day is null || !headerConfirmed) return Failed("transactionAt", "日時・周期の入力を確定してください。");
        if (taxes.Values.Any(v => v != ReceiptTaxValidity.Valid)) return Failed("groups", "未選択または取引日に適用できない税率があります。税率を再選択してください。");
        try
        {
            var input = FromApplied(editor, validateEditText: !viewingSavedReceipt);
            var result = ReceiptCalculator.Calculate(input);
            var groups = new Dictionary<Guid, int>(); var details = new Dictionary<Guid, int>();
            for (var i = 0; i < editor.Groups.Count; i++)
            {
                var group = editor.Groups[i]; groups[group.Key] = result.Groups[i].TotalAmount;
                for (var j = 0; j < group.Details.Count; j++) details[group.Details[j].Key] = result.Groups[i].Details[j].TotalAmount;
            }
            return new(result, null, null, taxes, groups, details);
        }
        catch (ReceiptValidationException error) { return Failed(error.Field, error.Message); }
        catch (ReceiptInputException error) { return Failed(error.Field, error.Message); }
    }

    /// <summary>表示専用。反映済み明細だけをコピーし、未反映フォームは読取/適用/破棄しない。</summary>
    private static ReceiptCalculationInput FromApplied(ReceiptEditorState editor, bool validateEditText)
    {
        string? Text(string? value, string field, string label, bool required = false) =>
            validateEditText ? ReceiptWriteRequest.NormalizeText(value, field, required, label) : value;

        var header = editor.Header;
        var at = Required(header.TransactionAt, "transactionAt");
        var shop = Text(header.ShopName, "shopName", "店名", required: true)!;
        var location = Text(header.ShopLocation, "shopLocation", "所在地");
        _ = Text(header.Memo, "memo", "レシートメモ");
        return new(at, shop, location,
            Required(header.TaxInclusionMode, "taxInclusionMode"), header.TaxRoundingMode ?? (TaxRoundingMode)(-1), header.RecurrenceInterval, header.RecurrenceUnit,
            editor.Groups.Select((group, i) =>
            {
                var groupPath = $"groups[{i}]";
                _ = Text(group.Memo, groupPath + ".memo", "科目メモ");
                var originalOrder = group.IsOriginalOrder;
                var details = group.Details.Select((row, j) =>
                {
                    var value = row.Values;
                    var path = $"{groupPath}.details[{j}]";
                    if (!value.Tax.IsSelected)
                        throw new ReceiptInputException(path + ".taxRate", "税率を選択してください。");
                    var name = Text(value.Name, path + ".name", "品名", required: true)!;
                    _ = Text(value.Memo, path + ".memo", "明細メモ");
                    return new ReceiptCalculationDetail(name, Required(value.UnitPrice, path + ".unitPrice"), Required(value.Quantity, path + ".quantity"),
                        Required(value.DiscountAmount, path + ".discountAmount"), Required(value.DiscountRate, path + ".discountRate"),
                        value.Tax.Rate, value.ExpenseType ?? (ExpenseType)(-1), value.OccurrenceType ?? (OccurrenceType)(-1), group.Order(j, originalOrder));
                }).ToArray();
                return new ReceiptCalculationGroup(group.CategoryId, details);
            }).ToArray());
    }
    private static T Required<T>(T? value, string field) where T : struct => value ?? throw new ReceiptInputException(field, "入力してください。");
}
