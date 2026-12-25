using Monetail.Domain.Transfers;
using System.Globalization;
using System.Text.Json;
using Monetail.Api.Features.Monetail.Ledgers;
using Monetail.Domain.Text;

namespace Monetail.Api.Features.Monetail.Transfers;

internal sealed record TransferCreateInput(Guid RequestId, DateTime TransactionAt, string Name,
    Guid FromPaymentMethodId, Guid ToPaymentMethodId, long Amount, string? Memo)
{
    internal static readonly string[] Fields = ["transactionAt", "name", "fromPaymentMethodId", "toPaymentMethodId", "amount", "memo"];

    internal static TransferCreateInput Decode(LedgerPayload input, BusinessRequestId requestKey)
    {
        var text = input.Text("transactionAt");
        if (text.Length != 19 || !DateTime.TryParseExact(text, "yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)) throw Bad("transactionAt");
        var name = SavedText.Normalize(input.Text("name"));
        var from = input.Uuid("fromPaymentMethodId");
        var to = input.Uuid("toPaymentMethodId");
        var amountValue = input.Value("amount");
        if (amountValue.ValueKind != JsonValueKind.Number || !amountValue.TryGetInt64(out var amount))
            throw Bad("amount");
        var memoValue = input.Value("memo");
        if (memoValue.ValueKind is not (JsonValueKind.String or JsonValueKind.Null)) throw Bad("memo");
        var memo = memoValue.ValueKind == JsonValueKind.Null ? null : SavedText.Normalize(memoValue.GetString()!);
        return new(requestKey.Require(), at, name, from, to, amount, memo is "" ? null : memo);
    }

    internal int ValidateValues()
    {
        if (Name.Length is 0 or > SavedText.MaxLength)
            throw Bad("name");
        if (!TransferMovement.HasDistinctEndpoints(FromPaymentMethodId, ToPaymentMethodId))
            throw Bad("toPaymentMethodId");
        if (!TransferMovement.IsValidAmount(Amount))
            throw Bad("amount");
        if (Memo is { Length: > SavedText.MaxLength })
            throw Bad("memo");
        return (int)Amount;
    }

    private static LedgerApiFault Bad(string field) => LedgerPayload.Bad("入力項目・型・値を確認してください。", field);
    internal string Canonical() => JsonSerializer.Serialize(new
    {
        TransactionAt = TransactionAt.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture), Name, FromPaymentMethodId = FromPaymentMethodId.ToString("N"), ToPaymentMethodId = ToPaymentMethodId.ToString("N"), Amount, Memo
    });
}

public sealed record TransferCreatedResult(Guid TransferId);
