using System.Net;
using System.Net.Http.Json;
using Monetail.Domain.Ledgers;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Ledgers;

namespace Monetail.Windows.Client.Transport;

/// <summary>家計簿名の行版競合で返された、編集対象自身の最新情報。</summary>
public sealed class LedgerRenameConflictException(LedgerInfo latest) : DefiniteApiResponseException("家計簿が更新されています。")
{
    public LedgerInfo Latest { get; } = latest;
}

public sealed partial class MonetailApiClient
{
    public Task<LedgerList> RenameLedgerAsync(Guid ledgerId, Guid revision, string name, CancellationToken token = default)
    {
        var normalized = LedgerCreationDraft.ValidateName(name);
        return ExecuteLedgerTargetAsync(Masters.Capture(), ledgerId, async (access, ct) =>
        {
            using var body = JsonContent.Create(new { revision, name = normalized });
            var bytes = await SendResponseAsync(HttpMethod.Patch, $"ledgers/{ledgerId:D}", access, ct, ReadBusinessResponseAsync, body,
                successStatus: HttpStatusCode.OK, validateSuccess: response => RequireJsonContent(response.Content),
                readFailure: (response, cancel) => ReadLedgerFailureAsync(response, HttpMethod.Patch, cancel, latest =>
                {
                    var row = ReadLedger(latest);
                    return row.LedgerId == ledgerId && row.Revision != revision && row.Role == LedgerRole.Admin
                        ? new LedgerRenameConflictException(row) : new ApiConnectionException();
                }), acceptsZstd: true);
            var list = ReadLedgerList(bytes);
            if (!list.Ledgers.Any(row => row.LedgerId == ledgerId && row.Name == normalized && row.Role == LedgerRole.Admin))
                throw new ApiConnectionException();
            return list;
        }, token);
    }

    public async Task<LedgerInfo> ReadLedgerRenameTargetAsync(Guid targetLedgerId, Guid? openedLedgerId, CancellationToken token = default)
    {
        var generation = Masters.Capture();
        LedgerInfo ledger;
        try
        {
            ledger = await ExecuteLedgerTargetAsync(generation, targetLedgerId, async (access, ct) =>
            {
                var bytes = await SendResponseAsync(HttpMethod.Get, $"ledgers/{targetLedgerId:D}", access, ct, ReadBusinessResponseAsync,
                    successStatus: HttpStatusCode.OK, validateSuccess: response => RequireJsonContent(response.Content),
                    readFailure: (response, cancel) => ReadLedgerFailureAsync(response, HttpMethod.Get, cancel), acceptsZstd: true);
                var row = ReadLedgerJson(bytes, ReadLedger);
                return row.LedgerId == targetLedgerId ? row : throw new ApiConnectionException();
            }, token);
        }
        catch (LedgerRequestException error) when (error.StatusCode == HttpStatusCode.NotFound && targetLedgerId == openedLedgerId)
        {
            Confirm(new(null, null));
            throw;
        }

        if (targetLedgerId == openedLedgerId)
            Confirm(new(ledger.Role, ledger.MyPersonId));
        return ledger;

        // 別の家計簿の名前編集で、現在開いている家計簿を切り替えたり権限を消したりしない。
        void Confirm(PeoplePermissions permissions)
        {
            var confirmed = Masters.ConfirmPermissions(generation, targetLedgerId, permissions, token);
            Masters.AcceptPermissionResult(confirmed, targetLedgerId, token);
        }
    }

    private async Task<T> ExecuteLedgerTargetAsync<T>(MasterCache.Generation generation, Guid target,
        Func<string, CancellationToken, Task<T>> send, CancellationToken token)
    {
        try
        {
            var value = await Session.ExecuteAuthenticatedAsync((access, ct) =>
            {
                Masters.AcceptPermissionRead(generation, target, ct);
                return send(access, ct);
            }, token);
            Masters.AcceptPermissionRead(generation, target, token);
            return value;
        }
        catch (DefiniteApiResponseException error) when (error is LedgerRequestException or LedgerRenameConflictException)
        {
            Masters.AcceptPermissionRead(generation, target, token);
            throw;
        }
    }
}
