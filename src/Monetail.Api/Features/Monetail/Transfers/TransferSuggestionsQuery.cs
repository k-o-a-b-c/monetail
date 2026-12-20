using Monetail.Api.Features.Monetail.Ledgers;

namespace Monetail.Api.Features.Monetail.Transfers;

internal static class TransferSuggestionsQuery
{
    internal static string Read(IQueryCollection query)
    {
        foreach (var item in query)
            if (!string.Equals(item.Key, "q", StringComparison.OrdinalIgnoreCase) || item.Value.Count != 1)
                throw LedgerPayload.Bad("検索項目を確認してください。", item.Key);
        return query["q"].ToString();
    }
}
