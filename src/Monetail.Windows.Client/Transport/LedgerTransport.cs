using Monetail.Domain.Ledgers;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Authentication;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Monetail.Windows.Client.Transport;

/// <summary>家計簿の表示に必要な、サーバーで検証された情報を保持する。</summary>
public sealed record LedgerInfo(Guid LedgerId, string Name, LedgerRole Role, string Revision, Guid? MyPersonId);

/// <summary>通信自体は成立した家計簿操作の拒否を表す。サーバー本文は表示しない。</summary>
public sealed class LedgerRequestException(HttpStatusCode statusCode) : DefiniteApiResponseException("家計簿の操作を完了できませんでした。")
{
    public HttpStatusCode StatusCode { get; } = statusCode;
}

public sealed partial class MonetailApiClient
{
    private static readonly JsonDocumentOptions LedgerJson = new() { AllowDuplicateProperties = false };

    public async Task<LedgerDestination> StartLedgersAsync(CancellationToken token = default)
    {
        var generation = Masters.Capture();
        var previous = await Session.ExecuteAuthenticatedAsync(OpenLastLedgerAsync, token);
        if (previous is not null)
        {
            Masters.Activate(generation, previous, token);
            return new(previous, []);
        }

        return new(null, await ListLedgersAsync(token));
    }

    public Task<LedgerInfo[]> ListLedgersAsync(CancellationToken token = default) =>
        Session.ExecuteAuthenticatedAsync(async (accessToken, cancellation) =>
        {
            var bytes = await SendAsync(HttpMethod.Get, "ledgers", accessToken, cancellation, ledgerNotFound: LedgerNotFound.Unexpected);
            try
            {
                using var document = JsonDocument.Parse(bytes, LedgerJson);
                if (document.RootElement.ValueKind != JsonValueKind.Array) throw new ApiConnectionException();
                var ledgers = document.RootElement.EnumerateArray().Select(ReadLedger).ToArray();
                if (ledgers.Select(row => row.LedgerId).Distinct().Count() != ledgers.Length) throw new ApiConnectionException();
                return ledgers;
            }
            catch (JsonException) { throw new ApiConnectionException(); }
        }, token);

    private async Task<LedgerInfo?> OpenLastLedgerAsync(string accessToken, CancellationToken token)
    {
        using var document = Parse(await SendAsync(HttpMethod.Post, "ledgers/open-last", accessToken, token, ledgerNotFound: LedgerNotFound.Unexpected), LedgerJson);
        if (!document.RootElement.TryGetProperty("ledger", out var ledger)) throw new ApiConnectionException();
        return ledger.ValueKind == JsonValueKind.Null ? null : ReadLedger(ledger);
    }

    public async Task<LedgerInfo> CreateLedgerAsync(LedgerCreationDraft draft, bool replay = false, CancellationToken token = default)
    {
        var generation = Masters.Capture();
        var ledger = await Session.ExecuteAuthenticatedAsync(async (accessToken, cancellation) =>
        {
            using var document = Parse(await SendAsync(HttpMethod.Post, "ledgers", accessToken, cancellation,
                JsonContent.Create(new { name = draft.Name }),
                failure: (status, _) => status is HttpStatusCode.BadRequest or HttpStatusCode.TooManyRequests
                    ? new LedgerRequestException(status) : new ApiConnectionException(),
                problemFailure: (status, _, _) => new LedgerRequestException(status), idempotencyKey: draft.RequestId,
                ledgerNotFound: replay ? LedgerNotFound.Accepted : LedgerNotFound.Unexpected), LedgerJson);
            return ReadLedger(document.RootElement);
        }, token);
        Masters.Activate(generation, ledger, token);
        return ledger;
    }

    public Task<LedgerInfo> GetLedgerAsync(Guid ledgerId, CancellationToken token = default) =>
        ConfirmLedgerAsync(Masters.Capture(), ledgerId, token);

    private async Task<LedgerInfo> ConfirmLedgerAsync(MasterCache.Generation generation, Guid ledgerId, CancellationToken token)
    {
        var result = await ReadLedgerPermissionAsync(generation, ledgerId, token);
        Masters.AcceptPermissionResult(result.Generation, ledgerId, token);
        if (result.Removal is { } removal)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(removal);
        return result.Ledger!;
    }

    private async Task<MasterCache.PermissionRead> ReadLedgerPermissionAsync(MasterCache.Generation generation,
        Guid ledgerId, CancellationToken token)
    {
        LedgerInfo ledger;
        try
        {
            ledger = await ReadLedgerAsync(HttpMethod.Get, $"ledgers/{ledgerId:N}", ledgerId, token, generation);
        }
        catch (LedgerRequestException error) when (error.StatusCode == HttpStatusCode.NotFound)
        {
            return new(Masters.ConfirmPermissions(generation, ledgerId, new(null, null), token), null, error);
        }
        return new(Masters.ConfirmPermissions(generation, ledgerId, new(ledger.Role, ledger.MyPersonId), token), ledger);
    }

    public async Task<LedgerInfo> OpenLedgerAsync(Guid ledgerId, CancellationToken token = default)
    {
        var generation = Masters.Capture();
        var ledger = await ReadLedgerAsync(HttpMethod.Post, $"ledgers/{ledgerId:N}/open", ledgerId, token);
        Masters.Activate(generation, ledger, token);
        return ledger;
    }

    private Task<LedgerInfo> ReadLedgerAsync(HttpMethod method, string path, Guid ledgerId, CancellationToken token,
        MasterCache.Generation? generation = null) =>
        Session.ExecuteAuthenticatedAsync(async (accessToken, cancellation) =>
        {
            if (generation is { } read)
                Masters.AcceptPermissionRead(read, ledgerId, cancellation);
            var bytes = await SendResponseAsync(method, path, accessToken, cancellation, ReadBoundedAsync,
                successStatus: HttpStatusCode.OK, ledgerNotFound: LedgerNotFound.Accepted);
            using var document = Parse(bytes, LedgerJson);
            var ledger = ReadLedger(document.RootElement);
            if (ledger.LedgerId != ledgerId)
                throw new ApiConnectionException();
            return ledger;
        }, token);

    private static LedgerInfo ReadLedger(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object ||
            !Guid.TryParse(String(json, "ledgerId"), out var id) || id == Guid.Empty ||
            String(json, "name") is not { Length: > 0 and <= 100 } name || string.IsNullOrWhiteSpace(name) ||
            !TryReadEnum<LedgerRole>(String(json, "role"), out var role) ||
            String(json, "revision") is not { } revision || !Guid.TryParse(revision, out var version) || version == Guid.Empty ||
            !json.TryGetProperty("myPersonId", out var person))
            throw new ApiConnectionException();

        Guid? myPersonId = null;
        if (person.ValueKind != JsonValueKind.Null)
        {
            if (person.ValueKind != JsonValueKind.String || !Guid.TryParse(person.GetString(), out var mapped) || mapped == Guid.Empty)
                throw new ApiConnectionException();
            myPersonId = mapped;
        }
        return new LedgerInfo(id, name, role, revision, myPersonId);
    }
}
