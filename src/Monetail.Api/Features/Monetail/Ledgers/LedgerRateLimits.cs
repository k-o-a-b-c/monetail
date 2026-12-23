using System.Globalization;
using System.Threading.RateLimiting;
using Monetail.Authentication;

namespace Monetail.Api.Features.Monetail.Ledgers;

/// <summary>家計簿APIの回数を、検証済みアカウントと用途ごとに制限する。</summary>
public static class LedgerRateLimits
{
    /// <summary>家計簿・人物・参加者・招待の書込の回数制限を識別する。</summary>
    public const string WritePolicy = "ledger-write";
    /// <summary>参照と開く操作で共有する回数制限を識別する。</summary>
    public const string ReadPolicy = "ledger-read";

    /// <summary>書込20回・参照と開く操作120回の独立した1分枠を登録する。</summary>
    public static void AddLedgerRateLimits(this IServiceCollection services)
    {
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = static (context, _) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var remaining))
                {
                    var seconds = Math.Max(0, Math.Ceiling(remaining.TotalSeconds));
                    context.HttpContext.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
                }
                return ValueTask.CompletedTask;
            };
            options.AddPolicy(WritePolicy, http => ForAccount(http, 20));
            options.AddPolicy(ReadPolicy, http => ForAccount(http, 120));
        });
    }

    /// <summary>有効なログインのアカウントIDで枠を共有し、未認証要求は認証処理へ渡す。</summary>
    private static RateLimitPartition<string> ForAccount(HttpContext http, int permitLimit) =>
        http.TryGetCurrentSession(out var current)
            ? RateLimitPartition.GetFixedWindowLimiter(current.AuthUserId, _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = permitLimit, Window = TimeSpan.FromMinutes(1), QueueLimit = 0
            })
            : RateLimitPartition.GetNoLimiter<string>("unauthenticated");
}
