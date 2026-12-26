using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Monetail.Windows.Client.Tests;

internal static class RecordRevisionResponse
{
    internal const string Type = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#revision_conflict";

    internal static JsonObject Body() => new()
    {
        ["type"] = Type, ["status"] = 409, ["title"] = "更新されています。", ["detail"] = "非公開SQL",
        ["extension"] = new JsonObject { ["nested"] = "ok" }
    };

    internal static HttpResponseMessage Row(object? latest, int status = 409, string variant = "")
    {
        var problem = Body();
        if (variant != "missing-latest") problem["latest"] = JsonSerializer.SerializeToNode(latest, BusinessResponseJson.Options);
        return Create(problem, status, variant);
    }

    internal static HttpResponseMessage Create(int status = 409, string variant = "") => Create(Body(), status, variant);

    public static IEnumerable<object[]> InvalidMasterCases()
    {
        foreach (var op in new[] { "list", "create" }) yield return [op, "", 409];
        foreach (var op in new[] { "patch", "delete", "order" })
        {
            foreach (var status in new[] { 400, 403, 404, 422, 429, 503 }) yield return [op, "", status];
            foreach (var variant in new[] { "legacy", "latest", "null-latest", "missing-title", "null-detail", "field",
                "errors", "permissions", "status", "media", "charset", "extension-duplicate", "key-unicode", "unicode", "bom", "trailing" })
                yield return [op, variant, 409];
        }
    }

    internal static HttpResponseMessage WithContent(HttpContent content, int status = 409)
    {
        content.Headers.ContentType = new MediaTypeHeaderValue("application/problem+json") { CharSet = "utf-8" };
        return new((HttpStatusCode)status) { Content = content };
    }

    internal static HttpResponseMessage Create(JsonObject body, int status = 409, string variant = "")
    {
        var text = body.ToJsonString();
        var bytes = Encoding.UTF8.GetBytes(variant switch
        {
            "legacy" => """{"code":"revision_conflict","latest":{}}""",
            "latest" => text[..^1] + ",\"latest\":{}}",
            "null-latest" => text[..^1] + ",\"latest\":null}",
            "wrong-type" => text.Replace("#revision_conflict", "#unknown"),
            "missing-title" => text.Replace("\"title\":", "\"ignored-title\":"),
            "null-detail" => text.Replace("\"detail\":", "\"detail\":null,\"ignored-detail\":"),
            "status" => text.Replace("\"status\":409", "\"status\":400"),
            "field" or "errors" or "permissions" => text[..^1] + ",\"" + variant + "\":null}",
            "type-duplicate" => text.Replace("\"type\":", "\"type\":\"other\",\"type\":"),
            "extension-duplicate" => text.Replace("\"nested\":", "\"nested\":0,\"nested\":"),
            "unknown-duplicate" => text[..^1] + ",\"extension\":0}",
            "key-unicode" => text.Replace("\"nested\"", "\"\\uD800\""),
            "unicode" => text.Replace("\"ok\"", "\"\\uD800\""),
            "trailing" => text + "}",
            _ => text
        });
        if (variant == "bom") bytes = [0xef, 0xbb, 0xbf, .. bytes];
        if (variant == "utf8")
        {
            var first = Array.IndexOf(bytes, (byte)'k', Array.LastIndexOf(bytes, (byte)'o'));
            bytes[first] = 0xff;
        }
        var response = WithContent(new ByteArrayContent(bytes), status);
        if (variant == "media") response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        if (variant == "charset") response.Content.Headers.ContentType!.CharSet = "utf-16";
        return response;
    }
}
