using Monetail.Api.Features.Monetail.Ledgers;

namespace Monetail.Api.Features.Monetail.Transfers;

internal sealed record TransferUpdateInput(TransferCreateInput Values, Guid Revision)
{
    internal static readonly string[] Fields = [.. TransferCreateInput.Fields, "revision"];
    internal static TransferUpdateInput Decode(LedgerPayload input, BusinessRequestId requestKey)
    {
        var revision = TransferCreateInput.V4Uuid(input, "revision");
        return new(TransferCreateInput.Decode(input, requestKey), revision);
    }
}
