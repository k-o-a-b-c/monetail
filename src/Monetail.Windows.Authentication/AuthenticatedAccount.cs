namespace Monetail.Windows.Authentication;

public sealed record AuthenticatedAccount(Guid AuthUserId, string DisplayName,
    DateTimeOffset ExpiresAtUtc, DateTimeOffset VerifiedAtUtc);
