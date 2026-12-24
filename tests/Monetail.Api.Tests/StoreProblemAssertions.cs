using System.Text.Json;
using Xunit;

namespace Monetail.Api.Tests;

internal static class StoreProblemAssertions
{
    internal static void AssertBody<T>(T body)
    {
        var json = JsonSerializer.SerializeToElement(body);
        Assert.Equal("https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#store_unavailable", json.GetProperty("type").GetString());
        Assert.Equal(503, json.GetProperty("status").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(json.GetProperty("title").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(json.GetProperty("detail").GetString()));
        foreach (var name in new[] { "code", "message", "errors", "field", "latest", "permissions" })
            Assert.False(json.TryGetProperty(name, out _), name);
    }
}
