namespace Monetail.Api.Pages;

internal static class LedgerInvitationPage
{
    internal static void MapLedgerInvitationPage(this WebApplication app)
    {
        app.MapGet("/ledger-invitation", () => Results.Content(Read("LedgerInvitation.html"), "text/html; charset=utf-8")).AllowAnonymous();
        app.MapGet("/ledger-invitation.js", () => Results.Content(Read("LedgerInvitation.js"), "text/javascript; charset=utf-8")).AllowAnonymous();
    }

    private static string Read(string file)
    {
        using var stream = typeof(LedgerInvitationPage).Assembly.GetManifestResourceStream("Monetail.Api.Pages." + file)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
