using System.Net;
using System.Net.Http.Json;
using System.Net.Http.Headers;

namespace Monetail.Windows.Client.Tests;

internal static class InputProblemResponse
{
    internal const string Type = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#invalid_input";

    internal static HttpResponseMessage MalformedRateLimit() => new(HttpStatusCode.TooManyRequests)
    {
        Content = new StringContent("""{"code":"invalid_input","code":"invalid_input"}""", System.Text.Encoding.UTF8, "application/json")
    };

    internal static HttpResponseMessage Create(string? field = null)
    {
        var body = new Dictionary<string, object>
        {
            ["type"] = Type, ["status"] = 400, ["title"] = "入力不正", ["detail"] = "入力を確認してください。"
        };
        if (field is not null)
            body["errors"] = new Dictionary<string, string[]> { [field] = ["不正です。"] };
        return new(HttpStatusCode.BadRequest)
        {
            Content = JsonContent.Create(body, new MediaTypeHeaderValue("application/problem+json"))
        };
    }
}
