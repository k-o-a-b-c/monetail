using Monetail.Domain.Ledgers;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Authentication;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Monetail.Windows.Client.Transport;

/// <summary>家計簿の表示に必要な、サーバーで検証された情報を保持する。</summary>
public sealed record LedgerInfo(Guid LedgerId, string Name, LedgerRole Role, Guid Revision, Guid? MyPersonId);
public sealed record LedgerList(IReadOnlyList<LedgerInfo> Ledgers, Guid OrderRevision);

/// <summary>通信自体は成立した家計簿操作の拒否を表す。サーバー本文は表示しない。</summary>
public sealed class LedgerRequestException(HttpStatusCode statusCode, string? field = null) : DefiniteApiResponseException("家計簿の操作を完了できませんでした。")
{
    public HttpStatusCode StatusCode { get; } = statusCode;
    public string? Field { get; } = field;
}

/// <summary>本人の家計簿順序版が古い場合の最新全件を表す。</summary>
public sealed class LedgerOrderConflictException(LedgerList latest) : DefiniteApiResponseException("家計簿の並び順が更新されています。")
{
    public LedgerList Latest { get; } = latest;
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
            return new(previous, null);
        }

        return new(null, await ListLedgersAsync(token));
    }

    public Task<LedgerList> ListLedgersAsync(CancellationToken token = default) =>
        ReadMembershipListAsync(null, token);

    public Task<LedgerList> ReadAccountOrderRecoveryAsync(Guid? openedLedgerId, CancellationToken token = default) =>
        ReadMembershipListAsync(openedLedgerId, token);

    private Task<LedgerList> ReadMembershipListAsync(Guid? recoveringLedger, CancellationToken token) =>
        ExecuteMembershipListAsync(async (access, ct) =>
        {
            var bytes = await SendAsync(HttpMethod.Get, "ledgers", access, ct, acceptsNotFound: false, acceptsZstd: true,
                successStatus: HttpStatusCode.OK, validateSuccess: response => RequireJsonContent(response.Content));
            return ReadLedgerList(bytes);
        }, token, recoveringLedger: recoveringLedger);

    // 全件を伴う操作だけで共用する。操作固有の応答検証と認証の再照合が終わるまで権限に触れない。
    private async Task<LedgerList> ExecuteMembershipListAsync(Func<string, CancellationToken, Task<LedgerList>> operation,
        CancellationToken token, Guid? recoveringLedger = null, Guid? renameTarget = null)
    {
        var read = Masters.CaptureMembershipList(out var active);
        var opened = recoveringLedger ?? active;
        LedgerList latest;
        try
        {
            latest = await Session.ExecuteAuthenticatedAsync((access, ct) =>
            {
                Masters.CheckMembershipRead(read, opened, ct);
                return operation(access, ct);
            }, token);
        }
        catch (LedgerOrderConflictException conflict)
        {
            Masters.ApplyMembershipList(read, opened, conflict.Latest, token);
            throw;
        }
        catch (LedgerRequestException error) when (renameTarget is Guid target &&
            error.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
        {
            Masters.CheckMembershipRead(read, opened, token);
            // 対象が開いている家計簿に一致するときだけ未確認に戻す。不在の確定は個別GETに任せる。
            Masters.InvalidateOnMismatch(read, target, token, invalidateAdminAccess: true);
            Masters.CheckMembershipRead(read, opened, token);
            throw;
        }
        catch (LedgerRenameConflictException)
        {
            Masters.CheckMembershipRead(read, opened, token);
            throw;
        }
        Masters.ApplyMembershipList(read, opened, latest, token);
        return latest;
    }

    public Task<LedgerList> SaveLedgerOrderAsync(Guid revision, IReadOnlyList<Guid> ledgerIds, CancellationToken token = default)
    {
        var ids = ledgerIds.ToArray();
        var payload = JsonSerializer.SerializeToUtf8Bytes(new { revision, ledgerIds = ids });
        if (payload.Length > 65_536)
            throw new LedgerRequestException(HttpStatusCode.RequestEntityTooLarge);

        return ExecuteMembershipListAsync(async (access, ct) =>
        {
            using var body = new ByteArrayContent(payload);
            body.Headers.ContentType = new("application/json") { CharSet = "utf-8" };
            var bytes = await SendResponseAsync(HttpMethod.Put, "ledgers/order", access, ct, ReadBusinessResponseAsync, body,
                successStatus: HttpStatusCode.OK, validateSuccess: response => RequireJsonContent(response.Content),
                readFailure: (response, cancellation) => ReadLedgerFailureAsync(response, HttpMethod.Put, cancellation, latest =>
                {
                    var list = ReadLedgerList(latest);
                    return list.OrderRevision != revision ? new LedgerOrderConflictException(list) : new ApiConnectionException();
                }),
                acceptsZstd: true);
            var result = ReadLedgerList(bytes);
            if (!ids.SequenceEqual(result.Ledgers.Select(row => row.LedgerId)))
                throw new ApiConnectionException();
            return result;
        }, token);
    }

    private static async Task<Exception> ReadLedgerFailureAsync(HttpResponseMessage response, HttpMethod method, CancellationToken token,
        Func<JsonElement, Exception>? ledgerOrderConflict = null)
    {
        var bytes = await ReadBusinessResponseAsync(response.Content, token);
        var status = response.StatusCode;
        var problem = ReadBusinessProblem(status, bytes, response.Content.Headers, method, acceptsNotFound: method != HttpMethod.Put,
            acceptsForbidden: method == HttpMethod.Patch, strictLedger: true, acceptsRevisionConflict: method == HttpMethod.Patch, ledgerOrderConflict: ledgerOrderConflict);
        if (problem?.Code == "revision_conflict") return new LedgerRenameConflictException();
        if (problem?.Code is "invalid_input" or "store_unavailable" or "forbidden" or "not_found" ||
            problem is null && status is HttpStatusCode.Forbidden or HttpStatusCode.RequestEntityTooLarge or
                HttpStatusCode.UnsupportedMediaType or HttpStatusCode.TooManyRequests)
            return new LedgerRequestException(status, problem?.Field);
        return new ApiConnectionException();
    }

    private async Task<LedgerInfo?> OpenLastLedgerAsync(string accessToken, CancellationToken token)
    {
        using var document = Parse(await SendAsync(HttpMethod.Post, "ledgers/open-last", accessToken, token, acceptsNotFound: false), LedgerJson);
        if (!document.RootElement.TryGetProperty("ledger", out var ledger)) throw new ApiConnectionException();
        return ledger.ValueKind == JsonValueKind.Null ? null : ReadLedger(ledger);
    }

    public Task<LedgerList> CreateLedgerAsync(LedgerCreationDraft draft, bool replay = false, CancellationToken token = default) =>
        ExecuteMembershipListAsync(async (accessToken, cancellation) =>
        {
            Guid? createdId = null;
            var bytes = await SendAsync(HttpMethod.Post, "ledgers", accessToken, cancellation,
                JsonContent.Create(new { name = draft.Name }),
                validateSuccess: response =>
                {
                    RequireJsonContent(response.Content);
                    if (response.StatusCode == HttpStatusCode.Created)
                        createdId = ReadCreatedLedgerId(response);
                    else if (response.StatusCode != HttpStatusCode.OK)
                        throw new ApiConnectionException();
                },
                idempotencyKey: draft.RequestId,
                acceptsNotFound: replay,
                acceptsZstd: true);
            var list = ReadLedgerList(bytes);
            if (list.Ledgers.Count == 0 || createdId is Guid id && !list.Ledgers.Any(row => row.LedgerId == id))
                throw new ApiConnectionException();
            return list;
        }, token);

    private Guid ReadCreatedLedgerId(HttpResponseMessage response)
    {
        const string prefix = "/ledgers/";
        var path = ReadCreatedResourcePath(response);
        if (!path.StartsWith(prefix, StringComparison.Ordinal) || path.Length != prefix.Length + 36 ||
            !Guid.TryParseExact(path.AsSpan(prefix.Length), "D", out var id) || id == Guid.Empty)
            throw new ApiConnectionException();
        return id;
    }

    private static LedgerList ReadLedgerList(byte[] bytes) => ReadLedgerJson(bytes, ReadLedgerList);

    private static T ReadLedgerJson<T>(byte[] bytes, Func<JsonElement, T> read)
    {
        try
        {
            using var document = Parse(bytes, LedgerJson);
            var root = document.RootElement;
            ValidateStrings(root);
            return read(root);
        }
        catch (InvalidOperationException)
        {
            // 遅延デコードで判明する不正なUTF-8・サロゲートも応答異常として扱う。
            throw new ApiConnectionException();
        }
    }

    private static LedgerList ReadLedgerList(JsonElement root)
    {
        if (!root.TryGetProperty("ledgers", out var items) || items.ValueKind != JsonValueKind.Array)
            throw new ApiConnectionException();
        var revision = ReadUuidProperty(root, "orderRevision");
        var ledgers = items.EnumerateArray().Select(ReadLedger).ToArray();
        if (ledgers.Select(row => row.LedgerId).Distinct().Count() != ledgers.Length)
            throw new ApiConnectionException();
        return new(ledgers, revision);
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
            ledger = await ReadLedgerTargetAsync(generation, ledgerId, token);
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
        var ledger = await Session.ExecuteAuthenticatedAsync(async (access, ct) =>
        {
            var bytes = await SendResponseAsync(HttpMethod.Post, $"ledgers/{ledgerId:D}/open", access, ct, ReadBoundedAsync,
                successStatus: HttpStatusCode.OK);
            using var document = Parse(bytes, LedgerJson);
            var row = ReadLedger(document.RootElement);
            return row.LedgerId == ledgerId ? row : throw new ApiConnectionException();
        }, token);
        Masters.Activate(generation, ledger, token);
        return ledger;
    }

    // 操作対象の確認は開くPOSTと異なり、選択を保存せず、厳密に検証した同じGET結果だけを使う。
    private async Task<LedgerInfo> ReadLedgerTargetAsync(MasterCache.Generation generation, Guid ledgerId, CancellationToken token)
    {
        try
        {
            var ledger = await Session.ExecuteAuthenticatedAsync(async (access, ct) =>
            {
                Masters.AcceptPermissionRead(generation, ledgerId, ct);
                var bytes = await SendResponseAsync(HttpMethod.Get, $"ledgers/{ledgerId:D}", access, ct, ReadBusinessResponseAsync,
                    successStatus: HttpStatusCode.OK, validateSuccess: response => RequireJsonContent(response.Content),
                    readFailure: (response, cancel) => ReadLedgerFailureAsync(response, HttpMethod.Get, cancel), acceptsZstd: true);
                var row = ReadLedgerJson(bytes, ReadLedger);
                return row.LedgerId == ledgerId ? row : throw new ApiConnectionException();
            }, token);
            Masters.AcceptPermissionRead(generation, ledgerId, token);
            return ledger;
        }
        catch (LedgerRequestException)
        {
            Masters.AcceptPermissionRead(generation, ledgerId, token);
            throw;
        }
    }

    private static LedgerInfo ReadLedger(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object ||
            String(json, "name") is not { Length: > 0 and <= 100 } name || string.IsNullOrWhiteSpace(name) ||
            !TryReadEnum<LedgerRole>(String(json, "role"), out var role) ||
            !json.TryGetProperty("myPersonId", out var person))
            throw new ApiConnectionException();

        return new LedgerInfo(ReadUuidProperty(json, "ledgerId"), name, role, ReadUuidProperty(json, "revision"),
            person.ValueKind == JsonValueKind.Null ? null : ReadUuid(person));
    }
}
