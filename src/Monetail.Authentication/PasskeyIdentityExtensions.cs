using System.Runtime.ExceptionServices;
using Microsoft.AspNetCore.Identity;

namespace Monetail.Authentication;

/// <summary>Identityへのパスキー入力と、検証結果に包まれた保存先障害の扱いを共通化する。</summary>
internal static class PasskeyIdentityExtensions
{
    internal static Task<PasskeyCreationOptionsResult> MakeRegistrationOptionsAsync(
        this IPasskeyHandler<AuthUser> passkeys, string userId, string displayName, HttpContext http) =>
        passkeys.MakeCreationOptionsAsync(new PasskeyUserEntity
        {
            Id = userId, Name = displayName, DisplayName = displayName
        }, http);

    internal static async Task<PasskeyAttestationResult> VerifyRegistrationCredentialAsync(
        this IPasskeyHandler<AuthUser> passkeys, HttpContext http, string credentialJson, string? attestationState)
    {
        var result = await passkeys.PerformAttestationAsync(new PasskeyAttestationContext
        {
            HttpContext = http,
            CredentialJson = credentialJson,
            AttestationState = attestationState
        });
        RethrowServerFailure(passkeys, result.Failure);
        return result;
    }

    internal static async Task<PasskeyAssertionResult<AuthUser>> VerifyAssertionCredentialAsync(
        this IPasskeyHandler<AuthUser> passkeys, HttpContext http, string credentialJson, string assertionState)
    {
        var result = await passkeys.PerformAssertionAsync(new PasskeyAssertionContext
        {
            HttpContext = http,
            CredentialJson = credentialJson,
            AssertionState = assertionState
        });
        RethrowServerFailure(passkeys, result.Failure);
        return result;
    }

    private static void RethrowServerFailure(IPasskeyHandler<AuthUser> handler, PasskeyException? failure)
    {
        if (failure?.InnerException is not { } cause) return;
        // Identity 11の既定実装は、送出済みの検証例外をそのまま返し、予期しない例外だけを未送出の失敗に包む。
        // 通常の検証失敗にも内部例外がある。メッセージで判定せず、独自ハンドラーには既知の障害だけを適用する。
        if (cause is OperationCanceledException || AuthStoreFailure.IsDatabaseFailure(cause) ||
            handler is PasskeyHandler<AuthUser> && failure.StackTrace is null && cause.StackTrace is not null)
            ExceptionDispatchInfo.Throw(cause);
    }
}
