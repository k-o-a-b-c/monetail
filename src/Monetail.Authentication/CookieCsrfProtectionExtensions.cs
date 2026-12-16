namespace Monetail.Authentication;

/// <summary>ホストの保護ルートにCookie向けのCSRFトークン検証を適用する。</summary>
public static class CookieCsrfProtectionExtensions
{
    /// <summary>CSRF検証を登録し、検証失敗をホストのHTTP応答形式に合わせる。</summary>
    /// <remarks>ルートの認証・認可要件はホストが別途指定する。</remarks>
    public static TBuilder RequireCookieCsrfProtection<TBuilder>(this TBuilder builder,
        Func<HttpContext, IResult, IResult> formatFailure) where TBuilder : IEndpointConventionBuilder
    {
        ArgumentNullException.ThrowIfNull(formatFailure);
        return builder.WithMetadata(typeof(AuthRequestFilter)).AddEndpointFilter((invocation, next) =>
            invocation.HttpContext.RequestServices.GetRequiredService<AuthRequestFilter>()
                .InvokeForHostAsync(invocation, next, formatFailure));
    }

    /// <summary>本文の拒否や展開より先に、CSRF保護を指定したルートのトークンを検証する。</summary>
    /// <remarks>認証・認可の後、本文を読む前に呼ぶ。成功時は後続フィルターで再検証しない。</remarks>
    public static Task<IResult?> CheckCookieCsrfBeforeBodyAsync(this HttpContext http) =>
        http.GetEndpoint()?.Metadata.Contains(typeof(AuthRequestFilter)) == true
            ? http.RequestServices.GetRequiredService<AuthRequestFilter>()
                .CheckHostAsync(http, AuthHttpBoundary.IsEncoded(http.Request))
            : Task.FromResult<IResult?>(null);
}
