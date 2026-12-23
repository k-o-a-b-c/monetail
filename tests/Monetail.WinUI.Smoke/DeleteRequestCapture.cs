using System.Text.Json;

namespace Monetail.WinUI.Smoke;

// DELETEの通信形式を検査し、既存の合成サーバーの操作引数として記録する。
internal static class DeleteRequestCapture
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
        var key = request.Headers.GetValues("Idempotency-Key").Single();
        if (key.Length != 38 || key[0] != '"' || key[^1] != '"' ||
            !Guid.TryParseExact(key[1..^1], "D", out var requestId) || requestId == Guid.Empty)
            throw new InvalidOperationException("DELETEの要求IDを引用符付きで指定してください。");
        return JsonSerializer.Serialize(new { revision, requestId });
    }
}
