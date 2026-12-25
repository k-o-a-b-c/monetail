using Monetail.Api.Features.Monetail.Ledgers;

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
        Guid? from = query.TryGetValue("fromPaymentMethodId", out var value)
            ? LedgerPayload.QueryUuid(value.ToString(), "fromPaymentMethodId") : null;
        return new(name, from);
    }
}
