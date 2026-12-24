using System.Net;
using System.Text;

namespace Monetail.Windows.Client.Tests;

public static class MasterChangedResponse
{
    private const string Type = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#master_changed";

    internal static HttpResponseMessage Create(string field, string variant = "valid", int status = 400)
    {
        var body = $$"""{"type":"{{Type}}","status":400,"title":"参照変更","detail":"内部の文言","field":"{{field}}","extension":{"items":["𠮷"]},"code":"invalid_input"}""";
        body = variant switch
        {
            "legacy" => """{"code":"invalid_input","reason":"master_changed","field":"paymentMethodId"}""",
            "wrong-type" => body.Replace(Type, "https://example.org/#master_changed"),
            "wrong-status" => body.Replace("400", "429"),
            "missing-field" => body.Replace($",\"field\":\"{field}\"", ""),
            "null-field" => body.Replace($"\"field\":\"{field}\"", "\"field\":null"),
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
        foreach (var variant in new[] { "legacy", "media", "wrong-type", "wrong-status", "missing-field", "null-field", "errors", "latest", "permissions", "duplicate", "unicode" })
            yield return [variant, 400];
    }
}
