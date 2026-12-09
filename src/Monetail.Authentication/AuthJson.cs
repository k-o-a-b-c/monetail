using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Monetail.Authentication;

internal static class AuthJson
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.General)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true
    };

    internal static async Task<(T? Request, IResult? Failure)> ReadAsync<T>(HttpContext http) where T : class
    {
        var (body, status) = await ReadBodyAsync(http);
        if (status is int boundaryStatus) return (null, Results.StatusCode(boundaryStatus));
        if (!HasValidEncoding(http.Request, body)) return (null, AuthProblems.InvalidInput());
        try
        {
            if (JsonSerializer.Deserialize<T>(body.Span, Options) is { } request)
                return (request, null);
        }
        catch (JsonException) { }
        return (null, AuthProblems.InvalidInput());
    }

    internal static async Task<((PasskeyChallenges<T>.Entry Entry, string CredentialJson)? Attempt, IResult? Failure)>
        ReadVerificationAsync<T>(HttpContext http, PasskeyChallenges<T> challenges)
    {
        // 受信上限はHTTP境界であり、JSONの検証と異なりチャレンジを消費しない。
        var (body, status) = await ReadBodyAsync(http);
        if (status is int boundaryStatus) return (null, Results.StatusCode(boundaryStatus));
        var entry = challenges.Take(http);
        if (entry is null) return (null, null);
        if (!HasValidEncoding(http.Request, body)) return (null, AuthProblems.InvalidInput());

        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                document.RootElement.EnumerateObject().Count() != 1 ||
                !document.RootElement.TryGetProperty("credential", out var credential) ||
                credential.ValueKind != JsonValueKind.Object)
                return (null, AuthProblems.InvalidInput());

            // JsonDocumentは文字列を遅延デコードする。Unicodeだけを検証し、資格情報の項目はIdentityに委ねる。
            ValidateStrings(credential);
            return ((entry, credential.GetRawText()), null);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            return (null, AuthProblems.InvalidInput());
        }
    }

    private static async Task<(ReadOnlyMemory<byte> Body, int? Status)> ReadBodyAsync(HttpContext http)
    {
        var buffer = new byte[AuthHttpBoundary.RequestLimit + 1];
        try
        {
            var length = await http.Request.Body.ReadAtLeastAsync(buffer, buffer.Length, false,
                cancellationToken: http.RequestAborted);
            return length <= AuthHttpBoundary.RequestLimit
                ? (buffer.AsMemory(0, length), null)
                : (default, StatusCodes.Status413PayloadTooLarge);
        }
        catch (BadHttpRequestException error)
        {
            return (default, error.StatusCode);
        }
    }

    private static bool HasValidEncoding(HttpRequest request, ReadOnlyMemory<byte> body)
    {
        var charset = request.GetTypedHeaders().ContentType?.Charset;
        if ((charset is { HasValue: true } &&
            !string.Equals(charset.Value.ToString().Trim('"'), "utf-8", StringComparison.OrdinalIgnoreCase)) ||
            body.Span.StartsWith("\uFEFF"u8))
            return false;
        try
        {
            _ = Utf8.GetCharCount(body.Span);
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    private static void ValidateStrings(JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.String:
                _ = value.GetString();
                break;
            case JsonValueKind.Object:
                foreach (var property in value.EnumerateObject())
                {
                    _ = property.Name;
                    ValidateStrings(property.Value);
                }
                break;
            case JsonValueKind.Array:
                foreach (var item in value.EnumerateArray()) ValidateStrings(item);
                break;
        }
    }
}
