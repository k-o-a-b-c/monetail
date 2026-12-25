using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace Monetail.Api.Tests;

internal static class ForbiddenAssertions
{
    internal const string Type = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#forbidden";

    internal static void AssertBody<T>(T body)
    {
        var json = JsonSerializer.SerializeToElement(body);
        Assert.Equal(Type, json.GetProperty("type").GetString());
        Assert.Equal(403, json.GetProperty("status").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(json.GetProperty("title").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(json.GetProperty("detail").GetString()));
        Assert.Equal(new[] { "detail", "status", "title", "type" }, json.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
    }

    internal static void AssertResponse<T>(HttpResponseMessage response, T body)
    {
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        AssertBody(body);
    }

    internal static async Task AssertResponseAsync(HttpResponseMessage response)
    {
        AssertResponse(response, await response.Content.ReadFromJsonAsync<JsonElement>());
    }
}
