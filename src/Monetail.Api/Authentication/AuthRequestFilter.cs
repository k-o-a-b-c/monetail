using Microsoft.AspNetCore.Antiforgery;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Monetail.Api.Http;
using Monetail.Api.Persistence;

namespace Monetail.Api.Authentication;

/// <summary>認証と保護APIのCSRF・DB準備を確認し、秘密情報を含めない障害応答を返す。</summary>
public sealed class AuthRequestFilter(IAntiforgery csrf, ApiDbContext database, ILogger<AuthRequestFilter> logger,
    IOptions<AntiforgeryOptions> options, BusinessResponseFormat format) : IEndpointFilter
{
    /// <summary>共通HTTP境界の拒否が、認証・CSRF検証より先行しないようにする。</summary>
    internal async Task<IResult?> CheckAsync(HttpContext http, bool encoded)
    {
        if (http.Items.ContainsKey(typeof(AuthRequestFilter))) return null;
        try
        {
            var method = http.Request.Method;
            if ((SelfRegistrationEndpoints.IsEndpoint(http) || PasskeyEnrollmentEndpoints.IsEndpoint(http) ||
                http.User.Identity?.AuthenticationType != DesktopTokenHandler.SchemeName) &&
                !HttpMethods.IsGet(method) && !HttpMethods.IsHead(method) && !HttpMethods.IsOptions(method) && !HttpMethods.IsTrace(method))
            {
                // 圧縮対象外のフォーム本文からはトークンを読み取らない。
                var header = options.Value.HeaderName;
                if (encoded && http.Request.HasFormContentType &&
                    (header is null || string.IsNullOrEmpty(http.Request.Headers[header])))
                    return InvalidCsrf();
                await csrf.ValidateRequestAsync(http);
            }
            await DatabaseInitializer.EnsureReadyAsync(database, http.RequestAborted);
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
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        if (await CheckAsync(context.HttpContext, encoded: false) is { } failure) return format.BoundaryResult(failure);
        try
        {
            return await next(context);
        }
        catch (AntiforgeryValidationException)
        {
            return format.BoundaryResult(InvalidCsrf());
        }
        catch (Exception exception) when (exception is SqliteException or DbUpdateException or InvalidOperationException)
        {
            return format.BoundaryResult(StoreFailure(exception));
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
    internal static TBuilder AddAuthRequestFilter<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(typeof(AuthRequestFilter)).AddEndpointFilter<TBuilder, AuthRequestFilter>();
}
