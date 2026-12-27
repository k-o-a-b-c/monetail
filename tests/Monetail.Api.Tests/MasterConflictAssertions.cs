using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace Monetail.Api.Tests;

internal static class MasterConflictAssertions
{
    private const string Prefix = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#";

    internal static void AssertBody(JsonElement body, string code, string? field = null)
    {
        Assert.Equal(Prefix + code, body.GetProperty("type").GetString());
        Assert.Equal(409, body.GetProperty("status").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("title").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("detail").GetString()));
        if (code == "duplicate_name") Assert.Equal("name", body.GetProperty("field").GetString());
        else if (field is not null) Assert.Equal(field, body.GetProperty("field").GetString());
        else Assert.False(body.TryGetProperty("field", out _));
        foreach (var name in new[] { "code", "message", "errors", "latest", "permissions" })
            Assert.False(body.TryGetProperty(name, out _), name);
    }

    internal static async Task AssertResponseAsync(HttpResponseMessage response, string code, string? field = null)
    {
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        AssertBody(await response.Content.ReadFromJsonAsync<JsonElement>(), code, field);
    }

    internal static void AssertMediaIfMasterConflict(HttpResponseMessage response, JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("type", out var type)) return;
        var uri = type.GetString();
        if (uri == RecordRevisionAssertions.Type) RecordRevisionAssertions.Check(body);
        if (uri == Prefix + "revision_conflict" || uri == Prefix + "duplicate_name" || uri == Prefix + "created_result_deleted" ||
            uri == Prefix + "person_already_assigned" || uri == Prefix + "referenced" || uri == Prefix + "period_conflict")
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }
}
