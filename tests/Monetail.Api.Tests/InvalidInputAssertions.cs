using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace Monetail.Api.Tests;

internal static class InvalidInputAssertions
{
    internal const string Type = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#invalid_input";

    internal static string? ReadField(JsonObject? body)
    {
        Assert.NotNull(body);
        return ReadField(JsonSerializer.SerializeToElement(body));
    }

    internal static string? ReadField(JsonElement body)
    {
        Assert.Equal(Type, body.GetProperty("type").GetString());
        Assert.Equal(400, body.GetProperty("status").GetInt32());
        Assert.False(string.IsNullOrEmpty(body.GetProperty("title").GetString()));
        Assert.False(string.IsNullOrEmpty(body.GetProperty("detail").GetString()));
        foreach (var name in new[] { "code", "message", "field", "latest", "permissions", "reason" })
            Assert.False(body.TryGetProperty(name, out _), name);
        if (!body.TryGetProperty("errors", out var errors))
            return null;
        Assert.Equal(JsonValueKind.Object, errors.ValueKind);
        var entries = errors.EnumerateObject().ToArray();
        Assert.NotEmpty(entries);
        foreach (var entry in entries)
        {
            Assert.Equal(JsonValueKind.Array, entry.Value.ValueKind);
            Assert.NotEmpty(entry.Value.EnumerateArray());
            Assert.All(entry.Value.EnumerateArray(), message => Assert.Equal(JsonValueKind.String, message.ValueKind));
        }
        return entries[0].Name;
    }
}
