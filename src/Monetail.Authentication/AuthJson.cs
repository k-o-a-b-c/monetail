using System.Buffers;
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

    internal static Task<T> ReadAsync<T>(HttpContext http) where T : class =>
        ReadBodyAsync(http, body =>
        {
            ValidateEncoding(http.Request, body.Span);
            return JsonSerializer.Deserialize<T>(body.Span, Options) ?? throw new AuthInputException();
        });

    internal static Task<(PasskeyChallenges<T>.Entry Entry, string CredentialJson)?> ReadVerificationAsync<T>(
        HttpContext http, PasskeyChallenges<T> challenges) =>
        ReadBodyAsync<(PasskeyChallenges<T>.Entry, string)?>(http, body =>
        {
            // 受信上限はHTTP境界であり、JSONの検証と異なりチャレンジを消費しない。
            var entry = challenges.Take(http);
            if (entry is null)
                return null;
            ValidateEncoding(http.Request, body.Span);
            return (entry, ReadCredentialJson(body.Span));
        });

    private static async Task<T> ReadBodyAsync<T>(HttpContext http, Func<ReadOnlyMemory<byte>, T> parse)
    {
        const int limit = AuthHttpBoundary.RequestLimit;
        var reader = http.Request.BodyReader;
        try
        {
            // 実バイト数を先に確定し、超過では資格情報を解析せずチャレンジを消費しない。
            var read = await reader.ReadAtLeastAsync(limit + 1, http.RequestAborted);
            try
            {
                if (read.IsCanceled)
                    throw new OperationCanceledException(http.RequestAborted);
                var buffer = read.Buffer;
                if (buffer.Length > limit)
                    throw new AuthInputException(StatusCodes.Status413PayloadTooLarge);
                return parse(buffer.IsSingleSegment ? buffer.First : buffer.ToArray());
            }
            finally
            {
                reader.AdvanceTo(read.Buffer.End);
            }
        }
        catch (BadHttpRequestException error)
        {
            throw new AuthInputException(error.StatusCode);
        }
        catch (JsonException)
        {
            throw new AuthInputException();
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
                // JSON文字列のUnicodeを検証する。資格情報の項目と値の意味はIdentityに委ねる。
                if (reader.TokenType is JsonTokenType.PropertyName or JsonTokenType.String)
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
        catch (InvalidOperationException)
        {
            throw new AuthInputException();
        }
    }
}

internal sealed class AuthInputException(int? boundaryStatus = null) : Exception
{
    internal int? BoundaryStatus { get; } = boundaryStatus;
}
