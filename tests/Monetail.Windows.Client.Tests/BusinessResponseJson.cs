using Monetail.Domain.Ledgers;
using Monetail.Domain.Masters;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Monetail.Windows.Client.Tests;

internal static class BusinessResponseJson
{
    // 合成サーバーが業務モデルを使う場合も、現行のHTTP列挙名を返す。
    internal static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter<LedgerRole>(), new JsonStringEnumConverter<IncomeExpenseKind>() }
    };
}
