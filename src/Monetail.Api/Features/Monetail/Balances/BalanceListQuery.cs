using System.Globalization;
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Monetail.Api.Features.Monetail.Ledgers;

namespace Monetail.Api.Features.Monetail.Balances;

internal sealed record BalanceListQuery(DateOnly? From, DateOnly? To, Guid? Owner, Guid? Payment, string? Cursor)
{
    internal static BalanceListQuery Read(IQueryCollection query)
    {
        if (query.ContainsKey("date"))
        {
            var day = RequiredDay(query);
            return new(day, day, null, null, null);
        }

        string[] allowed = ["month", "ownerPersonId", "paymentMethodId", "cursor"];
        foreach (var pair in query)
            if (pair.Value.Count != 1 || !allowed.Contains(pair.Key, StringComparer.OrdinalIgnoreCase))
                throw LedgerPayload.Bad("検索項目を確認してください。", pair.Key);

        DateOnly? from = null;
        DateOnly? to = null;
        var month = query["month"].ToString();
        if (month != "all")
        {
            var first = ParseDate(month + "-01", "month");
            from = first;
            to = new DateOnly(first.Year, first.Month, DateTime.DaysInMonth(first.Year, first.Month));
        }

        var cursor = query.TryGetValue("cursor", out var c) ? c.ToString() : null;
        if (from.HasValue && cursor is not null)
            throw LedgerPayload.Bad("月指定ではカーソルを指定できません。", "cursor");
        Guid? Id(string name) => query.TryGetValue(name, out var value) ? LedgerPayload.QueryUuid(value.ToString(), name) : null;
        return new(from, to, Id("ownerPersonId"), Id("paymentMethodId"), cursor);
    }

    internal static DateOnly RequiredDay(IQueryCollection query)
    {
        foreach (var pair in query)
            if (!pair.Key.Equals("date", StringComparison.OrdinalIgnoreCase) || pair.Value.Count != 1)
                throw LedgerPayload.Bad("検索項目を確認してください。", pair.Key);
        return ParseDate(query["date"].ToString(), "date");
    }

    private static DateOnly ParseDate(string value, string field) =>
        value.Length == 10 && DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
            ? day : throw LedgerPayload.Bad("日付または年月の指定を確認してください。", field);

    // 全期間だけが継続可能。機能・家計簿・解析済みの絞り込み条件をpurposeで区別する。
    private IDataProtector Protector(Guid ledger, IDataProtectionProvider provider) =>
        provider.CreateProtector($"Monetail.BalanceList.Cursor.v1:{ledger:N}:{Owner:N}:{Payment:N}");

    internal string Next(Guid ledger, IDataProtectionProvider provider, DateOnly lastDay) =>
        Protector(ledger, provider).Protect(lastDay.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

    internal DateOnly? Position(Guid ledger, IDataProtectionProvider provider)
    {
        if (Cursor is null)
            return null;
        try
        {
            if (DateOnly.TryParseExact(Protector(ledger, provider).Unprotect(Cursor), "yyyy-MM-dd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
                return day;
        }
        catch (Exception error) when (error is CryptographicException or FormatException or ArgumentException)
        {
            // 条件不一致・破損などの違いを外部へ公開しない。
        }
        throw new LedgerApiFault(400, "invalid_cursor", "続きの取得位置を確認できません。検索条件を指定し直してください。", "cursor");
    }
}
