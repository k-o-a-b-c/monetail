using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Monetail.Windows.Client.Tests;

internal static class RecordRevisionResponse
{
    internal const string Type = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#revision_conflict";

    internal static JsonObject Body(JsonNode? latest) => new()
    {
        ["type"] = Type, ["status"] = 409, ["title"] = "更新されています。", ["detail"] = "非公開SQL",
        ["latest"] = latest, ["extension"] = new JsonObject { ["nested"] = "ok" }
    };

    internal static HttpResponseMessage Row(object? latest, int status = 409, string variant = "")
    {
        var problem = Body(JsonSerializer.SerializeToNode(latest, BusinessResponseJson.Options));
        if (variant == "missing-latest") problem.Remove("latest");
        return Create(problem, status, variant);
    }

    public static IEnumerable<object[]> InvalidMasterRows()
    {
        // 行と順序は異なるlatest。GET/POSTに版競合はなく、旧形式は3マスタの全操作で拒否する。
        foreach (var operation in new[] { "list", "create", "order" }) yield return [operation, "", 409];
        foreach (var operation in new[] { "list", "create", "patch", "delete", "order" }) yield return [operation, "legacy-row", 409];
        foreach (var operation in new[] { "list", "create", "patch", "delete", "order" }) yield return [operation, "legacy-list", 409];
        foreach (var status in new[] { 400, 403, 404, 422, 429, 503 }) yield return ["patch", "", status];
        foreach (var variant in new[] { "missing-latest", "missing-title", "null-detail", "field", "errors", "permissions",
            "status", "media", "charset", "extension-duplicate", "key-unicode", "unicode", "bom", "trailing" })
            yield return ["delete", variant, 409];
    }

    public static IEnumerable<object[]> InvalidMasterOrders()
    {
        foreach (var operation in new[] { "list", "create", "patch", "delete" }) yield return [operation, "", 409];
        foreach (var status in new[] { 400, 403, 404, 422, 429, 503 }) yield return ["order", "", status];
        foreach (var variant in new[] { "legacy", "empty-revision", "missing-rows", "duplicate-id", "row-revision",
            "missing-latest", "status", "media", "charset", "field", "permissions", "errors", "extension-duplicate", "unicode" })
            yield return ["order", variant, 409];
    }

    internal static HttpResponseMessage MasterOrder(string field, object row, Guid? owner, string variant, int status)
    {
        var value = JsonSerializer.SerializeToNode(row, BusinessResponseJson.Options)!;
        if (variant == "row-revision") value["revision"] = Guid.Empty;
        var rows = new JsonArray(value);
        if (variant == "duplicate-id") rows.Add(value.DeepClone());
        var latest = new JsonObject { ["orderRevision"] = variant == "empty-revision" ? Guid.Empty : Guid.NewGuid() };
        if (variant != "missing-rows") latest[field] = rows;
        if (owner is Guid id) latest["ownerPersonId"] = id;
        if (variant == "legacy") return new(HttpStatusCode.Conflict) { Content = System.Net.Http.Json.JsonContent.Create(new { code = "revision_conflict", latest }) };
        return Row(latest, status, variant);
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
