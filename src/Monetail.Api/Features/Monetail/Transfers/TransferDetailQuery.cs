using Microsoft.EntityFrameworkCore;
using Monetail.Api.Persistence;

namespace Monetail.Api.Features.Monetail.Transfers;

internal static class TransferDetailQuery
{
    internal static async Task<TransferInfo?> FindAsync(ApiDbContext context, Guid ledgerId, Guid transferId, CancellationToken token)
    {
        var row = await context.Set<LedgerTransfer>().AsNoTracking()
            .SingleOrDefaultAsync(row => row.LedgerId == ledgerId && row.Id == transferId, token);
        return row is null ? null : TransferInfo.From(row);
    }
}
