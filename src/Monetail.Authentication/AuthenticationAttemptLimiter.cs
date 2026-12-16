using System.Globalization;
using System.Threading.RateLimiting;

namespace Monetail.Authentication;

/// <summary>認証共通と自己登録開始のIP枠を独立して管理する。</summary>
internal sealed class AuthenticationAttemptLimiter : IDisposable
{
    private readonly PartitionedRateLimiter<string> authentication = FixedWindow(20, TimeSpan.FromMinutes(1));
    private readonly PartitionedRateLimiter<string> selfRegistration = FixedWindow(5, TimeSpan.FromMinutes(10));

    internal static PartitionedRateLimiter<string> FixedWindow(int permits, TimeSpan window) =>
        PartitionedRateLimiter.Create<string, string>(key =>
            RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = permits, Window = window, QueueLimit = 0
            }));

    /// <summary>認証共通枠の目印が付いた要求だけを、標準OAuth処理より先に制限する。</summary>
    public async Task InvokeAsync(HttpContext http, RequestDelegate next)
    {
        if (http.GetEndpoint()?.Metadata.GetMetadata<AuthenticationAttemptLimit>() is not null &&
            !TryAcquire(authentication, http))
            return;
        await next(http);
    }

    public bool TryAcquireSelfRegistration(HttpContext http) => TryAcquire(selfRegistration, http);

    private static bool TryAcquire(PartitionedRateLimiter<string> limiter, HttpContext http)
    {
        using var lease = limiter.AttemptAcquire(http.Connection.RemoteIpAddress?.ToString() ?? "unknown");
        if (lease.IsAcquired) return true;
        http.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        if (lease.TryGetMetadata(MetadataName.RetryAfter, out var remaining))
        {
            var seconds = Math.Max(0, Math.Ceiling(remaining.TotalSeconds));
            http.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
        }
        return false;
    }

    public void Dispose()
    {
        authentication.Dispose();
        selfRegistration.Dispose();
    }
}

// 早期の認証共通IP枠を適用するルートの目印。
internal sealed class AuthenticationAttemptLimit;
