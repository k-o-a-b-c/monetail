using Monetail.Api.Features.Monetail.Ledgers;
using Monetail.Api.Features.Monetail.Receipts;

namespace Monetail.Api.Features.Monetail.Transfers;

internal sealed record TransferAutofillQuery(string Name, Guid? FromPaymentMethodId)
{
    internal static TransferAutofillQuery Read(IQueryCollection query)
    {
        foreach (var item in query)
            if (!new[] { "name", "fromPaymentMethodId" }.Contains(item.Key, StringComparer.OrdinalIgnoreCase) || item.Value.Count != 1)
                throw LedgerPayload.Bad("検索項目を確認してください。", item.Key);
        var name = query["name"].ToString();
        if (name.Length == 0)
            throw LedgerPayload.Bad("振替名を指定してください。", "name");
        var fromText = query.ContainsKey("fromPaymentMethodId") ? query["fromPaymentMethodId"].ToString() : null;
        if (fromText is not null && fromText.Length != 36) throw LedgerPayload.Bad("有効な識別子を指定してください。", "fromPaymentMethodId");
        Guid? from = fromText is null ? null : ReceiptPayload.Uuid(fromText, "fromPaymentMethodId");
        return new(name, from);
    }
}
