using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Monetail.Api.Features.Monetail.Ledgers;
using Monetail.Domain.Text;

namespace Monetail.Api.Features.Monetail.Receipts;

/// <summary>一覧の条件と、永続Data Protectionキーで保護した継続位置を扱う。</summary>
internal sealed record ReceiptListQuery(string Month, Guid? OwnerPersonId, Guid? PaymentMethodId, string? Search,
    string? Cursor, DateTime? From, DateTime? To)
{
    internal string? NormalizedSearch { get; } = Search is null ? null : SearchText.Normalize(Search);

    internal static ReceiptListQuery Read(IQueryCollection query, string? additionalKey = null)
    {
        string[] allowed = ["month", "ownerPersonId", "paymentMethodId", "q", "cursor"];
        foreach (var item in query)
            if (item.Value.Count != 1 || (!allowed.Contains(item.Key, StringComparer.OrdinalIgnoreCase) &&
                !string.Equals(item.Key, additionalKey, StringComparison.OrdinalIgnoreCase)))
                throw LedgerPayload.Bad("検索項目を確認してください。", item.Key);
        var month = query["month"].ToString(); DateTime? from = null, to = null;
        if (month != "all")
        {
            if (month.Length != 7 || !DateOnly.TryParseExact(month + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                throw LedgerPayload.Bad("年月をYYYY-MMまたはallで指定してください。", "month");
            from = date.ToDateTime(TimeOnly.MinValue);
            to = new DateTime(date.Year, date.Month, DateTime.DaysInMonth(date.Year, date.Month), 23, 59, 59);
        }
        string? Optional(string key) => query.TryGetValue(key, out var value) ? value.ToString() : null;
        Guid? Id(string key) => Optional(key) is string value ? LedgerPayload.QueryUuid(value, key) : null;
        return new(month, Id("ownerPersonId"), Id("paymentMethodId"), Optional("q"), Optional("cursor"), from, to);
    }

    internal static ReceiptListQuery ReadReceipts(IQueryCollection query)
    {
        var filter = Read(query);
        if (filter.Month != "all" && filter.Cursor is not null)
            throw LedgerPayload.Bad("月指定ではカーソルを指定できません。", "cursor");
        return filter;
    }

    private string Fingerprint => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { Month, OwnerPersonId = OwnerPersonId?.ToString("N"), PaymentMethodId = PaymentMethodId?.ToString("N"), Search = NormalizedSearch })));
    private static IDataProtector Protector(IDataProtectionProvider provider) => provider.CreateProtector("Monetail.ReceiptList.Cursor.v1");
    internal (DateTime TransactionAt, Guid ReceiptId)? Position(Guid ledger, IDataProtectionProvider provider)
    {
        if (Cursor is null) return null;
        try
        {
            var value = JsonSerializer.Deserialize<ReceiptListPosition>(Protector(provider).Unprotect(Cursor));
            if (value is null || value.LedgerId != ledger.ToString("N") || value.Conditions != Fingerprint ||
                !DateTime.TryParseExact(value.TransactionAt, "yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) ||
                !Guid.TryParseExact(value.ReceiptId, "N", out var id) || id == Guid.Empty) throw InvalidCursor();
            return (at, id);
        }
        catch (Exception error) when (error is CryptographicException or JsonException or FormatException or ArgumentException)
        { throw InvalidCursor(); }
    }
    internal string Next(Guid ledger, DateTime at, Guid id, IDataProtectionProvider provider) =>
        Protector(provider).Protect(JsonSerializer.Serialize(new ReceiptListPosition(ledger.ToString("N"), Fingerprint, at.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture), id.ToString("N"))));
    private static LedgerApiFault InvalidCursor() => new(400, "invalid_cursor", "続きの取得位置を確認できません。検索条件を指定し直してください。", "cursor");
}

internal sealed record ReceiptListPosition(string LedgerId, string Conditions, string TransactionAt, string ReceiptId);
