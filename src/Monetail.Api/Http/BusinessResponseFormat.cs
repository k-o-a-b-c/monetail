using Microsoft.Net.Http.Headers;

namespace Monetail.Api.Http;

[Flags]
internal enum BusinessBody
{
    Json = 0,
    NoRequest = 1,
    NoSuccess = 2,
    Secret = 4,
}

internal sealed record BusinessBodyPolicy(BusinessBody Body);

/// <summary>業務処理の確定に必要な応答形式の成立可否を、要求単位で保持する。</summary>
public sealed class BusinessResponseFormat
{
    private double identity = 1;
    private double zstd;
    private bool successHasBody;

    internal bool CanSendBody => identity > 0 || zstd > 0;

    internal bool SetPreferences(HttpRequest request, bool canCompress, bool hasSuccessBody)
    {
        successHasBody = hasSuccessBody;
        var preferences = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var field in request.Headers.AcceptEncoding)
        {
            foreach (var member in (field ?? "").Split(','))
            {
                var entry = member.Trim(' ', '\t');
                if (entry.Length == 0) continue;
                if (StringWithQualityHeaderValue.TryParse(entry, out var coding) && ValidWeight(entry))
                {
                    var name = coding.Value.ToString();
                    var q = coding.Quality ?? 1;
                    if (preferences.TryAdd(name, q) || preferences[name] == q) continue;
                }

                identity = zstd = 0;
                return false;
            }
        }

        identity = preferences.TryGetValue("identity", out var qIdentity) ? qIdentity
            : preferences.TryGetValue("*", out var wildcard) && wildcard == 0 ? 0 : 1;
        zstd = canCompress ? preferences.GetValueOrDefault("zstd", preferences.GetValueOrDefault("*")) : 0;
        return true;
    }

    private static bool ValidWeight(string entry)
    {
        var equals = entry.IndexOf('=');
        if (equals < 0) return true;
        var q = entry.AsSpan(equals + 1).Trim(" \t");
        if (q.Length is < 1 or > 5 || q[0] is not ('0' or '1')) return false;
        if (q.Length == 1) return true;
        if (q[1] != '.') return false;
        foreach (var digit in q[2..])
        {
            if (digit is < '0' or > '9' || q[0] == '1' && digit != '0') return false;
        }
        return true;
    }

    internal bool Compress(long? uncompressedLength) =>
        zstd > 0 && (identity == 0 || zstd > identity ||
            zstd == identity && (uncompressedLength is null or >= 1024));

    /// <summary>本文ありの成功応答を返せる場合だけ、既存のトランザクションを確定する。</summary>
    public void RequireSuccessfulResponse()
    {
        if (successHasBody && !CanSendBody) throw new ResponseNotAcceptableException();
    }

    internal IResult BoundaryResult(IResult result) =>
        !CanSendBody && result is IStatusCodeHttpResult { StatusCode: int status }
            ? Results.StatusCode(status)
            : result;

    internal sealed class ResponseNotAcceptableException : Exception;
}

internal static class BusinessResponseEndpoints
{
    internal static TBuilder WithBusinessFormat<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(new BusinessBodyPolicy(BusinessBody.Json)).AddEndpointFilter(new BusinessResponseFilter());

    private sealed class BusinessResponseFilter : IEndpointFilter
    {
        public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
        {
            try
            {
                var result = await next(invocation);
                var format = invocation.HttpContext.RequestServices.GetRequiredService<BusinessResponseFormat>();
                if (!format.CanSendBody && result is IResult httpResult and IValueHttpResult { Value: not null })
                {
                    if (result is IStatusCodeHttpResult { StatusCode: 401 or 503 })
                        return format.BoundaryResult(httpResult);
                    return Results.StatusCode(406);
                }
                return result;
            }
            catch (BusinessResponseFormat.ResponseNotAcceptableException)
            {
                return Results.StatusCode(406);
            }
        }
    }
}
