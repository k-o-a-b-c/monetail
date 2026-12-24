using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace Monetail.Api.Tests;

internal static class RecordRevisionAssertions
{
    internal const string Type = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#revision_conflict";
    internal static void Check(JsonElement problem) => Check(JsonNode.Parse(problem.GetRawText())!.AsObject());

    internal static void Check(JsonObject problem)
    {
        Assert.Equal(Type, problem["type"]!.GetValue<string>());
        Assert.Equal(409, problem["status"]!.GetValue<int>());
        Assert.False(string.IsNullOrEmpty(problem["title"]!.GetValue<string>()));
        Assert.False(string.IsNullOrEmpty(problem["detail"]!.GetValue<string>()));
        Assert.IsType<JsonObject>(problem["latest"]);
        foreach (var field in new[] { "code", "message", "field", "errors", "permissions" })
            Assert.False(problem.ContainsKey(field), field);
    }
}
