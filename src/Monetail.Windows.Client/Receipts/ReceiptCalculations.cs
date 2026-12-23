using Monetail.Domain.Receipts;
using Monetail.Windows.Client.Ledgers;

namespace Monetail.Windows.Client.Receipts;

/// <summary>保存用/編集中の値を変更せず、APIと同じ独立計算ライブラリに渡す。通信・画面操作は行わない。</summary>
public static class ReceiptCalculations
{
    public static ReceiptAmounts Calculate(ReceiptSnapshot snapshot) => ReceiptCalculator.Calculate(FromSnapshot(snapshot));
    public static ReceiptAmounts CalculateApplied(ReceiptEditorState editor) => ReceiptCalculator.Calculate(FromApplied(editor));
    public static ReceiptAmounts Calculate(ReceiptEditorState editor) => ReceiptCalculator.Calculate(FromEditor(editor));

    public static ReceiptCalculationInput FromSnapshot(ReceiptSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return new(snapshot.TransactionAt, snapshot.ShopName, snapshot.ShopLocation, snapshot.TaxInclusionMode, snapshot.TaxRoundingMode,
            snapshot.RecurrenceInterval, snapshot.RecurrenceUnit, snapshot.Groups?.Select(g => g is null ? null! :
                new ReceiptCalculationGroup(g.CategoryId, g.Details?.Select(d => d is null ? null! :
                    new ReceiptCalculationDetail(d.Name, d.UnitPrice, d.Quantity, d.DiscountAmount, d.DiscountRate,
                        d.TaxRate, d.ExpenseType, d.OccurrenceType, d.DisplayOrder)).ToArray()!)).ToArray()!);
    }

    public static ReceiptCalculationInput FromEditor(ReceiptEditorState editor)
    {
        ArgumentNullException.ThrowIfNull(editor);
        if (editor.HasUnappliedChanges) throw new ReceiptInputException("detailDraft", "明細を追加/更新するか、入力を明示的に破棄してください。");
        return FromApplied(editor);
    }

    /// <summary>表示専用。反映済み明細だけをコピーし、未反映フォームは読取/適用/破棄しない。</summary>
    public static ReceiptCalculationInput FromApplied(ReceiptEditorState editor, bool validateEditText = false)
    {
        ArgumentNullException.ThrowIfNull(editor);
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
