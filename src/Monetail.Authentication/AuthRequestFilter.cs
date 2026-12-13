using Microsoft.AspNetCore.Antiforgery;
using Microsoft.Extensions.Options;

namespace Monetail.Authentication;

/// <summary>認証と保護APIのCSRFを確認し、秘密情報を含めない障害応答を返す。</summary>
public sealed class AuthRequestFilter(IAntiforgery csrf, ILogger<AuthRequestFilter> logger,
    IOptions<AntiforgeryOptions> options, AuthApplication application) : IEndpointFilter
{
    private enum Failure { InvalidCsrf, StoreUnavailable }

    /// <summary>業務HTTP境界が本文等を拒否する前に認証・CSRFを確認する。</summary>
    public async Task<IResult?> CheckAsync(HttpContext http, bool encoded) =>
        await CheckCoreAsync(http, encoded) is { } failure ? Response(failure, authResponse: false) : null;

    internal async Task<IResult?> CheckAuthAsync(HttpContext http, bool encoded) =>
        await CheckCoreAsync(http, encoded) is { } failure ? Response(failure, authResponse: true) : null;

    private async Task<Failure?> CheckCoreAsync(HttpContext http, bool encoded)
    {
        if (http.Items.ContainsKey(typeof(AuthRequestFilter))) return null;
        try
        {
            var method = http.Request.Method;
            if (!application.IsAuthenticatedBearer(http) &&
                (HttpMethods.IsPost(method) || HttpMethods.IsPatch(method) || HttpMethods.IsPut(method) || HttpMethods.IsDelete(method)))
            {
                // 圧縮対象外のフォーム本文からはトークンを読み取らない。
                var header = options.Value.HeaderName;
                if (encoded && http.Request.HasFormContentType &&
                    (header is null || string.IsNullOrEmpty(http.Request.Headers[header])))
                    return Failure.InvalidCsrf;
                await csrf.ValidateRequestAsync(http);
            }
            http.Items[typeof(AuthRequestFilter)] = true;
            return null;
        }
        catch (AntiforgeryValidationException)
        {
            return Failure.InvalidCsrf;
        }
        catch (Exception exception) when (AuthStoreFailure.Is(exception))
        {
            return ReportStoreFailure(exception);
        }
    }

    ValueTask<object?> IEndpointFilter.InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next) =>
        InvokeCoreAsync(context, next, null);

    public ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next,
        Func<IResult, IResult> boundaryResult) => InvokeCoreAsync(context, next, boundaryResult);

    private async ValueTask<object?> InvokeCoreAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next,
        Func<IResult, IResult>? formatBusiness)
    {
        if (await CheckCoreAsync(context.HttpContext, encoded: false) is { } failure)
            return Format(failure);
        try
        {
            return await next(context);
        }
        catch (AuthInputException input) when (formatBusiness is null)
        {
            return input.BoundaryStatus is int status ? Results.StatusCode(status) : AuthProblems.InvalidInput();
        }
        catch (AntiforgeryValidationException)
        {
            return Format(Failure.InvalidCsrf);
        }
        catch (Exception exception) when (AuthStoreFailure.Is(exception))
        {
            return Format(ReportStoreFailure(exception));
        }

        IResult Format(Failure value) => formatBusiness is null
            ? Response(value, authResponse: true) : formatBusiness(Response(value, authResponse: false));
    }

    private Failure ReportStoreFailure(Exception exception)
    {
        logger.LogWarning("認証処理に失敗しました。エラー種類={ErrorType}", exception.GetType().Name);
        return Failure.StoreUnavailable;
    }

    private static IResult Response(Failure failure, bool authResponse)
    {
        var (status, detail) = failure == Failure.InvalidCsrf
            ? (400, "操作を確認できません。画面を更新してやり直してください。")
            : (503, "認証処理を利用できません。時間をおいてやり直してください。");
        return authResponse ? AuthProblems.Create(status, detail) : Results.Json(new { message = detail }, statusCode: status);
    }
}

internal static class AuthRequestEndpoints
{
    internal const string CookiePolicy = "BrowserSession";
    internal const string GlobalAdminPolicy = "BrowserGlobalAdmin";

    internal static CurrentSession GetCurrentSession(this HttpContext http) =>
        (CurrentSession)http.Items[typeof(CurrentSession)]!;

    internal static TBuilder AllowBrowser<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(new BrowserOnly()).AllowAnonymous();

    internal static TBuilder RequireBrowserSession<TBuilder>(this TBuilder builder, string policy = CookiePolicy)
        where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(new BrowserOnly()).RequireAuthorization(policy);

    internal static TBuilder AddAuthRequestFilter<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(typeof(AuthRequestFilter)).AddEndpointFilter<TBuilder, AuthRequestFilter>();
}

internal sealed class BrowserOnly;
