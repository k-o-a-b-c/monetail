using Microsoft.AspNetCore.Identity;

namespace Monetail.Authentication;

/// <summary>パスキー登録でIdentityに渡すデータの組み立てだけを共通化する。</summary>
internal static class PasskeyRegistrationExtensions
{
    internal static Task<PasskeyCreationOptionsResult> MakeRegistrationOptionsAsync(
        this IPasskeyHandler<AuthUser> passkeys, string userId, string displayName, HttpContext http) =>
        passkeys.MakeCreationOptionsAsync(new PasskeyUserEntity
        {
            Id = userId, Name = displayName, DisplayName = displayName
        }, http);

    internal static Task<PasskeyAttestationResult> VerifyRegistrationCredentialAsync(
        this IPasskeyHandler<AuthUser> passkeys, HttpContext http, string credentialJson, string? attestationState) =>
        passkeys.PerformAttestationAsync(new PasskeyAttestationContext
        {
            HttpContext = http, CredentialJson = credentialJson, AttestationState = attestationState
        });
}
