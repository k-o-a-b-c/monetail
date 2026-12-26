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
    public Task<LedgerList> RenameLedgerAsync(LedgerInfo target, string name, CancellationToken token = default)
    {
        var normalized = LedgerCreationDraft.ValidateName(name);
        var revision = target.Revision;
        var ledgerId = target.LedgerId;
        return ExecuteMembershipListAsync(async (access, ct) =>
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
            var renamed = list.Ledgers.FirstOrDefault(row => row.LedgerId == ledgerId);
            if (renamed is not { Role: LedgerRole.Admin } || renamed.Name != normalized ||
                (renamed.Revision != revision) != (normalized != target.Name))
                throw new ApiConnectionException();
            return list;
        }, token, renameTarget: ledgerId);
    }

    // 開いている家計簿だけは通常の権限確認を使う。別の対象の個別GETで選択や権限を入れ替えない。
    public Task<LedgerInfo> ReadLedgerRenameTargetAsync(Guid targetLedgerId, Guid? openedLedgerId, CancellationToken token = default) =>
        targetLedgerId == openedLedgerId
            ? GetLedgerAsync(targetLedgerId, token)
            : ReadLedgerTargetAsync(Masters.Capture(), targetLedgerId, token);
}
