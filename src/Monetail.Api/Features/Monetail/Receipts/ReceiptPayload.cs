using Monetail.Domain.Text;
using Monetail.Domain.Receipts;
using System.Globalization;
using System.Text.Json;
using Monetail.Api.Features.Monetail.Ledgers;

namespace Monetail.Api.Features.Monetail.Receipts;

/// <summary>HTTPの型・省略・重複項目とD形式IDを検証する。業務値の検証は工程2へ渡す。</summary>
internal sealed record ReceiptPayload(Guid RequestId, Guid? Revision, Guid PaymentMethodId, string? Memo,
    string TransactionAt, DateTime LocalTransactionAt, string ShopName, string? ShopLocation,
    TaxInclusionMode TaxInclusionMode, TaxRoundingMode TaxRoundingMode, long? RecurrenceInterval, RecurrenceUnit? RecurrenceUnit, bool IsProvisional, ReceiptPayloadGroup[] Groups)
{
    internal static ReceiptPayload Decode(JsonElement root, bool update, BusinessRequestId requestKey)
    {
        var allowed = new[] { "transactionAt", "shopName", "shopLocation", "paymentMethodId", "taxInclusionMode",
            "taxRoundingMode", "recurrenceInterval", "recurrenceUnit", "memo", "isProvisional", "groups" }.Concat(update ? ["revision"] : System.Array.Empty<string>()).ToArray();
        Object(root, "", allowed);
        Guid? revision = update ? Uuid(Value(root, "revision"), "revision") : null;
        var at = Text(root, "transactionAt")!;
        var transactionAt = ReadTransactionAt(at) ?? throw Bad("transactionAt");
        var shop = SavedText.Normalize(Text(root, "shopName")!);
        var location = OptionalSavedText(root, "shopLocation");
        var payment = Uuid(Value(root, "paymentMethodId"), "paymentMethodId");
        var inclusion = NamedValue<TaxInclusionMode>(Text(root, "taxInclusionMode")!, ignoreCase: true);
        var rounding = NamedValue<TaxRoundingMode>(Text(root, "taxRoundingMode")!, ignoreCase: true);
        var intervalValue = Value(root, "recurrenceInterval");
        var interval = intervalValue.ValueKind == JsonValueKind.Null ? (long?)null : Integer(intervalValue, "recurrenceInterval");
        var unitName = Text(root, "recurrenceUnit", nullable: true);
        RecurrenceUnit? unit = unitName is null ? null : NamedValue<RecurrenceUnit>(unitName, ignoreCase: true);
        var memo = OptionalSavedText(root, "memo");
        var provisional = Value(root, "isProvisional").ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw Bad("isProvisional")
        };
        var groups = new List<ReceiptPayloadGroup>(); var index = 0;
        foreach (var value in Array(Value(root, "groups"), "groups"))
        {
            var path = $"groups[{index++}]";
            Object(value, path, "groupId", "categoryId", "memo", "details");
            var groupId = OptionalId(value, "groupId", path, update);
            var category = Uuid(Value(value, "categoryId", path), path + ".categoryId");
            var groupMemo = OptionalSavedText(value, "memo", path);
            var details = new List<ReceiptPayloadDetail>();
            var j = 0;
            foreach (var line in Array(Value(value, "details", path), path + ".details"))
            {
                var field = $"{path}.details[{j++}]";
                Object(line, field, "detailId", "displayOrder", "name", "unitPrice", "quantity", "discountAmount", "discountRate", "taxRate", "expenseType", "occurrenceType", "memo", "personIds");
                var detailId = OptionalId(line, "detailId", field, update);
                var order = Integer(Value(line, "displayOrder", field), field + ".displayOrder");
                var name = SavedText.Normalize(Text(line, "name", field)!);
                var price = Integer(Value(line, "unitPrice", field), field + ".unitPrice");
                var quantity = Integer(Value(line, "quantity", field), field + ".quantity");
                var discount = Integer(Value(line, "discountAmount", field), field + ".discountAmount");
                var discountRate = Text(line, "discountRate", field);
                var tax = Text(line, "taxRate", field, nullable: true);
                var expense = Text(line, "expenseType", field);
                var occurrence = Text(line, "occurrenceType", field);
                var detailMemo = OptionalSavedText(line, "memo", field);
                var people = new List<Guid>();
                var k = 0;
                foreach (var person in Array(Value(line, "personIds", field), field + ".personIds"))
                {
                    var personField = $"{field}.personIds[{k++}]"; var id = Uuid(person, personField);
                    if (people.Contains(id)) throw Bad(personField);
                    people.Add(id);
                }
                var rate = ReadDecimal(discountRate) ?? throw Bad(field + ".discountRate");
                var taxRate = tax is null ? (decimal?)null : ReadDecimal(tax) ?? throw Bad(field + ".taxRate");
                details.Add(new(detailId, detailMemo, people.ToArray(),
                    name!, price, quantity, discount, rate, taxRate, expense!, occurrence!, order,
                    Numeric(discountRate!, rate), tax is null ? null : Numeric(tax, taxRate)));
            }
            groups.Add(new(groupId, category, groupMemo, details.ToArray()));
        }
        return new(requestKey.Require(), revision, payment, memo, at, transactionAt, shop!, location, inclusion, rounding, interval, unit, provisional, groups.ToArray());
    }

    internal ReceiptCalculationInput ToCalculationInput() => new(LocalTransactionAt, ShopName, ShopLocation,
        TaxInclusionMode, TaxRoundingMode, RecurrenceInterval, RecurrenceUnit,
        Groups.Select(group => new ReceiptCalculationGroup(group.CategoryId,
            group.Details.Select(detail => new ReceiptCalculationDetail(detail.Name, detail.UnitPrice, detail.Quantity,
                detail.DiscountAmount, detail.DiscountRate, detail.TaxRate, NamedValue<ExpenseType>(detail.ExpenseType),
                NamedValue<OccurrenceType>(detail.OccurrenceType), detail.DisplayOrder)).ToArray())).ToArray());

    // 未定義値は未設定にせず、業務検証の元の位置で拒否する。
    private static T NamedValue<T>(string name, bool ignoreCase = false) where T : struct, Enum =>
        Enum.TryParse<T>(name, ignoreCase, out var value) &&
        string.Equals(Enum.GetName(value), name, ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
            ? value : (T)Enum.ToObject(typeof(T), -1);

    private static Guid Uuid(JsonElement value, string field)
    {
        if (value.ValueKind != JsonValueKind.String || !value.TryGetGuid(out var id) || id == Guid.Empty) throw Bad(field);
        return id;
    }
    private static Guid? OptionalId(JsonElement value, string key, string path, bool update)
    {
        if (!value.TryGetProperty(key, out var id)) return null;
        if (!update) throw Bad(path + "." + key);
        return Uuid(id, path + "." + key);
    }
    private static void Object(JsonElement value, string path, params string[] allowed)
    {
        if (value.ValueKind != JsonValueKind.Object) throw Bad(path);
        foreach (var property in value.EnumerateObject())
            if (!allowed.Contains(property.Name, StringComparer.Ordinal))
                throw Bad(null);
    }
    private static JsonElement Value(JsonElement value, string key, string path = "") => value.TryGetProperty(key, out var result) ? result : throw Bad(path.Length == 0 ? key : path + "." + key);
    private static string? Text(JsonElement value, string key, string path = "", bool nullable = false)
    {
        var item = Value(value, key, path);
        if (nullable && item.ValueKind == JsonValueKind.Null) return null;
        if (item.ValueKind != JsonValueKind.String) throw Bad(path.Length == 0 ? key : path + "." + key);
        return item.GetString();
    }
    // 旧保存値も含め、厳密な空文字だけを値なしとして扱う。
    internal static string? EmptyAsNull(string? value) => value is "" ? null : value;
    private static string? OptionalSavedText(JsonElement value, string key, string path = "")
    {
        var memo = Text(value, key, path, nullable: true);
        return memo is null ? null : EmptyAsNull(SavedText.Normalize(memo));
    }
    internal void ValidateSavedText()
    {
        Check(ShopName, "shopName", required: true);
        Check(ShopLocation, "shopLocation");
        Check(Memo, "memo");
        for (var i = 0; i < Groups.Length; i++)
        {
            var group = Groups[i];
            Check(group.Memo, $"groups[{i}].memo");
            for (var j = 0; j < group.Details.Length; j++)
            {
                var detail = group.Details[j];
                Check(detail.Name, $"groups[{i}].details[{j}].name", required: true);
                Check(detail.Memo, $"groups[{i}].details[{j}].memo");
            }
        }

        static void Check(string? value, string field, bool required = false)
        {
            if (!SavedText.IsValidNormalized(value, required))
                throw Bad(field);
        }
    }

    private static IEnumerable<JsonElement> Array(JsonElement value, string path) => value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : throw Bad(path);
    private static long Integer(JsonElement value, string path) => value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var result) ? result : throw Bad(path);
    private static LedgerApiFault Bad(string? field) => LedgerPayload.Bad("入力項目・型を確認してください。", field);

    internal string Canonical() => JsonSerializer.Serialize(new
    {
        TransactionAt, ShopName, ShopLocation, PaymentMethodId = PaymentMethodId.ToString("N"),
        // 成功記録との照合に限り、従来の数値と端数方式の文字列を使う。
        TaxInclusionMode = (int)TaxInclusionMode,
        TaxRoundingMode = TaxRoundingMode switch
        {
            global::Monetail.Domain.Receipts.TaxRoundingMode.Floor => "floor",
            global::Monetail.Domain.Receipts.TaxRoundingMode.HalfUp => "half_up",
            _ => null
        },
        RecurrenceInterval, RecurrenceUnit = RecurrenceUnit?.ToString(), Memo,
        Groups = Groups.OrderBy(g => g.CategoryId).Select(g => new
        {
            Id = g.Id?.ToString("N"), CategoryId = g.CategoryId.ToString("N"), g.Memo,
            Details = g.Details.Select(d => JsonSerializer.Serialize(new
            {
                Id = d.Id?.ToString("N"), d.Name, d.DisplayOrder, d.UnitPrice, d.Quantity, d.DiscountAmount,
                DiscountRate = d.CanonicalDiscountRate, TaxRate = d.CanonicalTaxRate,
                d.ExpenseType, d.OccurrenceType, d.Memo, PersonIds = d.PersonIds.Order().Select(id => id.ToString("N"))
            })).Order(StringComparer.Ordinal)
        })
    });
    internal static DateTime? ReadTransactionAt(string? value)
    {
        // .NET 11は24:00:00を翌日へ繰り越すため、入力の暦日が変わる表記は受理しない。
        return value is { Length: 19 } && !value.AsSpan(11, 3).SequenceEqual("24:") &&
            DateTime.TryParseExact(value, "yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)
            ? at : null;
    }

    internal static decimal? ReadDecimal(string? value)
    {
        const NumberStyles style = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;
        if (value is null || !decimal.TryParse(value, style, CultureInfo.InvariantCulture, out var parsed) ||
            Canonical(value) != Canonical(parsed.ToString("0.############################", CultureInfo.InvariantCulture)))
            return null;
        return parsed;
    }

    private static string Canonical(string value)
    {
        var negative = value.StartsWith('-'); var parts = value.TrimStart('+', '-').Split('.');
        var whole = parts[0].TrimStart('0'); if (whole.Length == 0) whole = "0";
        var fraction = parts.Length == 2 ? parts[1].TrimEnd('0') : "";
        return (negative && (whole != "0" || fraction.Length > 0) ? "-" : "") + whole + (fraction.Length > 0 ? "." + fraction : "");
    }

    private static string Numeric(string raw, decimal? value) =>
        value?.ToString("0.############################", CultureInfo.InvariantCulture) ?? "invalid:" + raw;
}

internal sealed record ReceiptPayloadGroup(Guid? Id, Guid CategoryId, string? Memo, ReceiptPayloadDetail[] Details);
internal sealed record ReceiptPayloadDetail(Guid? Id, string? Memo, Guid[] PersonIds, string Name, long UnitPrice, long Quantity, long DiscountAmount,
    decimal DiscountRate, decimal? TaxRate, string ExpenseType, string OccurrenceType, long DisplayOrder,
    string CanonicalDiscountRate, string? CanonicalTaxRate);
public sealed record ReceiptWriteResult(int Status, Guid ReceiptId);
