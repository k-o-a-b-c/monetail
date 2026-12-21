using Microsoft.AspNetCore.Antiforgery;

namespace Monetail.Authentication;

/// <summary>認証と保護APIのCSRFを確認し、秘密情報を含めない障害応答を返す。</summary>
internal sealed class AuthRequestFilter(IAntiforgery csrf, ILogger<AuthRequestFilter> logger,
    AuthApplication application) : IEndpointFilter
{
    /// <summary>業務HTTP境界が本文等を拒否する前に認証・CSRFを確認する。</summary>
    internal async Task<IResult?> CheckHostAsync(HttpContext http) =>
        await CheckCoreAsync(http) is { } failure ? Response(failure, authResponse: false) : null;

    internal async Task<IResult?> CheckAuthAsync(HttpContext http) =>
        await CheckCoreAsync(http) is { } failure ? Response(failure, authResponse: true) : null;

    private async Task<int?> CheckCoreAsync(HttpContext http)
    {
        if (http.Items.ContainsKey(typeof(AuthRequestFilter))) return null;
        try
        {
            var method = http.Request.Method;
            if (!application.IsAuthenticatedBearer(http) &&
                AuthHttpBoundary.IsWriteMethod(method))
            {
                await csrf.ValidateRequestAsync(http);
            }
            http.Items[typeof(AuthRequestFilter)] = true;
            return null;
        }
        catch (AntiforgeryValidationException)
        {
            return StatusCodes.Status400BadRequest;
        }
        catch (Exception exception) when (AuthStoreFailure.CanHandle(exception))
        {
            return ReportFailure(exception, AuthStoreFailure.StatusCode(exception));
        }
    }

    ValueTask<object?> IEndpointFilter.InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next) =>
        InvokeCoreAsync(context, next, null);

    internal ValueTask<object?> InvokeForHostAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next,
        Func<HttpContext, IResult, IResult> formatFailure) => InvokeCoreAsync(context, next, formatFailure);

    private async ValueTask<object?> InvokeCoreAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next,
        Func<HttpContext, IResult, IResult>? formatBusiness)
    {
        if (await CheckCoreAsync(context.HttpContext) is { } failure)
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
            return Format(StatusCodes.Status400BadRequest);
        }
        catch (Exception exception) when (formatBusiness is null && AuthStoreFailure.CanHandle(exception))
        {
            if (context.HttpContext.Response.HasStarted) throw;
            return Format(ReportFailure(exception, AuthStoreFailure.StatusCode(exception)));
        }
        catch (Exception exception) when (formatBusiness is not null &&
            (AuthStoreFailure.IsDatabaseFailure(exception) || exception is InvalidOperationException))
        {
            // ホストの業務処理は従来の保存先障害の契約を維持する。
            return Format(ReportFailure(exception, StatusCodes.Status503ServiceUnavailable));
        }

        IResult Format(int value) => formatBusiness is null
            ? Response(value, authResponse: true) : formatBusiness(context.HttpContext, Response(value, authResponse: false));
    }

    private int ReportFailure(Exception exception, int status)
    {
        logger.LogWarning("認証処理に失敗しました。状態={Status} エラー種類={ErrorType}", status, exception.GetType().Name);
        return status;
    }

    private static IResult Response(int status, bool authResponse)
    {
        var detail = status switch
        {
            StatusCodes.Status400BadRequest => "操作を確認できません。画面を更新してやり直してください。",
            StatusCodes.Status503ServiceUnavailable => "認証処理を利用できません。時間をおいてやり直してください。",
            _ => "認証処理を完了できませんでした。"
        };
        if (authResponse) return AuthProblems.Create(status, detail);
        if (status == StatusCodes.Status500InternalServerError) return Results.StatusCode(status);
        return Results.Json(new { message = detail }, statusCode: status);
    }
}

internal static class AuthRequestEndpoints
{
    internal const string CookiePolicy = "BrowserSession";
    internal const string GlobalAdminPolicy = "BrowserGlobalAdmin";

    internal static TBuilder AllowBrowser<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(new BrowserOnly()).AllowAnonymous();

    internal static TBuilder RequireBrowserSession<TBuilder>(this TBuilder builder, string policy = CookiePolicy)
        where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(new BrowserOnly()).RequireAuthorization(policy);

    internal static TBuilder AddAuthRequestFilter<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(typeof(AuthRequestFilter)).AddEndpointFilter<TBuilder, AuthRequestFilter>();
}

internal sealed class BrowserOnly;
