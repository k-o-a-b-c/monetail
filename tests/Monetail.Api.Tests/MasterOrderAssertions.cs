using System.Text.Json;
using Xunit;

namespace Monetail.Api.Tests;

internal static class MasterOrderAssertions
{
    // CRUD・成功再送・順序保存の成功一覧に同じ公開契約を適用する。
    internal static void AssertWireContract(string path, bool success, JsonElement body)
    {
        var collection = path.Split('/').ElementAtOrDefault(3) switch
        {
            "people" => "people",
            "categories" => "categories",
            "payment-methods" => "paymentMethods",
            _ => null
        };
        if (!success || collection is null || body.ValueKind != JsonValueKind.Object)
            return;
        Assert.False(body.TryGetProperty("currentRole", out _));
        Assert.False(body.TryGetProperty("myPersonId", out _));
        AssertManagementUuids(body);
        var rows = body.GetProperty(collection);
        AssertRows(rows);
        if (collection == "paymentMethods")
            Assert.All(rows.EnumerateArray(), row => Assert.True(row.GetProperty("hasValuation").ValueKind
                is JsonValueKind.True or JsonValueKind.False));
    }

    // 共通成功応答の入れ子に含まれるUUIDも、生のJSON表記で確認する。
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
                    "revision" or "orderRevision")
                {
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
