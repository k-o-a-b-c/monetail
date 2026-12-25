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
            AssertManagementUuids(body);
            AssertRows(body.GetProperty(collection));
        }
        else if (body.TryGetProperty("latest", out var latest) && latest.ValueKind == JsonValueKind.Object)
        {
            AssertManagementUuids(latest);
            if (latest.TryGetProperty(collection, out var rows))
                AssertRows(rows);
            else
                Assert.False(latest.TryGetProperty("displayOrder", out _));
        }
    }

    // 共通応答と競合時の入れ子に含まれるUUIDも、生のJSON表記で確認する。
    private static void AssertManagementUuids(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in value.EnumerateArray())
                AssertManagementUuids(item);
        }
        else if (value.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in value.EnumerateObject())
            {
                if (property.Name is "personId" or "ownerPersonId" or "categoryId" or "paymentMethodId" or
                    "revision" or "orderRevision" or "myPersonId")
                {
                    if (property.Name == "myPersonId" && property.Value.ValueKind == JsonValueKind.Null)
                        continue;
                    Assert.Equal(property.Value.GetGuid().ToString("D"), property.Value.GetString());
                }
                else
                    AssertManagementUuids(property.Value);
            }
        }
    }

    private static void AssertRows(JsonElement rows)
    {
        Assert.All(rows.EnumerateArray(), row => Assert.False(row.TryGetProperty("displayOrder", out _)));
    }
}
