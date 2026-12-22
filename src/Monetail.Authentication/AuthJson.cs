using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;

namespace Monetail.Authentication;

internal static class AuthJson
{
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
        ValidateEncoding(http.Request, body.Span);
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
        if (entry is null)
            return null;
        ValidateEncoding(http.Request, body.Span);
        return (entry, ReadCredentialJson(body.Span));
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

    private static void ValidateEncoding(HttpRequest request, ReadOnlySpan<byte> body)
    {
        var charset = request.GetTypedHeaders().ContentType?.Charset;
        if ((charset is { HasValue: true } &&
            !string.Equals(charset.Value.ToString().Trim('"'), "utf-8", StringComparison.OrdinalIgnoreCase)) ||
            body.StartsWith("\uFEFF"u8) || !Utf8.IsValid(body))
            throw new AuthInputException();
    }

    private static string ReadCredentialJson(ReadOnlySpan<byte> body)
    {
        try
        {
            var reader = new Utf8JsonReader(body);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject ||
                !reader.Read() || reader.TokenType != JsonTokenType.PropertyName || !reader.ValueTextEquals("credential"u8) ||
                !reader.Read() || reader.TokenType != JsonTokenType.StartObject)
                throw new AuthInputException();

            var start = (int)reader.TokenStartIndex;
            while (reader.Read())
            {
                // 本文のUTF-8は検証済み。エスケープされた文字列だけ展開してサロゲートを検証する。
                if (reader.TokenType is (JsonTokenType.PropertyName or JsonTokenType.String) && reader.ValueIsEscaped)
                    _ = reader.GetString();
                if (reader.TokenType != JsonTokenType.EndObject || reader.CurrentDepth != 1)
                    continue;
                var end = (int)reader.BytesConsumed;
                if (!reader.Read() || reader.TokenType != JsonTokenType.EndObject || reader.Read())
                    throw new AuthInputException();
                return Encoding.UTF8.GetString(body[start..end]);
            }
            throw new AuthInputException();
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            throw new AuthInputException();
        }
    }
}

internal sealed class AuthInputException(int? boundaryStatus = null) : Exception
{
    internal int? BoundaryStatus { get; } = boundaryStatus;
}
