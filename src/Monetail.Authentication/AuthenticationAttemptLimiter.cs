using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace Monetail.Authentication;

/// <summary>OAuthの早期拒否と既存認証を、同じIP単位の1分20回の枠で数える。</summary>
internal sealed class AuthenticationAttemptLimiter : IDisposable
{
    private readonly PartitionedRateLimiter<string> limiter = PartitionedRateLimiter.Create<string, string>(
        key => RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 20, Window = TimeSpan.FromMinutes(1), QueueLimit = 0
        }));

    /// <summary>認証用ポリシーの要求だけを、標準OAuth処理より先に制限する。</summary>
    public async Task InvokeAsync(HttpContext http, RequestDelegate next)
    {
        if (http.GetEndpoint()?.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName == "passkey-authentication")
        {
            using var lease = limiter.AttemptAcquire(http.Connection.RemoteIpAddress?.ToString() ?? "unknown");
            if (!lease.IsAcquired)
            {
                http.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                if (lease.TryGetMetadata(MetadataName.RetryAfter, out var remaining))
                {
                    var seconds = Math.Max(0, Math.Ceiling(remaining.TotalSeconds));
                    http.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
                }
                return;
            }
        }
        await next(http);
    }

    /// <summary>IPごとの制限状態と内部タイマーを解放する。</summary>
    public void Dispose() => limiter.Dispose();
}
