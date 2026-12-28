using System.Globalization;
using System.Text.Json;
using Monetail.Api.Features.Monetail.Ledgers;
using Monetail.Domain.Text;

namespace Monetail.Api.Features.Monetail.Balances;

/// <summary>形式を検証し、要求の同一性に必要な正規化を済ませた残高変更行。</summary>
internal sealed record BalanceChange(Guid? BalanceId, DateOnly Date, Guid PaymentMethodId,
    long? Balance, long? ValuationAmount, string? Memo, Guid? Revision)
{
    internal bool HasAmounts => Balance.HasValue || ValuationAmount.HasValue;

    internal static BalanceChange[] Read(LedgerPayload payload)
    {
        var array = payload.Value("balances");
        if (array.ValueKind != JsonValueKind.Array)
            throw Invalid("balances");

        var result = new List<BalanceChange>(array.GetArrayLength());
        foreach (var item in array.EnumerateArray())
        {
            var path = $"balances[{result.Count}]";
            if (item.ValueKind != JsonValueKind.Object)
                throw Invalid(path);
            foreach (var property in item.EnumerateObject())
                if (property.Name is not ("balanceId" or "date" or "paymentMethodId" or "balance" or "valuationAmount" or "memo" or "revision"))
                    throw LedgerPayload.Bad("入力項目を確認してください。");

            JsonElement Get(string name) => item.TryGetProperty(name, out var v) ? v : throw Invalid($"{path}.{name}");
            Guid? Uuid(string name)
            {
                var value = Get(name);
                if (value.ValueKind == JsonValueKind.Null)
                    return null;
                return value.ValueKind == JsonValueKind.String && value.TryGetGuid(out var id) && id != Guid.Empty
                    ? id : throw Invalid($"{path}.{name}");
            }
            long? Amount(string name)
            {
                var value = Get(name);
                if (value.ValueKind == JsonValueKind.Null)
                    return null;
                // 標準解析が末尾で読み飛ばすNULは金額文字列として受理しない。
                return value.ValueKind == JsonValueKind.String && value.GetString() is { } s && !s.Contains('\0') &&
                    long.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var amount)
                    ? amount : throw Invalid($"{path}.{name}");
            }

            var id = Uuid("balanceId");
            var revision = Uuid("revision");
            if (id.HasValue != revision.HasValue)
                throw Invalid(path + (id.HasValue ? ".revision" : ".balanceId"));
            var date = Get("date");
            if (date.ValueKind != JsonValueKind.String || date.GetString() is not { Length: 10 } text || !DateOnly.TryParseExact(text,
                "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
                throw Invalid(path + ".date");
            var memo = Get("memo").ValueKind switch
            {
                JsonValueKind.Null => null,
                JsonValueKind.String => SavedText.Normalize(item.GetProperty("memo").GetString()!),
                _ => throw Invalid(path + ".memo")
            };
            result.Add(new(id, day, Uuid("paymentMethodId") ?? throw Invalid(path + ".paymentMethodId"),
                Amount("balance"), Amount("valuationAmount"), memo is "" ? null : memo, revision));
        }
        return result.ToArray();
    }

    internal static LedgerApiFault Invalid(string path) => LedgerPayload.Bad("入力項目・型・値を確認してください。", path);
}
