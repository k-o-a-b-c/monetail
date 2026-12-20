using Monetail.Domain.Ledgers;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Records;

namespace Monetail.Windows.Presentation.Tests;

internal static class TransferPermissionFixture
{
    private static readonly HttpClient Http = new();
    private static readonly ApiEndpoint Endpoint = ApiEndpoint.Parse("https://synthetic.example");

    public static RecordEditorContext Create(Guid owner)
    {
        var session = new ClientSession(new AuthenticationApiClient(Endpoint, Http, "monetail-windows"), Endpoint, new Store());
        var api = new MonetailApiClient(session, Http);
        var ledger = Guid.NewGuid();
        api.Masters.ConfirmPermissions(api.Masters.Capture(), ledger, new(LedgerRole.Admin, owner), default);
        return new(api, ledger, Guid.NewGuid(), Endpoint.Value, default);
    }

    private sealed class Store : ITokenStore
    {
        public TokenSet? Load(ApiEndpoint endpoint) => null;
        public void Save(ApiEndpoint endpoint, TokenSet tokens) => throw new InvalidOperationException();
        public void Clear() => throw new InvalidOperationException();
    }
}
