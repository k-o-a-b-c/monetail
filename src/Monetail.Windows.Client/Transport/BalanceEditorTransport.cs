using System.Globalization;
using System.Net;
using Monetail.Domain.Balances;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Ledgers;

namespace Monetail.Windows.Client.Transport;

public sealed record BalanceEstimateInfo(Guid PaymentMethodId, BalanceEstimateStatus Status, long? Amount);
internal sealed record BalanceEstimatesPayload(DateOnly Date, BalanceEstimateRowPayload[] Estimates);
internal sealed record BalanceEstimateRowPayload(Guid PaymentMethodId, string Status, long? Amount);

public enum BalanceWriteFailureKind { Connection, Timeout, InvalidResponse }
public sealed class BalanceWriteUncertainException(BalanceWriteFailureKind kind) : Exception("保存結果を確認できませんでした。")
{
    public BalanceWriteFailureKind Kind { get; } = kind;
}

public sealed partial class MonetailApiClient
{
    public Task<BalanceInfo[]> GetBalancesByDateAsync(Guid ledgerId, DateOnly date, CancellationToken token = default) =>
        GetBalancePayloadAsync(ledgerId, $"balances?date={date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}", bytes =>
        {
            var page = RecordPayloadJson.Read<BalanceListInfo>(bytes);
            var ids = new HashSet<Guid>();
            var methods = new HashSet<Guid>();
            if (page.NextCursor is not null || page.Balances is null || page.Balances.Any(row => row is null ||
                row.Date != date || row.Balance is null && row.ValuationAmount is null ||
                !ids.Add(row.BalanceId) || !methods.Add(row.PaymentMethodId)))
                throw new ApiConnectionException();
            return page.Balances;
        }, ResponseSizeFailure.FixedResponse, false, token);

    public Task<BalanceEstimateInfo[]> GetBalanceEstimatesAsync(Guid ledgerId, DateOnly date, CancellationToken token = default) =>
        GetBalancePayloadAsync(ledgerId, $"balances/estimates?date={date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}", bytes =>
        {
            var result = RecordPayloadJson.Read<BalanceEstimatesPayload>(bytes);
            if (result.Date != date || result.Estimates is null) throw new ApiConnectionException();
            var methods = new HashSet<Guid>();
            return result.Estimates.Select(row =>
            {
                if (row is null || !methods.Add(row.PaymentMethodId)) throw new ApiConnectionException();
                var status = row.Status switch
                {
                    "calculated" when row.Amount.HasValue => BalanceEstimateStatus.Calculated,
                    "no_data" when !row.Amount.HasValue => BalanceEstimateStatus.NoData,
                    "overflow" when !row.Amount.HasValue => BalanceEstimateStatus.Overflow,
                    _ => throw new ApiConnectionException()
                };
                return new BalanceEstimateInfo(row.PaymentMethodId, status, row.Amount);
            }).ToArray();
        }, ResponseSizeFailure.FixedResponse, false, token);

    public Task WriteBalancesAsync(BalanceWriteRequest request, CancellationToken token = default, Action<HttpStatusCode>? onDenial = null)
    {
        CheckRequestSize(request.Body, static () => new BalanceRequestException(HttpStatusCode.RequestEntityTooLarge, null));
        return ExecuteMasterAsync(request.LedgerId, async (access, ct) =>
        {
            try
            {
                return await SendResponseAsync(HttpMethod.Patch, $"ledgers/{request.LedgerId:D}/balances", access, ct,
                    ReadEmptyBusinessResponseAsync, request.Body, idempotencyKey: request.RequestId, successStatus: HttpStatusCode.NoContent,
                    requestFailure: (status, code, field) => new BalanceRequestException(status, code, field),
                    recordBoundaryFailure: (status, _) => new BalanceRequestException(status, null),
                    acceptsForbidden: true, acceptsBalanceConflict: request.AcceptsConflict,
                    connectionFailure: error => new BalanceWriteUncertainException(error is OperationCanceledException ? BalanceWriteFailureKind.Timeout : BalanceWriteFailureKind.Connection));
            }
            catch (ApiConnectionException) { throw new BalanceWriteUncertainException(BalanceWriteFailureKind.InvalidResponse); }
        }, null, token, write: true, onDenial: onDenial);
    }
}
