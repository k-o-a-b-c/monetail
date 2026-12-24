using System.Text.Json.Nodes;
using Xunit;

namespace Monetail.Api.Tests;

internal static class MasterChangeAssertions
{
    internal static void Field(JsonObject body, string expected)
    {
        Assert.Equal("https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#master_changed", body["type"]!.GetValue<string>());
        Assert.Equal(400, body["status"]!.GetValue<int>());
        Assert.False(string.IsNullOrWhiteSpace(body["title"]!.GetValue<string>()));
        Assert.False(string.IsNullOrWhiteSpace(body["detail"]!.GetValue<string>()));
        Assert.Equal(expected, body["field"]!.GetValue<string>());
        foreach (var key in new[] { "errors", "latest", "permissions", "reason", "code", "message" })
            Assert.False(body.ContainsKey(key), key);
    }
}
