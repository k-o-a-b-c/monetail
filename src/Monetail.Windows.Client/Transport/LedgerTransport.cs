using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Authentication;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Monetail.Windows.Client.Transport;

/// <summary>家計簿の表示に必要な、サーバーで検証された情報を保持する。</summary>
public sealed record LedgerInfo(Guid LedgerId, string Name, string Role, string Revision);

/// <summary>通信自体は成立した家計簿操作の拒否を表す。サーバー本文は表示しない。</summary>
public sealed class LedgerRequestException(HttpStatusCode statusCode) : DefiniteApiResponseException("家計簿の操作を完了できませんでした。")
{
    public HttpStatusCode StatusCode { get; } = statusCode;
}

public sealed partial class MonetailApiClient
{
    public async Task<LedgerDestination> StartLedgersAsync(CancellationToken token = default)
    {
        var previous = await Session.ExecuteAuthenticatedAsync(OpenLastLedgerAsync, token);
        if (previous is not null)
            return new(previous, []);

        return new(null, await ListLedgersAsync(token));
    }

    public Task<LedgerInfo[]> ListLedgersAsync(CancellationToken token = default) =>
        Session.ExecuteAuthenticatedAsync(async (accessToken, cancellation) =>
        {
            var bytes = await SendAsync(HttpMethod.Get, "ledgers", accessToken, cancellation);
            try
            {
                using var document = JsonDocument.Parse(bytes);
                if (document.RootElement.ValueKind != JsonValueKind.Array) throw new ApiConnectionException();
                var ledgers = document.RootElement.EnumerateArray().Select(ReadLedger).ToArray();
                if (ledgers.Select(row => row.LedgerId).Distinct().Count() != ledgers.Length) throw new ApiConnectionException();
                return ledgers;
            }
            catch (JsonException) { throw new ApiConnectionException(); }
        }, token);

    private async Task<LedgerInfo?> OpenLastLedgerAsync(string accessToken, CancellationToken token)
    {
        using var document = Parse(await SendAsync(HttpMethod.Post, "ledgers/open-last", accessToken, token));
        if (!document.RootElement.TryGetProperty("ledger", out var ledger)) throw new ApiConnectionException();
        return ledger.ValueKind == JsonValueKind.Null ? null : ReadLedger(ledger);
    }

    public Task<LedgerInfo> CreateLedgerAsync(LedgerCreationDraft draft, CancellationToken token = default) =>
        Session.ExecuteAuthenticatedAsync(async (accessToken, cancellation) =>
        {
            using var document = Parse(await SendAsync(HttpMethod.Post, "ledgers", accessToken, cancellation,
                JsonContent.Create(new { name = draft.Name, requestId = draft.RequestId })));
            return ReadLedger(document.RootElement);
        }, token);

    public Task<LedgerInfo> OpenLedgerAsync(Guid ledgerId, CancellationToken token = default) =>
        Session.ExecuteAuthenticatedAsync(async (accessToken, cancellation) =>
        {
            using var document = Parse(await SendAsync(HttpMethod.Post, $"ledgers/{ledgerId:N}/open", accessToken, cancellation));
            var ledger = ReadLedger(document.RootElement);
            if (ledger.LedgerId != ledgerId) throw new ApiConnectionException();
            return ledger;
        }, token);

    private static LedgerInfo ReadLedger(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object ||
            !Guid.TryParse(String(json, "ledgerId"), out var id) || id == Guid.Empty ||
            String(json, "name") is not { Length: > 0 and <= 100 } name || string.IsNullOrWhiteSpace(name) ||
            String(json, "role") is not ("Viewer" or "Editor" or "Admin") ||
            !Guid.TryParse(String(json, "revision"), out _)) throw new ApiConnectionException();
        return new LedgerInfo(id, name, String(json, "role")!, String(json, "revision")!);
    }
}
