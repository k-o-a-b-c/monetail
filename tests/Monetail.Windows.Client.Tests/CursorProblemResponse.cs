using System.Net;
using System.Text;

namespace Monetail.Windows.Client.Tests;

public static class CursorProblemResponse
{
    private const string Type = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#invalid_cursor";

    internal static HttpResponseMessage Create(string variant = "valid", int status = 400)
    {
        var body = $$"""{"type":"{{Type}}","status":400,"title":"続きの取得位置","detail":"内部の文言","field":"cursor","extension":{"items":["𠮷"]},"code":"invalid_input"}""";
        body = variant switch
        {
            "legacy" => """{"code":"invalid_cursor","field":"cursor"}""",
            "wrong-type" => body.Replace(Type, "https://example.org/#invalid_cursor"),
            "wrong-status" => body.Replace("400", "429"),
            "missing-field" => body.Replace(",\"field\":\"cursor\"", ""),
            "wrong-field" => body.Replace("\"field\":\"cursor\"", "\"field\":\"q\""),
            "errors" => body.Replace("\"extension\":", "\"errors\":{},\"extension\":"),
            "latest" => body.Replace("\"extension\":", "\"latest\":null,\"extension\":"),
            "permissions" => body.Replace("\"extension\":", "\"permissions\":null,\"extension\":"),
            "duplicate" => body.Replace("\"items\":", "\"items\":[],\"items\":"),
            "unicode" => body.Replace("𠮷", "\\uD800"),
            _ => body
        };
        var media = variant is "legacy" or "media" ? "application/json" : "application/problem+json";
        return new((HttpStatusCode)status) { Content = new StringContent(body, Encoding.UTF8, media) };
    }

    public static IEnumerable<object[]> InvalidCases()
    {
        foreach (var status in new[] { 403, 404, 409, 422, 429, 503 })
        {
            yield return ["valid", status];
            yield return ["legacy", status];
        }
        foreach (var variant in new[] { "legacy", "media", "wrong-type", "wrong-status", "missing-field", "wrong-field", "errors", "latest", "permissions", "duplicate", "unicode" })
            yield return [variant, 400];
    }
}
