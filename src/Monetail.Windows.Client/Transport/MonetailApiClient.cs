using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Ledgers;

namespace Monetail.Windows.Client.Transport;

/// <summary>固定HTTPS接続先へMonetailの業務要求を送る。</summary>
public sealed partial class MonetailApiClient : IDisposable
{
    private const int MaximumBusinessResponseBytes = 16 * 1024 * 1024;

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

    private static byte[] CheckRequestSize(byte[] bytes, Func<Exception> tooLarge)
    {
        if (bytes.Length > BusinessWriteSize.MaximumBytes)
            throw tooLarge();
        return bytes;
    }

    private static bool IsRequestBoundary(HttpStatusCode status) =>
        status is HttpStatusCode.RequestEntityTooLarge or HttpStatusCode.UnsupportedMediaType;

    private enum MasterResource { People, Categories, PaymentMethods, Members }

    private Task<byte[]> SendAsync(HttpMethod method, string path, string bearer,
        CancellationToken cancellationToken, byte[]? body = null,
        Func<HttpStatusCode, string?, string?, Exception>? requestFailure = null, Guid? idempotencyKey = null,
        MasterResource? master = null,
        bool acceptsNotFound = true, bool acceptsForbidden = false,
        Action<HttpResponseMessage>? validateSuccess = null) =>
        SendResponseAsync<byte[]>(method, path, bearer, cancellationToken,
            ReadBusinessResponseAsync, body,
            requestFailure: requestFailure, idempotencyKey: idempotencyKey, master: master,
            acceptsNotFound: acceptsNotFound, acceptsForbidden: acceptsForbidden,
            validateSuccess: response =>
            {
                if (response.StatusCode != HttpStatusCode.OK &&
                    !(idempotencyKey.HasValue && response.StatusCode == HttpStatusCode.Created))
                    throw new ApiConnectionException();
                RequireJsonContent(response.Content);
                validateSuccess?.Invoke(response);
            });

    // 成功・エラーの受信境界を共用する。秘密を扱う招待だけは非圧縮に限る。
    private async Task<T> SendResponseAsync<T>(HttpMethod method, string path, string bearer,
        CancellationToken cancellationToken,
        Func<HttpContent, CancellationToken, Task<T>> readSuccess, byte[]? body = null,
        Func<HttpStatusCode, byte[], Exception>? recordBoundaryFailure = null,
        HttpStatusCode? successStatus = null, Func<HttpResponseMessage, CancellationToken, Task<Exception>>? readFailure = null,
        Func<Exception, Exception>? connectionFailure = null, Action<HttpResponseMessage>? validateSuccess = null, Guid? idempotencyKey = null, Func<HttpStatusCode, string?, string?, Exception>? requestFailure = null,
        MasterResource? master = null, bool cursorSent = false,
        bool acceptsInvitationState = false, bool acceptsNotFound = true, bool acceptsForbidden = false, bool acceptsZstd = true, Func<string, string, bool>? acceptsBalanceConflict = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(AuthenticationConnection.ConnectionTimeout);
        try
        {
            using var request = new HttpRequestMessage(method, ResolveRequestUri(path));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            if (acceptsZstd)
                request.Headers.AcceptEncoding.ParseAdd("zstd, identity");
            if (idempotencyKey is Guid key) request.Headers.Add("Idempotency-Key", $"\"{key:D}\"");
            if (body is not null)
            {
                request.Content = new ByteArrayContent(body);
                request.Content.Headers.ContentType = new("application/json") { CharSet = "utf-8" };
            }
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (response.StatusCode == HttpStatusCode.Unauthorized) throw new AuthenticationRejectedException();
            // 方向転換先へ認証情報を持ち出さない。生成用HttpClientでは自動転送も無効にする。
            if ((int)response.StatusCode is >= 300 and < 400) throw new ApiConnectionException();
            if (!acceptsZstd && !IsIdentityEncoding(response.Content.Headers))
                throw new ApiConnectionException();
            if (response.IsSuccessStatusCode)
            {
                if (successStatus is not null && response.StatusCode != successStatus) throw new ApiConnectionException();
                validateSuccess?.Invoke(response);
                return await readSuccess(response.Content, timeout.Token);
            }
            if (readFailure is not null) throw await readFailure(response, timeout.Token);
            var bytes = await ReadBusinessResponseAsync(response.Content, timeout.Token);
            if (ReadBusinessProblem(response.StatusCode, bytes, response.Content.Headers, method, master, cursorSent: cursorSent, acceptsInvitationState: acceptsInvitationState, acceptsNotFound: acceptsNotFound, acceptsForbidden: acceptsForbidden, acceptsBalanceConflict: acceptsBalanceConflict) is { } problem)
            {
                if (response.StatusCode == HttpStatusCode.UnprocessableEntity && idempotencyKey is null)
                    throw new ApiConnectionException();
                throw requestFailure?.Invoke(response.StatusCode, problem.Code, problem.Field) ?? new LedgerRequestException(response.StatusCode);
            }
            if (body is not null && IsRequestBoundary(response.StatusCode))
                throw requestFailure?.Invoke(response.StatusCode, null, null) ?? new LedgerRequestException(response.StatusCode);
            if (response.StatusCode is not (HttpStatusCode.BadRequest or HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests))
                throw new ApiConnectionException();
            if (recordBoundaryFailure is not null)
                throw recordBoundaryFailure(response.StatusCode, bytes);
            if (requestFailure is null)
            {
                // 家計簿操作には業務403の定義がない。
                if (response.StatusCode == HttpStatusCode.Forbidden)
                    throw new ApiConnectionException();
                throw new LedgerRequestException(response.StatusCode);
            }
            // 管理・税率のHTTP境界。429と本文なし403以外の本文は、従来どおり検証する。
            if (response.StatusCode == HttpStatusCode.TooManyRequests || response.StatusCode == HttpStatusCode.Forbidden && bytes.Length == 0)
                throw requestFailure(response.StatusCode, null, null);
            using var boundary = Parse(bytes);
            throw requestFailure(response.StatusCode, String(boundary.RootElement, "code"), String(boundary.RootElement, "field"));
        }
        catch (Exception error) when (error is HttpRequestException or IOException or FormatException ||
            error is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw connectionFailure?.Invoke(error) ?? new ApiConnectionException(error);
        }
    }

    private Uri ResolveRequestUri(string path)
    {
        if (!path.EndsWith("%20", StringComparison.Ordinal) || !path.Contains('?'))
            return Endpoint.Resolve(path);

        // .NET 11のUriは国際化クエリ末尾の%20を落とす。正規化とオリジン確認の後で末尾の区切り文字だけを外す。
        var canonical = Endpoint.Resolve(path + "&").AbsoluteUri;
        return new Uri(canonical[..^1], new UriCreationOptions { DangerousDisablePathAndQueryCanonicalization = true });
    }

    private Guid ReadCreatedRecordId(HttpResponseMessage response, Guid ledgerId, string collection)
    {
        var parts = ReadCreatedResourcePath(response).Split('/');
        if (parts.Length != 5 || parts[0] != "" || parts[1] != "ledgers" || parts[3] != collection ||
            parts[2].Length != 36 || !Guid.TryParseExact(parts[2], "D", out var ledger) || ledger != ledgerId ||
            parts[4].Length != 36 || !Guid.TryParseExact(parts[4], "D", out var id) || id == Guid.Empty)
            throw new ApiConnectionException();
        return id;
    }

    private string ReadCreatedResourcePath(HttpResponseMessage response)
    {
        // 通常のヘッダー読取でUriの正規化が走る前に、受信したパス自体を検証する。
        if (!response.Headers.NonValidated.TryGetValues("Location", out var locations))
            throw new ApiConnectionException();
        var values = locations.ToArray();
        if (values.Length != 1)
            throw new ApiConnectionException();
        var path = values[0];
        if (!path.StartsWith('/'))
        {
            if (!Uri.TryCreate(path, UriKind.Absolute, out var uri) || !uri.IsWellFormedOriginalString() || uri.Scheme != Endpoint.BaseUri.Scheme ||
                uri.Authority != Endpoint.BaseUri.Authority || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0)
                throw new ApiConnectionException();
            var start = path.IndexOf('/', path.IndexOf("://", StringComparison.Ordinal) + 3);
            path = start < 0 ? "" : path[start..];
        }
        return path;
    }

    private static void RequireJsonContent(HttpContent content)
    {
        var media = content.Headers.ContentType;
        if (!string.Equals(media?.MediaType, "application/json", StringComparison.OrdinalIgnoreCase) ||
            media!.Parameters.Any(p => string.Equals(p.Name, "charset", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(p.Value?.Trim('"'), "utf-8", StringComparison.OrdinalIgnoreCase)))
            throw new ApiConnectionException();
    }

    private static bool IsIdentityEncoding(HttpContentHeaders headers) =>
        headers.ContentEncoding.Count == 0 || headers.ContentEncoding.Count == 1 &&
        string.Equals(headers.ContentEncoding.Single(), "identity", StringComparison.OrdinalIgnoreCase);

    private static async Task<bool> ReadEmptyBusinessResponseAsync(HttpContent content, CancellationToken token)
    {
        // 201/204は展開して空になる本文ではなく、本文自体がないことを確認する。
        if (content.Headers.ContentLength is > 0 || !IsIdentityEncoding(content.Headers))
            throw new ApiConnectionException();
        await using var stream = await content.ReadAsStreamAsync(token);
        if (await stream.ReadAsync(new byte[1], token) != 0)
            throw new ApiConnectionException();
        token.ThrowIfCancellationRequested();
        return true;
    }

    private static Task<byte[]> ReadBusinessResponseAsync(HttpContent content, CancellationToken token) =>
        ReadBusinessResponseAsync(content, token, ResponseSizeFailure.FixedResponse);

    private static async Task<byte[]> ReadBusinessResponseAsync(HttpContent content, CancellationToken token, ResponseSizeFailure sizeFailure)
    {
        var codings = content.Headers.ContentEncoding;
        var coding = codings.Count == 1 ? codings.Single() : null;
        var compressed = string.Equals(coding, "zstd", StringComparison.OrdinalIgnoreCase);
        if (!compressed && !IsIdentityEncoding(content.Headers))
            throw new ApiConnectionException();

        var length = content.Headers.ContentLength;
        if (length > MaximumBusinessResponseBytes)
            throw new ApiConnectionException { SizeFailure = sizeFailure };
        await using var source = await content.ReadAsStreamAsync(token);
        using var received = new MemoryStream();
        await CopyBoundedAsync(source, received, MaximumBusinessResponseBytes, token, sizeFailure);
        if (length is not null && received.Length != length.Value)
            throw new ApiConnectionException();
        if (!compressed)
            return received.ToArray();
        if (received.Length == 0)
            throw new ApiConnectionException();

        received.Position = 0;
        using var decoded = new MemoryStream();
        await using var decoder = new ZstandardStream(received, new ZstandardDecompressionOptions { MaxWindowLog2 = 23 }, leaveOpen: true);
        try
        {
            await CopyBoundedAsync(decoder, decoded, MaximumBusinessResponseBytes, token, sizeFailure);
            // Seek可能な入力では標準展開がフレーム終端へ戻すため、余分なバイトを検出できる。
            if (received.Position != received.Length)
                throw new ApiConnectionException();
            return decoded.ToArray();
        }
        catch (InvalidDataException)
        {
            throw new ApiConnectionException();
        }
    }

    private static async Task CopyBoundedAsync(Stream source, MemoryStream destination, int limit, CancellationToken token,
        ResponseSizeFailure sizeFailure = ResponseSizeFailure.FixedResponse)
    {
        var buffer = new byte[4096];
        while (true)
        {
            var remaining = limit - (int)destination.Length;
            var count = await source.ReadAsync(buffer.AsMemory(0, Math.Min(remaining + 1, buffer.Length)), token);
            token.ThrowIfCancellationRequested();
            if (count == 0)
                return;
            if (count > remaining)
                throw new ApiConnectionException { SizeFailure = sizeFailure };
            destination.Write(buffer, 0, count);
        }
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

    private static JsonDocument ReadBusinessJson(byte[] bytes)
    {
        JsonDocument? document = null;
        try
        {
            document = Parse(bytes, new JsonDocumentOptions { AllowDuplicateProperties = false });
            ValidateStrings(document.RootElement);
            return document;
        }
        catch (InvalidOperationException)
        {
            // キーは重複検証中、値は文字列の読取時に遅延デコードされる。
            document?.Dispose();
            throw new ApiConnectionException();
        }
    }

    private static (string Code, string? Field)? ReadBusinessProblem(HttpStatusCode status, byte[] bytes, HttpContentHeaders headers,
        HttpMethod method, MasterResource? master = null, bool cursorSent = false, Func<string, bool>? acceptsMasterField = null, bool acceptsRevisionConflict = false, bool acceptsInvitationState = false, bool acceptsNotFound = true, bool acceptsForbidden = false, bool strictLedger = false, Func<string, string, bool>? acceptsBalanceConflict = null)
    {
        // 404は操作が許す正規の業務Problemだけを確定拒否として扱う。
        if (!acceptsNotFound && status == HttpStatusCode.NotFound)
            throw new ApiConnectionException();
        var notFoundProblem = status == HttpStatusCode.NotFound;
        var boundary = status is HttpStatusCode.Forbidden or HttpStatusCode.NotFound or HttpStatusCode.TooManyRequests ||
            IsRequestBoundary(status);
        if (!boundary && status is not (HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity or HttpStatusCode.Conflict or HttpStatusCode.ServiceUnavailable))
            return null;
        var media = headers.ContentType?.MediaType;
        var isProblemMedia = string.Equals(media, "application/problem+json", StringComparison.OrdinalIgnoreCase);
        var requiresJson = notFoundProblem || isProblemMedia || boundary && (string.Equals(media, "application/json", StringComparison.OrdinalIgnoreCase) ||
            media?.EndsWith("+json", StringComparison.OrdinalIgnoreCase) == true);
        if (bytes.Length == 0)
        {
            if (requiresJson ||
                status is HttpStatusCode.ServiceUnavailable or HttpStatusCode.Conflict ||
                status == HttpStatusCode.BadRequest && method != HttpMethod.Get)
                throw new ApiConnectionException();
            return null;
        }
        const string prefix = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#";
        try
        {
            using var document = ReadDocument();
            if (document is null)
                return null;
            if (requiresJson && headers.ContentType?.Parameters.Any(parameter =>
                string.Equals(parameter.Name, "charset", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(parameter.Value?.Trim('"'), "utf-8", StringComparison.OrdinalIgnoreCase)) == true)
                throw new ApiConnectionException();
            var root = document.RootElement;
            var conflictCode = String(root, "code");
            var type = String(root, "type");
            var forbiddenProblem = type == prefix + "forbidden";
            if (forbiddenProblem && (status != HttpStatusCode.Forbidden || !acceptsForbidden) ||
                string.IsNullOrWhiteSpace(type) && conflictCode == "forbidden")
                throw new ApiConnectionException();
            if (status == HttpStatusCode.Forbidden && !forbiddenProblem &&
                (requiresJson || root.TryGetProperty("permissions", out _) || root.TryGetProperty("type", out _)))
                throw new ApiConnectionException();
            if (!notFoundProblem &&
                (type == prefix + "not_found" || string.IsNullOrWhiteSpace(type) && conflictCode == "not_found"))
                throw new ApiConnectionException();
            // 本人の役割変更と除外はWindowsから送信しない。正常な業務拒否として採用できる操作はない。
            if (type is prefix + "self_role_change" or prefix + "self_exclusion" ||
                type is null && conflictCode is "self_role_change" or "self_exclusion")
                throw new ApiConnectionException();
            // 招待の受領はWeb専用。どのWindows操作でもこの404を確定した拒否にできない。
            if (type == prefix + "invitation_invalid" ||
                string.IsNullOrWhiteSpace(type) && conflictCode == "invitation_invalid")
                throw new ApiConnectionException();
            var invitationCode = type switch
            {
                prefix + "invitation_used" => "invitation_used",
                prefix + "invitation_revoked" => "invitation_revoked",
                prefix + "invitation_expired" => "invitation_expired",
                _ => null
            };
            if (invitationCode is not null && (status != HttpStatusCode.Conflict || method != HttpMethod.Post || !acceptsInvitationState) ||
                type is null && conflictCode is "invitation_used" or "invitation_revoked" or "invitation_expired")
                throw new ApiConnectionException();
            var masterCode = type switch
            {
                prefix + "revision_conflict" => "revision_conflict",
                prefix + "duplicate_balance" => "duplicate_balance",
                prefix + "person_already_assigned" => "person_already_assigned",
                prefix + "duplicate_name" => "duplicate_name",
                prefix + "created_result_deleted" => "created_result_deleted",
                prefix + "category_income_expense_conflict" => "category_income_expense_conflict",
                prefix + "referenced" => "referenced",
                prefix + "period_conflict" => "period_conflict",
                prefix + "payment_method_valuation_conflict" => "payment_method_valuation_conflict",
                _ => null
            };
            if (status != HttpStatusCode.Conflict &&
                (!root.TryGetProperty("type", out _) && IsMasterConflictCode(conflictCode) || masterCode is not null))
                throw new ApiConnectionException();
            if (status != HttpStatusCode.BadRequest &&
                (type == prefix + "invalid_input" || !root.TryGetProperty("type", out _) && conflictCode == "invalid_input"))
                throw new ApiConnectionException();
            if (status != HttpStatusCode.Conflict && !root.TryGetProperty("type", out _) && conflictCode == "revision_conflict")
                throw new ApiConnectionException();
            var changedMaster = type == prefix + "master_changed";
            if (changedMaster && (status != HttpStatusCode.BadRequest || method != HttpMethod.Put || acceptsMasterField is null) ||
                !root.TryGetProperty("type", out _) && conflictCode == "master_changed")
                throw new ApiConnectionException();
            var cursorProblem = type == prefix + "invalid_cursor";
            if (cursorProblem && (status != HttpStatusCode.BadRequest || !cursorSent) ||
                !root.TryGetProperty("type", out _) && conflictCode == "invalid_cursor")
                throw new ApiConnectionException();
            if (boundary && !notFoundProblem && !forbiddenProblem)
            {
                // 家計簿操作のHTTP境界拒否と別種の業務Problemを混同しない。
                if ((strictLedger || acceptsBalanceConflict is not null || IsRequestBoundary(status)) && (isProblemMedia || root.TryGetProperty("type", out _) || root.TryGetProperty("status", out _) ||
                    root.TryGetProperty("code", out _) || root.TryGetProperty("latest", out _) || root.TryGetProperty("errors", out _)))
                    throw new ApiConnectionException();
                // JSONと明示された境界応答では、未知項目のキーと文字列も検証する。
                if (requiresJson)
                    ValidateStrings(root);
                return null;
            }
            if (status == HttpStatusCode.Conflict && invitationCode is null)
            {
                var validOperation = masterCode switch
                {
                    "duplicate_balance" => acceptsBalanceConflict is not null,
                    "revision_conflict" => acceptsBalanceConflict is not null || acceptsRevisionConflict ||
                        master is not null && (method == HttpMethod.Patch || method == HttpMethod.Delete ||
                            method == HttpMethod.Put && master != MasterResource.Members),
                    _ when master is null => strictLedger && masterCode == "referenced" && method == HttpMethod.Delete,
                    "person_already_assigned" => master == MasterResource.Members && method == HttpMethod.Patch,
                    _ when master == MasterResource.Members => false,
                    "duplicate_name" => method == HttpMethod.Post || method == HttpMethod.Patch,
                    "created_result_deleted" => method == HttpMethod.Post,
                    "category_income_expense_conflict" => master == MasterResource.Categories && method == HttpMethod.Patch,
                    "referenced" => method == HttpMethod.Delete,
                    "period_conflict" => method == HttpMethod.Patch,
                    "payment_method_valuation_conflict" => master == MasterResource.PaymentMethods && method == HttpMethod.Patch,
                    _ => false
                };
                if (!validOperation)
                    throw new ApiConnectionException();
            }
            var code = status switch
            {
                HttpStatusCode.ServiceUnavailable => "store_unavailable",
                HttpStatusCode.NotFound => "not_found",
                HttpStatusCode.Forbidden => "forbidden",
                HttpStatusCode.UnprocessableEntity => "request_conflict",
                HttpStatusCode.Conflict => invitationCode ?? masterCode!,
                _ => changedMaster ? "master_changed" : cursorProblem ? "invalid_cursor" : "invalid_input"
            };
            if (type != prefix + code)
                throw new ApiConnectionException();
            var problemField = String(root, "field");
            var validField = code switch
            {
                "duplicate_balance" or "revision_conflict" when acceptsBalanceConflict is not null =>
                    problemField is not null && acceptsBalanceConflict(code, problemField),
                "master_changed" => problemField is not null && acceptsMasterField!(problemField),
                "invalid_cursor" => problemField == "cursor",
                "person_already_assigned" => problemField == "personId",
                "duplicate_name" => problemField == "name",
                "category_income_expense_conflict" => problemField == "incomeExpense",
                "period_conflict" => problemField is "validFrom" or "validTo",
                "payment_method_valuation_conflict" => problemField == "hasValuation",
                _ => !root.TryGetProperty("field", out _)
            };
            if (!isProblemMedia ||
                String(root, "title") is null || String(root, "detail") is null || !validField ||
                root.TryGetProperty("latest", out _) || root.TryGetProperty("permissions", out _) ||
                !root.TryGetProperty("status", out var value) || value.ValueKind != JsonValueKind.Number ||
                !value.TryGetInt32(out var number) || number != (int)status)
                throw new ApiConnectionException();
            ValidateStrings(root);
            if (code != "invalid_input")
            {
                if (root.TryGetProperty("errors", out _)) throw new ApiConnectionException();
                return (code, problemField);
            }
            if (!root.TryGetProperty("errors", out var errors))
                return (code, null);
            if (errors.ValueKind != JsonValueKind.Object)
                throw new ApiConnectionException();
            string? field = null;
            var count = 0;
            foreach (var error in errors.EnumerateObject())
            {
                if (error.Value.ValueKind != JsonValueKind.Array || error.Value.GetArrayLength() == 0 ||
                    error.Value.EnumerateArray().Any(message => message.ValueKind != JsonValueKind.String))
                    throw new ApiConnectionException();
                field ??= error.Name;
                count++;
            }
            if (field is null)
                throw new ApiConnectionException();
            // 参加者編集では単独の人物欄エラーだけを人物不在からの復旧に使う。
            return (code, master == MasterResource.Members && method == HttpMethod.Patch && count != 1 ? null : field);
        }
        catch (InvalidOperationException)
        {
            // JSON文字列の不正UTF-8や不正なサロゲートは、標準パーサーの文字列変換時にも判明する。
            throw new ApiConnectionException();
        }

        static bool IsMasterConflictCode(string? code) =>
            code is "duplicate_balance" or "payment_method_valuation_conflict" or "person_already_assigned" or "category_income_expense_conflict" or "duplicate_name" or "created_result_deleted" or "referenced" or "period_conflict" or
                "duplicate_person_name" or "duplicate_category_name" or "duplicate_payment_method_name" or
                "person_referenced" or "category_referenced" or "payment_method_referenced" or
                "person_period_conflict" or "category_period_conflict" or "payment_method_period_conflict";

        JsonDocument? ReadDocument()
        {
            try { return Parse(bytes, new JsonDocumentOptions { AllowDuplicateProperties = false }); }
            catch (ApiConnectionException) when (boundary && !requiresJson)
            {
                // HTML等の境界応答には、業務JSONの本文を要求しない。
                return null;
            }
        }

    }

    // JsonDocumentは遅延デコードする。未知の拡張も含め、同じ文書の全キーと文字列を検証する。
    private static void ValidateStrings(JsonElement element)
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

    private static string? String(JsonElement json, string name) =>
        json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool ReadUtcDate(JsonElement json, string name, out DateTimeOffset value)
    {
        value = default;
        return json.TryGetProperty(name, out var item) && item.ValueKind == JsonValueKind.String &&
            item.GetString() is string text && (text.EndsWith('Z') || text.EndsWith("+00:00", StringComparison.Ordinal)) &&
            item.TryGetDateTimeOffset(out value);
    }
}
