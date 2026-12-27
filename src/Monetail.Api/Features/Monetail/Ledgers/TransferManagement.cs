using Monetail.Authentication;
using Monetail.Api.Features.Monetail.Transfers;

namespace Monetail.Api.Features.Monetail.Ledgers;

public sealed partial class LedgerManagementService
{
    public Task<object> GetTransferAsync(Guid ledger, Guid id, IQueryCollection query, CurrentSession actor, CancellationToken token) =>
        ReadInLedgerAsync(ledger, actor, _ => true, async _ =>
        {
            LedgerPayload.RequireEmptyQuery(query);
            return await TransferDetailQuery.FindAsync(context, ledger, id, token) ?? throw Missing();
        }, token);
}
