using System.Text.Json;
using Xunit;

namespace Monetail.Api.Tests;

internal static class StoreProblemAssertions
{
    internal static void AssertBody<T>(T body)
    {
        var json = AssertProblem(body, 503, "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#store_unavailable");
        Assert.False(string.IsNullOrWhiteSpace(json.GetProperty("title").GetString()));
    }

    internal static void AssertInternalError<T>(T body)
    {
        var json = AssertProblem(body, 500, "about:blank");
        Assert.Equal("Internal Server Error", json.GetProperty("title").GetString());
    }

    private static JsonElement AssertProblem<T>(T body, int status, string type)
    {
        var json = JsonSerializer.SerializeToElement(body);
        Assert.Equal(type, json.GetProperty("type").GetString());
        Assert.Equal(status, json.GetProperty("status").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(json.GetProperty("detail").GetString()));
        foreach (var name in new[] { "code", "message", "errors", "field", "latest", "permissions" })
            Assert.False(json.TryGetProperty(name, out _), name);
        return json;
    }
}
