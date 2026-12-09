using Microsoft.AspNetCore.Antiforgery;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Monetail.Authentication;

/// <summary>認証と保護APIのCSRFを確認し、秘密情報を含めない障害応答を返す。</summary>
public sealed class AuthRequestFilter(IAntiforgery csrf, ILogger<AuthRequestFilter> logger,
    IOptions<AntiforgeryOptions> options, AuthApplication application) : IEndpointFilter
{
    /// <summary>共通HTTP境界の拒否が、認証・CSRF検証より先行しないようにする。</summary>
    public async Task<IResult?> CheckAsync(HttpContext http, bool encoded)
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
                    return InvalidCsrf();
                await csrf.ValidateRequestAsync(http);
            }
            http.Items[typeof(AuthRequestFilter)] = true;
            return null;
        }
        catch (AntiforgeryValidationException)
        {
            return InvalidCsrf();
        }
        catch (Exception exception) when (exception is SqliteException or DbUpdateException or InvalidOperationException)
        {
            return StoreFailure(exception);
        }
    }

    /// <summary>CSRFを確認して処理を呼び出し、認証ストア障害時は拒否する。</summary>
    ValueTask<object?> IEndpointFilter.InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next) =>
        InvokeAuthAsync(context, next);

    private async ValueTask<object?> InvokeAuthAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        try
        {
            return await InvokeAsync(context, next, AsAuthProblem);
        }
        catch (AuthInputException failure)
        {
            return failure.Boundary ? Results.StatusCode(failure.Status) : AuthProblems.InvalidInput();
        }
    }

    internal static IResult AsAuthProblem(IResult result) => result is IStatusCodeHttpResult { StatusCode: int status }
        ? status switch
        {
            400 => AuthProblems.Create(400, "操作を確認できません。画面を更新してやり直してください。"),
            503 => AuthProblems.Create(503, "認証処理を利用できません。時間をおいてやり直してください。"),
            _ => result
        } : result;

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next,
        Func<IResult, IResult> boundaryResult)
    {
        if (await CheckAsync(context.HttpContext, encoded: false) is { } failure) return boundaryResult(failure);
        try
        {
            return await next(context);
        }
        catch (AntiforgeryValidationException)
        {
            return boundaryResult(InvalidCsrf());
        }
        catch (Exception exception) when (exception is SqliteException or DbUpdateException or InvalidOperationException)
        {
            return boundaryResult(StoreFailure(exception));
        }
    }

    private static IResult InvalidCsrf() =>
        Results.BadRequest(new { message = "操作を確認できません。画面を更新してやり直してください。" });

    private IResult StoreFailure(Exception exception)
    {
        logger.LogWarning("認証処理に失敗しました。エラー種類={ErrorType}", exception.GetType().Name);
        return Results.Json(new { message = "認証処理を利用できません。時間をおいてやり直してください。" }, statusCode: 503);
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
