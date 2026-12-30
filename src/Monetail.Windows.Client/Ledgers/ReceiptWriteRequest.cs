using Monetail.Domain.Text;
using System.Text.Json.Serialization;
using Monetail.Domain.Receipts;
using Monetail.Windows.Client.Transport;

namespace Monetail.Windows.Client.Ledgers;

public sealed record ReceiptSnapshot(DateTime TransactionAt, string ShopName, string? ShopLocation, Guid PaymentMethodId,
    TaxInclusionMode TaxInclusionMode, TaxRoundingMode TaxRoundingMode, int? RecurrenceInterval, RecurrenceUnit? RecurrenceUnit, string? Memo,
    IReadOnlyList<ReceiptGroupSnapshot> Groups, bool IsProvisional);
public sealed record ReceiptGroupSnapshot(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? GroupId,
    Guid CategoryId, string? Memo, IReadOnlyList<ReceiptDetailSnapshot> Details);
public sealed record ReceiptDetailSnapshot(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? DetailId,
    int DisplayOrder, string Name, int UnitPrice, int Quantity, int DiscountAmount, decimal DiscountRate, decimal? TaxRate,
    ExpenseType ExpenseType, OccurrenceType OccurrenceType, string? Memo, IReadOnlyList<Guid> PersonIds);
public enum ReceiptWriteOperation { Create, Update, Delete }

/// <summary>一操作の対象・版・JSONを固定する。入力の配列を後で変更しても再送本文は変わらない。</summary>
public sealed class ReceiptWriteRequest
{
    public Guid RequestId { get; } = Guid.NewGuid();
    public Guid LedgerId { get; }
    public Guid? ReceiptId { get; }
    public Guid? Revision { get; }
    public ReceiptWriteOperation Operation { get; }
    internal byte[]? Body { get; }
    public int BodyByteCount => Body?.Length ?? 0;
    private ReceiptWriteRequest(Guid ledgerId, Guid? receiptId, Guid? revision, ReceiptWriteOperation operation, ReceiptSnapshot? snapshot)
    {
        ReceiptQueries.Id(ledgerId, "ledgerId");
        if (receiptId is Guid id) ReceiptQueries.Id(id, "receiptId");
        if (revision is Guid version) ReceiptQueries.Id(version, "revision");

        LedgerId = ledgerId; ReceiptId = receiptId; Revision = revision; Operation = operation;
        if (operation == ReceiptWriteOperation.Delete) return;
        Body = Encode(revision, snapshot!);
    }

    public static int MeasureBody(Guid? revision, ReceiptSnapshot snapshot) => Encode(revision, snapshot).Length;

    private static byte[] Encode(Guid? revision, ReceiptSnapshot snapshot)
    {
        snapshot = ValidateSnapshot(snapshot, prepareForWrite: true);
        var body = new Dictionary<string, object?>();
        if (revision is not null) body["revision"] = revision;
        body["transactionAt"] = snapshot.TransactionAt;
        body["shopName"] = snapshot.ShopName;
        body["shopLocation"] = snapshot.ShopLocation;
        body["paymentMethodId"] = snapshot.PaymentMethodId; body["taxInclusionMode"] = snapshot.TaxInclusionMode; body["taxRoundingMode"] = snapshot.TaxRoundingMode;
        body["recurrenceInterval"] = snapshot.RecurrenceInterval; body["recurrenceUnit"] = snapshot.RecurrenceUnit;
        body["isProvisional"] = snapshot.IsProvisional;
        body["memo"] = snapshot.Memo;
        body["groups"] = snapshot.Groups.Select((group, i) => group with {
            Memo = NormalizeText(group.Memo, $"groups[{i}].memo"),
            Details = group.Details.Select((row, j) => row with
            {
                Memo = NormalizeText(row.Memo, $"groups[{i}].details[{j}].memo")
            }).ToArray()
        }).ToArray();
        return ReceiptJson.Serialize(body);
    }
    public static ReceiptWriteRequest Create(Guid ledgerId, ReceiptSnapshot snapshot) => new(ledgerId, null, null, ReceiptWriteOperation.Create, snapshot ?? throw new ArgumentNullException(nameof(snapshot)));
    public static ReceiptWriteRequest Update(Guid ledgerId, Guid receiptId, Guid revision, ReceiptSnapshot snapshot) => new(ledgerId, receiptId, revision, ReceiptWriteOperation.Update, snapshot ?? throw new ArgumentNullException(nameof(snapshot)));
    public static ReceiptWriteRequest Delete(Guid ledgerId, Guid receiptId, Guid revision) => new(ledgerId, receiptId, revision, ReceiptWriteOperation.Delete, null);
    // エラー時だけ固定済み送信本文を参照し、実際に存在する0始まりの項目パスと照合する。
    internal bool HasMasterField(string field)
    {
        if (field == "paymentMethodId")
            return true;
        using var document = System.Text.Json.JsonDocument.Parse(Body!);
        var groups = document.RootElement.GetProperty("groups");
        for (var i = 0; i < groups.GetArrayLength(); i++)
        {
            var group = $"groups[{i}].";
            if (!field.StartsWith(group, StringComparison.Ordinal))
                continue;
            if (field == group + "categoryId")
                return true;
            var details = groups[i].GetProperty("details");
            for (var j = 0; j < details.GetArrayLength(); j++)
            {
                var detail = $"{group}details[{j}].";
                if (!field.StartsWith(detail, StringComparison.Ordinal))
                    continue;
                if (field == detail + "expenseType" || field == detail + "taxRate")
                    return true;
                var people = details[j].GetProperty("personIds");
                for (var k = 0; k < people.GetArrayLength(); k++)
                    if (field == $"{detail}personIds[{k}]")
                        return true;
                return false;
            }
            return false;
        }
        return false;
    }
    internal void CheckTarget(Guid ledger, ReceiptWriteOperation operation)
    {
        if (LedgerId != ledger || Operation != operation) throw new ReceiptInputException("requestId", "元の家計簿・操作の要求を使用してください。");
    }
    internal static ReceiptSnapshot ValidateSnapshot(ReceiptSnapshot snapshot, bool prepareForWrite = false)
    {
        static void Check(bool valid, string field) { if (!valid) throw new ReceiptInputException(field, "入力内容を確認してください。"); }
        Check(snapshot.TransactionAt.Ticks % TimeSpan.TicksPerSecond == 0, "transactionAt");
        var shopName = NormalizeText(snapshot.ShopName, "shopName", required: true)!;
        var shopLocation = NormalizeText(snapshot.ShopLocation, "shopLocation");
        var memo = NormalizeText(snapshot.Memo, "memo");
        ReceiptQueries.Id(snapshot.PaymentMethodId, "paymentMethodId");
        Check(Enum.IsDefined(snapshot.TaxInclusionMode), "taxInclusionMode"); Check(Enum.IsDefined(snapshot.TaxRoundingMode), "taxRoundingMode");
        Check(snapshot.RecurrenceInterval is null or > 0, "recurrenceInterval");
        Check((snapshot.RecurrenceInterval is null) == (snapshot.RecurrenceUnit is null) && (snapshot.RecurrenceUnit is null || Enum.IsDefined(snapshot.RecurrenceUnit.Value)), "recurrenceUnit");
        Check(snapshot.Groups is { Count: > 0 }, "groups");
        var normalizedGroups = prepareForWrite ? new ReceiptGroupSnapshot[snapshot.Groups!.Count] : null;
        var categories = new HashSet<Guid>(); var groups = new HashSet<Guid>(); var details = new HashSet<Guid>(); var regular = false;
        for (var i = 0; i < snapshot.Groups!.Count; i++)
        {
            var group = snapshot.Groups[i]; var path = $"groups[{i}]"; Check(group is not null, path);
            ReceiptQueries.Id(group!.CategoryId, path + ".categoryId"); Check(categories.Add(group.CategoryId), path + ".categoryId");
            if (group.GroupId is Guid groupId) { ReceiptQueries.Id(groupId, path + ".groupId"); Check(groups.Add(groupId), path + ".groupId"); }
            Check(group.Details is { Count: > 0 }, path + ".details");
            var normalizedDetails = prepareForWrite ? new ReceiptDetailSnapshot[group.Details!.Count] : null;
            for (var j = 0; j < group.Details!.Count; j++)
            {
                var row = group.Details[j]; var field = $"{path}.details[{j}]"; Check(row is not null, field);
                if (row!.DetailId is Guid detailId) { ReceiptQueries.Id(detailId, field + ".detailId"); Check(details.Add(detailId), field + ".detailId"); }
                var name = ValidateDetail(row, field);
                if (normalizedDetails is not null)
                    normalizedDetails[j] = row with { Name = name };
                regular |= row.OccurrenceType == OccurrenceType.Regular;
            }
            if (normalizedGroups is not null)
                normalizedGroups[i] = group with { Details = normalizedDetails! };
        }
        Check(snapshot.RecurrenceInterval is null || regular, "groups");
        return normalizedGroups is null ? snapshot : snapshot with { ShopName = shopName, ShopLocation = shopLocation, Memo = memo, Groups = normalizedGroups };
    }
    internal static string? NormalizeText(string? value, string field, bool required = false, string? label = null)
    {
        if (SavedText.TryNormalize(value, required, out var normalized))
            return normalized;

        var message = label switch
        {
            null => "入力内容を確認してください。",
            _ when required && string.IsNullOrWhiteSpace(value) => $"{label}を入力してください。",
            _ => $"{label}は{SavedText.MaxLength}文字以内で入力してください。"
        };
        throw new ReceiptInputException(field, message);
    }

    internal static string ValidateDetail(ReceiptDetailSnapshot row, string field, string? nameLabel = null)
    {
        static void Check(bool valid, string field) { if (!valid) throw new ReceiptInputException(field, "入力内容を確認してください。"); }
        Check(row.DisplayOrder >= 0, field + ".displayOrder");
        var name = NormalizeText(row.Name, field + ".name", required: true, label: nameLabel)!;
        Check(row.Quantity > 0, field + ".quantity"); Check(row.DiscountRate is >= 0 and <= 100, field + ".discountRate");
        Check(Enum.IsDefined(row.ExpenseType), field + ".expenseType");
        Check(Enum.IsDefined(row.OccurrenceType), field + ".occurrenceType");
        Check(row.PersonIds is not null, field + ".personIds"); var people = new HashSet<Guid>();
        for (var k = 0; k < row.PersonIds!.Count; k++) { var person = row.PersonIds[k]; ReceiptQueries.Id(person, field + $".personIds[{k}]"); Check(people.Add(person), field + $".personIds[{k}]"); }
        return name;
    }

}
