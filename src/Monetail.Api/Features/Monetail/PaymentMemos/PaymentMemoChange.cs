using System.Globalization;
using System.Text.Json;
using Monetail.Api.Features.Monetail.Ledgers;
using Monetail.Domain.Text;

namespace Monetail.Api.Features.Monetail.PaymentMemos;

internal sealed record PaymentMemoChange(Guid PaymentMethodId, DateOnly? CheckDate, string? Memo, Guid? Revision)
{
    internal static PaymentMemoChange[] Read(LedgerPayload payload)
    {
        var array = payload.Value("paymentMemos");
        if (array.ValueKind != JsonValueKind.Array)
            throw Invalid("paymentMemos");

        var result = new List<PaymentMemoChange>(array.GetArrayLength());
        foreach (var row in array.EnumerateArray())
        {
            var path = $"paymentMemos[{result.Count}]";
            if (row.ValueKind != JsonValueKind.Object)
                throw Invalid(path);
            foreach (var key in row.EnumerateObject())
                if (key.Name is not ("paymentMethodId" or "checkDate" or "memo" or "revision"))
                    throw LedgerPayload.Bad("入力項目を確認してください。");

            // Undefined（必須キー欠落）と、明示的なnullを区別する。
            JsonElement Value(string name) => row.TryGetProperty(name, out var value) ? value : default;
            Guid Id(JsonElement value, string name) =>
                value.ValueKind == JsonValueKind.String && value.TryGetGuid(out var id) && id != Guid.Empty
                    ? id : throw Invalid($"{path}.{name}");

            var payment = Id(Value("paymentMethodId"), "paymentMethodId");
            var date = Value("checkDate");
            DateOnly? checkDate = date.ValueKind switch
            {
                JsonValueKind.Null => null,
                JsonValueKind.String when date.GetString() is { Length: 10 } text &&
                    DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) => day,
                _ => throw Invalid($"{path}.checkDate")
            };
            var memoValue = Value("memo");
            var memo = memoValue.ValueKind switch
            {
                JsonValueKind.Null => null,
                JsonValueKind.String => SavedText.Normalize(memoValue.GetString()!),
                _ => throw Invalid($"{path}.memo")
            };
            var version = Value("revision");
            result.Add(new(payment, checkDate, memo is "" ? null : memo,
                version.ValueKind == JsonValueKind.Null ? null : Id(version, "revision")));
        }
        return result.ToArray();
    }

    internal static LedgerApiFault Invalid(string field) => LedgerPayload.Bad("入力項目・型・値を確認してください。", field);
}
