using System.Text.Json;
using Xunit;

namespace Monetail.Api.Tests;

internal static class MasterOrderAssertions
{
    // CRUD・成功再送・順序保存の一覧と、競合時の行／一覧にも同じ公開契約を適用する。
    internal static void AssertWireContract(string path, bool success, JsonElement body)
    {
        var collection = path.Split('/').ElementAtOrDefault(3) switch
        {
            "people" => "people",
            "categories" => "categories",
            "payment-methods" => "paymentMethods",
            _ => null
        };
        if (collection is null || body.ValueKind != JsonValueKind.Object)
            return;
        if (success)
        {
            AssertRows(body.GetProperty(collection));
        }
        else if (body.TryGetProperty("latest", out var latest) && latest.ValueKind == JsonValueKind.Object)
        {
            if (latest.TryGetProperty(collection, out var rows))
                AssertRows(rows);
            else
                Assert.False(latest.TryGetProperty("displayOrder", out _));
        }
    }

    private static void AssertRows(JsonElement rows)
    {
        Assert.All(rows.EnumerateArray(), row => Assert.False(row.TryGetProperty("displayOrder", out _)));
    }
}
