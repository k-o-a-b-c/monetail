using System.Text.Json;
using System.Text.Json.Nodes;
using System.Net;
using System.Net.Http.Headers;

namespace Monetail.WinUI.Smoke;

// DELETEの通信形式を検査し、既存の合成サーバーの操作引数として記録する。
internal static class WriteRequestCapture
{
    internal static string Read(HttpRequestMessage request, bool replay = false)
    {
        const string prefix = "?revision=";
        var query = request.RequestUri!.Query;
        if (request.Content is not null || !query.StartsWith(prefix, StringComparison.Ordinal) ||
            !Guid.TryParseExact(query[prefix.Length..], "D", out var revision) || revision == Guid.Empty)
            throw new InvalidOperationException("DELETEは本文なしでrevisionを送信してください。");
        if (!replay)
        {
            if (request.Headers.Contains("Idempotency-Key")) throw new InvalidOperationException("再送対象外です。");
            return JsonSerializer.Serialize(new { revision });
        }
        return JsonSerializer.Serialize(new { revision, requestId = ReadKey(request) });
    }

    private static Guid ReadKey(HttpRequestMessage request)
    {
        var key = request.Headers.GetValues("Idempotency-Key").Single();
        if (key.Length != 38 || key[0] != '"' || key[^1] != '"' ||
            !Guid.TryParseExact(key[1..^1], "D", out var requestId) || requestId == Guid.Empty)
            throw new InvalidOperationException("要求IDを引用符付きで1つ指定してください。");
        return requestId;
    }

    internal static async Task<string> ReadReplayBodyAsync(HttpRequestMessage request, CancellationToken token)
    {
        var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(token))!.AsObject();
        if (body.ContainsKey("requestId")) throw new InvalidOperationException("要求IDを本文に送信しないでください。");
        body["requestId"] = JsonValue.Create(ReadKey(request));
        return body.ToJsonString();
    }

    internal static HttpResponseMessage RequestConflict()
    {
        var response = new HttpResponseMessage(HttpStatusCode.UnprocessableEntity)
        {
            Content = new StringContent("""{"type":"https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#request_conflict","title":"要求の競合","status":422,"detail":"要求を確認してください。"}""")
        };
        response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/problem+json");
        return response;
    }
}
