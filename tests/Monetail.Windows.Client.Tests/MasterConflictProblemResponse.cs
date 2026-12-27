using System.Net;
using System.Text;

namespace Monetail.Windows.Client.Tests;

public static class MasterConflictProblemResponse
{
    private const string Prefix = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#";
    private static string Body(string code)
    {
        var field = code switch
        {
            "duplicate_name" => "name",
            "period_conflict" => "validFrom",
            "payment_method_valuation_conflict" => "hasValuation",
            "category_income_expense_conflict" => "incomeExpense",
            _ => null
        };
        return $$"""{"type":"{{Prefix}}{{code}}","title":"競合","status":409,"detail":"サーバー本文を表示しない","extension":{"items":["未知の項目"]}{{(field is null ? "" : ",\"field\":\"" + field + "\"")}}}""";
    }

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
            case "oldPersonReference": body = """{"code":"person_referenced"}"""; media = "application/json"; break;
            case "oldCategoryReference": body = """{"code":"category_referenced"}"""; media = "application/json"; break;
            case "oldPaymentReference": body = """{"code":"payment_method_referenced"}"""; media = "application/json"; break;
            case "oldPersonPeriod": body = """{"code":"person_period_conflict","field":"validFrom"}"""; media = "application/json"; break;
            case "oldCategoryPeriod": body = """{"code":"category_period_conflict","field":"validFrom"}"""; media = "application/json"; break;
            case "oldPaymentPeriod": body = """{"code":"payment_method_period_conflict","field":"validFrom"}"""; media = "application/json"; break;
            case "validTo": body = body.Replace("\"field\":\"validFrom\"", "\"field\":\"validTo\""); break;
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
            case "wrongField": body = body.Replace("\"field\":\"name\"", "\"field\":\"revision\"").Replace("\"field\":\"validFrom\"", "\"field\":\"revision\"").Replace("\"field\":\"incomeExpense\"", "\"field\":\"revision\"").Replace("\"field\":\"hasValuation\"", "\"field\":\"revision\""); break;
            case "missingField": body = body.Replace(",\"field\":\"name\"", "").Replace(",\"field\":\"validFrom\"", "").Replace(",\"field\":\"incomeExpense\"", "").Replace(",\"field\":\"hasValuation\"", ""); break;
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
        // この行列は別操作の正しい業務応答が誤着した場合の境界拒否も検証する。
        if (code == "invitation_invalid" && variant == "valid")
            return new((HttpStatusCode)status)
            {
                Content = new StringContent($$"""{"type":"{{Prefix}}invitation_invalid","title":"招待不明","status":404,"detail":"招待を確認できません。"}""", Encoding.UTF8, "application/problem+json")
            };
        var response = Create(code, variant);
        if (status != 0)
            response.StatusCode = (HttpStatusCode)status;
        return response;
    }

    public static IEnumerable<object[]> BoundaryMismatchCases()
    {
        yield return [404, "invitation_invalid", "valid"];
        foreach (var status in new[] { 403, 404, 429 })
        {
            foreach (var code in new[] { "duplicate_name", "created_result_deleted", "referenced", "period_conflict", "category_income_expense_conflict" })
            {
                yield return [status, code, "valid"];
                yield return [status, code, "old"];
            }
            yield return [status, "duplicate_name", "oldPerson"];
            yield return [status, "duplicate_name", "oldCategory"];
            yield return [status, "duplicate_name", "oldPayment"];
            yield return [status, "referenced", "oldPersonReference"];
            yield return [status, "referenced", "oldCategoryReference"];
            yield return [status, "referenced", "oldPaymentReference"];
            yield return [status, "period_conflict", "oldPersonPeriod"];
            yield return [status, "period_conflict", "oldCategoryPeriod"];
            yield return [status, "period_conflict", "oldPaymentPeriod"];
        }
    }

    public static IEnumerable<object[]> InvalidCases()
    {
        foreach (var code in new[] { "duplicate_name", "created_result_deleted", "referenced", "period_conflict", "category_income_expense_conflict" })
        {
            foreach (var kind in new[] { "empty", "html", "old", "oldWrongHttp", "oldPerson", "oldCategory", "oldPayment", "unknownLegacy", "media", "uri", "about", "status", "wrongHttp", "missingStatus", "missingTitle", "nullDetail", "latest", "errors", "permissions", "duplicateType", "nestedDuplicate", "unicode", "bom", "charset", "invalidUtf8" })
                yield return [code switch { "referenced" => "delete", "period_conflict" or "category_income_expense_conflict" => "patch", _ => "create" }, code, kind, 0];
            foreach (var operation in new[] { "list", "create", "patch", "delete", "order" })
            {
                var valid = code switch
                {
                    "duplicate_name" => operation is "create" or "patch",
                    "created_result_deleted" => operation == "create",
                    "referenced" => operation == "delete",
                    _ => operation == "patch"
                };
                if (!valid)
                    yield return [operation, code, "valid", 0];
            }
        }
        yield return ["create", "duplicate_name", "wrongField", 0];
        yield return ["patch", "category_income_expense_conflict", "missingField", 0];
        yield return ["patch", "category_income_expense_conflict", "wrongField", 0];
        yield return ["patch", "category_income_expense_conflict", "valid", 422];
        yield return ["patch", "category_income_expense_conflict", "valid", 503];
        yield return ["patch", "duplicate_name", "missingField", 0];
        yield return ["patch", "duplicate_name", "wrongHttp", 0];
        yield return ["patch", "duplicate_name", "oldWrongHttp", 0];
        yield return ["create", "created_result_deleted", "extraField", 0];
        yield return ["delete", "referenced", "extraField", 0];
        yield return ["delete", "referenced", "oldPersonReference", 0];
        yield return ["delete", "referenced", "oldCategoryReference", 0];
        yield return ["delete", "referenced", "oldPaymentReference", 0];
        yield return ["patch", "period_conflict", "missingField", 0];
        yield return ["patch", "period_conflict", "wrongField", 0];
        yield return ["patch", "period_conflict", "oldPersonPeriod", 0];
        yield return ["patch", "period_conflict", "oldCategoryPeriod", 0];
        yield return ["patch", "period_conflict", "oldPaymentPeriod", 0];
        foreach (var row in BoundaryMismatchCases())
            foreach (var operation in new[] { "list", "create", "patch", "delete" })
                yield return [operation, row[1], row[2], row[0]];
    }
}
