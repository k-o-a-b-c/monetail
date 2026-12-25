using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace Monetail.Windows.Client.Tests;

internal static class ForbiddenProblemResponse
{
    public const string Body = """{"type":"https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#forbidden","title":"拒否","status":403,"detail":"権限がありません。","extension":{"name":"𠮷"}}""";

    public static HttpResponseMessage Create(HttpContent? content = null)
    {
        content ??= new StringContent(Body, Encoding.UTF8);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/problem+json") { CharSet = "utf-8" };
        return new(HttpStatusCode.Forbidden) { Content = content };
    }

    public static HttpResponseMessage Invalid(string variant)
    {
        var body = variant switch
        {
            "legacy" => """{"code":"forbidden","permissions":{"currentRole":"Admin","myPersonId":null}}""",
            "wrongStatus" => Body.Replace("\"status\":403", "\"status\":409"),
            "wrongType" => Body.Replace("#forbidden", "#other"),
            "missingTitle" => Body.Replace("\"title\":\"拒否\",", ""),
            "permissions" or "field" or "latest" or "errors" => Body[..^1] + ",\"" + variant + "\":null}",
            "duplicate" => Body[..^1] + ",\"status\":403}",
            "unicode" => Body.Replace("𠮷", @"\uD800"),
            "malformed" => "{",
            _ => Body
        };
        var response = Create(new StringContent(body, Encoding.UTF8));
        if (variant is "legacy" or "wrongMedia")
            response.Content.Headers.ContentType = new("application/json");
        if (variant == "wrongHttp")
            response.StatusCode = HttpStatusCode.TooManyRequests;
        return response;
    }
}
