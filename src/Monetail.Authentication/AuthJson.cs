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

    internal static async Task<T> ReadAsync<T>(HttpContext http) where T : class
    {
        var body = await ReadBodyAsync(http);
        ValidateEncoding(http.Request, body);
        try
        {
            return JsonSerializer.Deserialize<T>(body.Span, Options) ?? throw new AuthInputException();
        }
        catch (JsonException)
        {
            throw new AuthInputException();
        }
    }

    internal static async Task<(PasskeyChallenges<T>.Entry Entry, string CredentialJson)?> ReadVerificationAsync<T>(
        HttpContext http, PasskeyChallenges<T> challenges)
    {
        // 受信上限はHTTP境界であり、JSONの検証と異なりチャレンジを消費しない。
        var body = await ReadBodyAsync(http);
        var entry = challenges.Take(http);
        if (entry is null) return null;

        ValidateEncoding(http.Request, body);
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                document.RootElement.EnumerateObject().Count() != 1 ||
                !document.RootElement.TryGetProperty("credential", out var credential) ||
                credential.ValueKind != JsonValueKind.Object)
                throw new AuthInputException();

            // JsonDocumentは文字列を遅延デコードする。Unicodeだけを検証し、資格情報の項目はIdentityに委ねる。
            ValidateStrings(credential);
            return (entry, credential.GetRawText());
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            throw new AuthInputException();
        }
    }

    private static async Task<ReadOnlyMemory<byte>> ReadBodyAsync(HttpContext http)
    {
        const int limit = AuthHttpBoundary.RequestLimit;
        const int initialCapacity = 4 * 1024 + 1;
        const int mediumCapacity = 16 * 1024 + 1;
        // Content-Lengthは容量のヒントにだけ使い、受信した実際のバイト数で上限を確認する。
        var declaredLength = http.Request.ContentLength;
        var buffer = new byte[declaredLength is >= 0 and <= limit ? (int)declaredLength.Value + 1 : initialCapacity];
        var length = 0;
        try
        {
            while (true)
            {
                length += await http.Request.Body.ReadAtLeastAsync(buffer.AsMemory(length), buffer.Length - length, false,
                    cancellationToken: http.RequestAborted);
                if (length > limit)
                    throw new AuthInputException(StatusCodes.Status413PayloadTooLarge);
                if (length < buffer.Length)
                    return buffer.AsMemory(0, length);

                var nextCapacity = buffer.Length < initialCapacity ? initialCapacity
                    : buffer.Length < mediumCapacity ? mediumCapacity : limit + 1;
                Array.Resize(ref buffer, nextCapacity);
            }
        }
        catch (BadHttpRequestException error)
        {
            throw new AuthInputException(error.StatusCode);
        }
    }

    private static void ValidateEncoding(HttpRequest request, ReadOnlyMemory<byte> body)
    {
        var charset = request.GetTypedHeaders().ContentType?.Charset;
        if ((charset is { HasValue: true } &&
            !string.Equals(charset.Value.ToString().Trim('"'), "utf-8", StringComparison.OrdinalIgnoreCase)) ||
            body.Span.StartsWith("\uFEFF"u8))
            throw new AuthInputException();
        try
        {
            _ = Utf8.GetCharCount(body.Span);
        }
        catch (DecoderFallbackException)
        {
            throw new AuthInputException();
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

internal sealed class AuthInputException(int? boundaryStatus = null) : Exception
{
    internal int? BoundaryStatus { get; } = boundaryStatus;
}
