namespace Monetail.Authentication;

/// <summary>現在の要求で認証済みの利用者を表す。</summary>
public sealed class CurrentSession
{
    internal CurrentSession(AuthSession session, string displayName)
    {
        Session = session;
        DisplayName = displayName;
    }

    internal AuthSession Session { get; }

    public string AuthUserId => Session.AuthUserId;
    public string DisplayName { get; }
}
