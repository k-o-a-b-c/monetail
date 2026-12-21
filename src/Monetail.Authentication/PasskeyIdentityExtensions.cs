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
        RethrowServerFailure(result.Failure);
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
        RethrowServerFailure(result.Failure);
        return result;
    }

    private static void RethrowServerFailure(PasskeyException? failure)
    {
        if (failure?.InnerException is not { } cause) return;
        // 標準の検証失敗にも内部例外がある。発生源が明らかな保存障害と取消だけを復元する。
        if (cause is OperationCanceledException or AuthUserStore.StoredPasskeyFailure ||
            AuthStoreFailure.IsDatabaseFailure(cause))
            ExceptionDispatchInfo.Throw(cause);
    }
}
