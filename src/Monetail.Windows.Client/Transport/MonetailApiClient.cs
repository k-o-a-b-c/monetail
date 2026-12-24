using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Ledgers;

namespace Monetail.Windows.Client.Transport;

/// <summary>固定HTTPS接続先へMonetailの業務要求を送る。</summary>
public sealed partial class MonetailApiClient : IDisposable
{
    private const int MaximumResponseBytes = 65_536;

    private readonly HttpClient http;
    private ApiEndpoint Endpoint => Session.Endpoint;

    public MonetailApiClient(ClientSession session, HttpClient http)
    {
        Session = session;
        this.http = http;
        Session.AuthenticationInvalidated += Masters.Clear;
        Masters.Changed += NotifyMastersChanged;
    }

    private ClientSession Session { get; }
    internal MasterCache Masters { get; } = new();

    public bool IsBoundTo(ClientSession? session) => ReferenceEquals(Session, session);

    public void Dispose()
    {
        Masters.End();
        Session.AuthenticationInvalidated -= Masters.Clear;
        Masters.Changed -= NotifyMastersChanged;
    }

    private Task<byte[]> SendAsync(HttpMethod method, string path, string bearer,
        CancellationToken cancellationToken, HttpContent? body = null,
        Func<HttpStatusCode, byte[], Exception>? failure = null, Func<HttpStatusCode, string, string?, Exception>? problemFailure = null, Guid? idempotencyKey = null,
        string[]? legacyMasterConflicts = null) =>
        SendResponseAsync(method, path, bearer, cancellationToken, ReadBoundedAsync, body, failure,
            problemFailure: problemFailure, idempotencyKey: idempotencyKey, legacyMasterConflicts: legacyMasterConflicts);

    // 送信/認証/エラー境界は共用し、成功本文の読取方式だけを選ぶ。既存APIは引き続き64KiB以内。
    private async Task<T> SendResponseAsync<T>(HttpMethod method, string path, string bearer,
        CancellationToken cancellationToken,
        Func<HttpContent, CancellationToken, Task<T>> readSuccess, HttpContent? body = null,
        Func<HttpStatusCode, byte[], Exception>? failure = null,
        HttpStatusCode? successStatus = null, Func<HttpResponseMessage, CancellationToken, Task<Exception>>? readFailure = null,
        Func<Exception, Exception>? connectionFailure = null, Action<HttpResponseMessage>? validateSuccess = null, Guid? idempotencyKey = null, Func<HttpStatusCode, string, string?, Exception>? problemFailure = null,
        string[]? legacyMasterConflicts = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(AuthenticationConnection.ConnectionTimeout);
        try
        {
            using var request = new HttpRequestMessage(method, ResolveRequestUri(path));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            if (idempotencyKey is Guid key) request.Headers.Add("Idempotency-Key", $"\"{key:D}\"");
            if (body is not null) request.Content = body;
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (response.StatusCode == HttpStatusCode.Unauthorized) throw new AuthenticationRejectedException();
            // 方向転換先へ認証情報を持ち出さない。生成用HttpClientでは自動転送も無効にする。
            if ((int)response.StatusCode is >= 300 and < 400) throw new ApiConnectionException();
            if (response.IsSuccessStatusCode)
            {
                if (successStatus is not null && response.StatusCode != successStatus) throw new ApiConnectionException();
                validateSuccess?.Invoke(response);
                return await readSuccess(response.Content, timeout.Token);
            }
            if (readFailure is not null) throw await readFailure(response, timeout.Token);
            var bytes = await ReadBoundedAsync(response.Content, timeout.Token);
            if ((response.StatusCode is HttpStatusCode.ServiceUnavailable or HttpStatusCode.Conflict or
                    HttpStatusCode.Forbidden or HttpStatusCode.NotFound or HttpStatusCode.TooManyRequests ||
                response.StatusCode == HttpStatusCode.BadRequest && legacyMasterConflicts is not null ||
                (method == HttpMethod.Delete || idempotencyKey is not null) && problemFailure is not null) &&
                ReadBusinessProblem(response.StatusCode, bytes, response.Content.Headers, method, legacyMasterConflicts) is { } problem)
            {
                if (response.StatusCode == HttpStatusCode.UnprocessableEntity && idempotencyKey is null)
                    throw new ApiConnectionException();
                throw problemFailure?.Invoke(response.StatusCode, problem.Code, problem.Field) ?? new LedgerRequestException(response.StatusCode);
            }
            if (failure is not null && response.StatusCode is (HttpStatusCode.BadRequest or HttpStatusCode.Forbidden or
                HttpStatusCode.NotFound or HttpStatusCode.Conflict or HttpStatusCode.TooManyRequests))
                throw failure(response.StatusCode, bytes);
            if (path.StartsWith("ledgers", StringComparison.Ordinal) && response.StatusCode is
                HttpStatusCode.BadRequest or HttpStatusCode.NotFound or HttpStatusCode.Conflict or HttpStatusCode.TooManyRequests)
                throw new LedgerRequestException(response.StatusCode);
            throw new ApiConnectionException();
        }
        catch (OperationCanceledException error) when (!cancellationToken.IsCancellationRequested) { throw connectionFailure?.Invoke(error) ?? new ApiConnectionException(); }
        catch (HttpRequestException error) { throw connectionFailure?.Invoke(error) ?? new ApiConnectionException(); }
        catch (IOException error) { throw connectionFailure?.Invoke(error) ?? new ApiConnectionException(); }
        catch (FormatException error) { throw connectionFailure?.Invoke(error) ?? new ApiConnectionException(); }
    }

    private Uri ResolveRequestUri(string path)
    {
        if (!path.EndsWith("%20", StringComparison.Ordinal) || !path.Contains('?'))
            return Endpoint.Resolve(path);

        // .NET 11のUriは国際化クエリ末尾の%20を落とす。正規化とオリジン確認の後で末尾の区切り文字だけを外す。
        var canonical = Endpoint.Resolve(path + "&").AbsoluteUri;
        return new Uri(canonical[..^1], new UriCreationOptions { DangerousDisablePathAndQueryCanonicalization = true });
    }

    private static async Task<byte[]> ReadBoundedAsync(HttpContent content, CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength > MaximumResponseBytes) throw new ApiConnectionException();
        await using var source = await content.ReadAsStreamAsync(cancellationToken);
        using var destination = new MemoryStream();
        var buffer = new byte[4096];
        int count;
        while ((count = await source.ReadAsync(buffer, cancellationToken)) != 0)
        {
            if (destination.Length + count > MaximumResponseBytes) throw new ApiConnectionException();
            destination.Write(buffer, 0, count);
        }
        return destination.ToArray();
    }

    private static JsonDocument Parse(byte[] bytes, JsonDocumentOptions options = default)
    {
        try
        {
            var document = JsonDocument.Parse(bytes, options);
            if (document.RootElement.ValueKind == JsonValueKind.Object) return document;
            document.Dispose();
        }
        catch (JsonException) { }
        throw new ApiConnectionException();
    }

    private static (string Code, string? Field)? ReadBusinessProblem(HttpStatusCode status, byte[] bytes, HttpContentHeaders headers,
        HttpMethod? method = null, string[]? legacyMasterConflicts = null)
    {
        const string prefix = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#";
        if (status is HttpStatusCode.Forbidden or HttpStatusCode.NotFound or HttpStatusCode.TooManyRequests)
        {
            // HTTP境界では本文を要求しないが、今回移行した競合種別との状態不一致は応答異常とする。
            if (MismatchedMasterConflict(bytes))
                throw new ApiConnectionException();
            return null;
        }
        if (status is not (HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity or HttpStatusCode.Conflict or HttpStatusCode.ServiceUnavailable))
            return null;
        if (bytes.Length == 0)
        {
            if (status == HttpStatusCode.ServiceUnavailable || status == HttpStatusCode.Conflict && legacyMasterConflicts is not null)
                throw new ApiConnectionException();
            return null;
        }
        const string media = "application/problem+json";
        try
        {
            using var document = Parse(bytes, new JsonDocumentOptions { AllowDuplicateProperties = false });
            var root = document.RootElement;
            var isProblemMedia = string.Equals(headers.ContentType?.MediaType, media, StringComparison.OrdinalIgnoreCase);
            var conflictCode = String(root, "code");
            var type = String(root, "type");
            if (status != HttpStatusCode.Conflict &&
                (!root.TryGetProperty("type", out _) && IsMasterConflictCode(conflictCode) ||
                 type == prefix + "duplicate_name" || type == prefix + "created_result_deleted"))
                throw new ApiConnectionException();
            if (status == HttpStatusCode.Conflict)
            {
                if (type != prefix + "duplicate_name" && type != prefix + "created_result_deleted")
                {
                    // 旧409のうち、移行対象外の既知業務エラーだけを従来の処理へ渡す。
                    if (isProblemMedia || root.TryGetProperty("type", out _) ||
                        conflictCode == "request_conflict" || IsMasterConflictCode(conflictCode) ||
                        legacyMasterConflicts is not null && (conflictCode is null || !legacyMasterConflicts.Contains(conflictCode)))
                        throw new ApiConnectionException();
                    return null;
                }
                if (legacyMasterConflicts is null ||
                    (type == prefix + "duplicate_name" ? method != HttpMethod.Post && method != HttpMethod.Patch : method != HttpMethod.Post))
                    throw new ApiConnectionException();
            }
            var code = status switch
            {
                HttpStatusCode.ServiceUnavailable => "store_unavailable",
                HttpStatusCode.UnprocessableEntity => "request_conflict",
                HttpStatusCode.Conflict => type == prefix + "duplicate_name" ? "duplicate_name" : "created_result_deleted",
                _ => "invalid_input"
            };
            var matchingType = String(root, "type") == prefix + code;
            if (!matchingType)
            {
                if (status is HttpStatusCode.UnprocessableEntity or HttpStatusCode.ServiceUnavailable || isProblemMedia || root.TryGetProperty("type", out _)) throw new ApiConnectionException();
                return null;
            }
            if (!isProblemMedia ||
                headers.ContentType!.Parameters.Any(parameter =>
                    string.Equals(parameter.Name, "charset", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(parameter.Value?.Trim('"'), "utf-8", StringComparison.OrdinalIgnoreCase)) ||
                String(root, "title") is null || String(root, "detail") is null ||
                (code == "duplicate_name" ? String(root, "field") != "name" : root.TryGetProperty("field", out _)) ||
                root.TryGetProperty("latest", out _) ||
                !root.TryGetProperty("status", out var value) || value.ValueKind != JsonValueKind.Number ||
                !value.TryGetInt32(out var number) || number != (int)status)
                throw new ApiConnectionException();
            ValidateStrings(root);
            if (status is HttpStatusCode.UnprocessableEntity or HttpStatusCode.ServiceUnavailable or HttpStatusCode.Conflict)
            {
                if (root.TryGetProperty("errors", out _) || root.TryGetProperty("permissions", out _)) throw new ApiConnectionException();
                return (code, code == "duplicate_name" ? "name" : null);
            }
            if (!root.TryGetProperty("errors", out var errors) || errors.ValueKind != JsonValueKind.Object)
                throw new ApiConnectionException();
            string? field = null;
            foreach (var error in errors.EnumerateObject())
            {
                if (error.Value.ValueKind != JsonValueKind.Array || error.Value.GetArrayLength() == 0 ||
                    error.Value.EnumerateArray().Any(message => message.ValueKind != JsonValueKind.String))
                    throw new ApiConnectionException();
                field ??= error.Name;
            }
            return (code, field ?? throw new ApiConnectionException());
        }
        catch (InvalidOperationException)
        {
            // JSON文字列の不正UTF-8や不正なサロゲートは、標準パーサーの文字列変換時にも判明する。
            throw new ApiConnectionException();
        }

        static bool IsMasterConflictCode(string? code) =>
            code is "duplicate_name" or "created_result_deleted" or
                "duplicate_person_name" or "duplicate_category_name" or "duplicate_payment_method_name";

        bool MismatchedMasterConflict(byte[] body)
        {
            if (body.Length == 0)
                return false;
            try
            {
                using var document = JsonDocument.Parse(body);
                if (document.RootElement.ValueKind != JsonValueKind.Object)
                    return false;

                var hasType = false;
                var hasOldCode = false;
                foreach (var property in document.RootElement.EnumerateObject())
                {
                    try
                    {
                        if (property.NameEquals("type"))
                        {
                            hasType = true;
                            if (property.Value.ValueKind == JsonValueKind.String &&
                                (property.Value.ValueEquals(prefix + "duplicate_name") ||
                                 property.Value.ValueEquals(prefix + "created_result_deleted")))
                                return true;
                        }
                        else if (property.NameEquals("code") && property.Value.ValueKind == JsonValueKind.String)
                            hasOldCode |= IsMasterConflictCode(property.Value.GetString());
                    }
                    catch (InvalidOperationException)
                    {
                        // 他項目の不正な文字列だけで、後続の固定URIの確認を中止しない。
                    }
                }
                return !hasType && hasOldCode;
            }
            catch (Exception error) when (error is JsonException or InvalidOperationException)
            {
                // 本文不問の境界応答に、新しいJSON必須条件を加えない。
                return false;
            }
        }

        // JsonDocumentは遅延デコードする。未知の拡張も含め、同じ文書の全キーと文字列を検証する。
        static void ValidateStrings(JsonElement element)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Object:
                    foreach (var property in element.EnumerateObject())
                    {
                        _ = property.Name;
                        ValidateStrings(property.Value);
                    }
                    break;
                case JsonValueKind.Array:
                    foreach (var item in element.EnumerateArray())
                        ValidateStrings(item);
                    break;
                case JsonValueKind.String:
                    _ = element.GetString();
                    break;
            }
        }
    }

    private static string? String(JsonElement json, string name) =>
        json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool Date(JsonElement json, string name, out DateTimeOffset value)
    {
        value = default;
        return json.TryGetProperty(name, out var item) && item.ValueKind == JsonValueKind.String && item.TryGetDateTimeOffset(out value);
    }
}
