using System.Net;
using System.Text;

namespace Monetail.Windows.Client.Tests;

public static class MasterConflictProblemResponse
{
    private const string Prefix = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#";
    private static string Body(string code) =>
        $$"""{"type":"{{Prefix}}{{code}}","title":"競合","status":409,"detail":"サーバー本文を表示しない","extension":{"items":["未知の項目"]}{{(code == "duplicate_name" ? ",\"field\":\"name\"" : "")}}}""";

    internal static HttpResponseMessage Create(string code, string variant = "valid")
    {
        var body = Body(code);
        var media = "application/problem+json";
        switch (variant)
        {
            case "empty": return new(HttpStatusCode.Conflict);
            case "truncated": body = body[..^1]; break;
            case "html": body = "<html>conflict</html>"; media = "text/html"; break;
            case "oldWrongHttp":
                return new(HttpStatusCode.BadRequest)
                {
                    Content = new StringContent($$"""{"code":"{{code}}","message":"旧形式","field":"name"}""", Encoding.UTF8, "application/json")
                };
            case "old": body = $$"""{"code":"{{code}}","message":"旧形式","field":"name"}"""; media = "application/json"; break;
            case "oldPerson": body = """{"code":"duplicate_person_name","field":"name"}"""; media = "application/json"; break;
            case "oldCategory": body = """{"code":"duplicate_category_name","field":"name"}"""; media = "application/json"; break;
            case "oldPayment": body = """{"code":"duplicate_payment_method_name","field":"name"}"""; media = "application/json"; break;
            case "unknownLegacy": body = """{"code":"not_defined","field":"name"}"""; media = "application/json"; break;
            case "media": media = "application/json"; break;
            case "uri": body = body.Replace(Prefix + code, "https://example.org/#" + code); break;
            case "about": body = body.Replace(Prefix + code, "about:blank"); break;
            case "wrongHttp": return new(HttpStatusCode.BadRequest) { Content = new StringContent(body, Encoding.UTF8, media) };
            case "status": body = body.Replace("409", "400"); break;
            case "missingStatus": body = body.Replace("\"status\":409,", ""); break;
            case "missingTitle": body = body.Replace("\"title\":\"競合\",", ""); break;
            case "nullDetail": body = body.Replace("\"サーバー本文を表示しない\"", "null"); break;
            case "extraField": body = body.Insert(body.Length - 1, ",\"field\":null"); break;
            case "wrongField": body = body.Replace("\"field\":\"name\"", "\"field\":\"revision\""); break;
            case "missingField": body = body.Replace(",\"field\":\"name\"", ""); break;
            case "latest": body = body.Insert(body.Length - 1, ",\"latest\":null"); break;
            case "errors": body = body.Insert(body.Length - 1, ",\"errors\":{\"name\":[\"不正\"]}"); break;
            case "permissions": body = body.Insert(body.Length - 1, ",\"permissions\":null"); break;
            case "duplicateType": body = body.Insert(body.Length - 1, ",\"type\":\"about:blank\""); break;
            case "nestedDuplicate": body = body.Replace("{\"items\":[", "{\"items\":null,\"items\":["); break;
            case "unicode": body = body.Replace("未知の項目", "\\uD800"); break;
            case "bom": body = "\uFEFF" + body; break;
            case "charset": return new(HttpStatusCode.Conflict) { Content = new StringContent(body, Encoding.Unicode, media) };
            case "invalidUtf8":
                var bytes = Encoding.UTF8.GetBytes(body);
                var index = Array.IndexOf(bytes, (byte)0xE7);
                if (index < 0) throw new InvalidOperationException();
                bytes[index] = 0xFF;
                var content = new ByteArrayContent(bytes);
                content.Headers.ContentType = new(media);
                return new(HttpStatusCode.Conflict) { Content = content };
        }

        return new(HttpStatusCode.Conflict) { Content = new StringContent(body, Encoding.UTF8, media) };
    }

    internal static HttpResponseMessage CreateAtStatus(string code, string variant, int status)
    {
        var response = Create(code, variant);
        if (status != 0)
            response.StatusCode = (HttpStatusCode)status;
        return response;
    }

    public static IEnumerable<object[]> BoundaryMismatchCases()
    {
        foreach (var status in new[] { 403, 404, 429 })
        {
            foreach (var code in new[] { "duplicate_name", "created_result_deleted" })
            {
                yield return [status, code, "valid"];
                yield return [status, code, "old"];
            }
            yield return [status, "duplicate_name", "oldPerson"];
            yield return [status, "duplicate_name", "oldCategory"];
            yield return [status, "duplicate_name", "oldPayment"];
        }
    }

    public static IEnumerable<object[]> InvalidCases()
    {
        foreach (var code in new[] { "duplicate_name", "created_result_deleted" })
        {
            foreach (var kind in new[] { "empty", "html", "old", "oldWrongHttp", "oldPerson", "oldCategory", "oldPayment", "unknownLegacy", "media", "uri", "about", "status", "wrongHttp", "missingStatus", "missingTitle", "nullDetail", "latest", "errors", "permissions", "duplicateType", "nestedDuplicate", "unicode", "bom", "charset", "invalidUtf8" })
                yield return ["create", code, kind, 0];
            foreach (var operation in new[] { "list", "delete", "order" })
                yield return [operation, code, "valid", 0];
        }
        yield return ["create", "duplicate_name", "wrongField", 0];
        yield return ["patch", "duplicate_name", "missingField", 0];
        yield return ["patch", "duplicate_name", "wrongHttp", 0];
        yield return ["patch", "duplicate_name", "oldWrongHttp", 0];
        yield return ["create", "created_result_deleted", "extraField", 0];
        yield return ["patch", "created_result_deleted", "valid", 0];
        foreach (var row in BoundaryMismatchCases())
            foreach (var operation in new[] { "list", "create", "patch" })
                yield return [operation, row[1], row[2], row[0]];
    }
}
