using Monetail.Authentication;
using Monetail.Api.Features.Monetail.Transfers;

namespace Monetail.Api.Features.Monetail.Ledgers;

public sealed partial class LedgerManagementService
{
    public Task<object> GetTransferAsync(Guid ledger, Guid id, CurrentSession actor, CancellationToken token) =>
        InLedgerAsync(ledger, actor, _ => true, async _ =>
            await TransferDetailQuery.FindAsync(context, ledger, id, token) ?? throw Missing(), token);
}
