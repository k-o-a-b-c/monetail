using Monetail.Windows.Authentication;
using System.Collections.ObjectModel;
using System.Net;
using Monetail.Domain.Receipts;
using Monetail.Windows.Client.Ledgers;

namespace Monetail.Windows.Client.Transport;

/// <summary>全期間を保持する不変の読取結果。候補化・初期値の選択は呼出側の明示操作で行う。</summary>
public sealed class TaxRatesInfo
{
    public ReadOnlyCollection<TaxRatePeriod> Rates { get; }
    public TaxRatesInfo(IEnumerable<TaxRatePeriod> rates) => Rates = Array.AsReadOnly(rates.ToArray());
}
internal sealed record TaxRatesPayload(TaxRateRowPayload[] Rates);
internal sealed record TaxRateRowPayload(string TaxCategoryCode, DateOnly ValidFrom, DateOnly? ValidTo, decimal? Rate);

public sealed class TaxRateRequestException(HttpStatusCode status, string? code, string? field)
    : DefiniteApiResponseException("税率履歴を取得できませんでした。")
{
    public HttpStatusCode StatusCode { get; } = status;
    public string? Code { get; } = code;
    public string? Field { get; } = field;
}

public sealed partial class MonetailApiClient
{
    public Task<TaxRatesInfo> ListTaxRatesAsync(CancellationToken token = default) =>
        LoadTaxRatesAsync(null, token, refresh: false);

    public Task<TaxRatesInfo> RefreshTaxRatesAsync(CancellationToken token) =>
        LoadTaxRatesAsync(null, token, refresh: true);

    private Task<TaxRatesInfo> LoadTaxRatesAsync(MasterCache.Generation? generation, CancellationToken token, bool refresh) =>
        Masters.GetTaxRatesAsync((read, ct) => FetchMasterAsync(read, FetchTaxRatesAsync, ct), token, generation, refresh);

    private Task<TaxRatesInfo> FetchTaxRatesAsync(string access, CancellationToken token) =>
        SendResponseAsync(HttpMethod.Get, "tax-rates", access, token, ReadTaxRatesAsync,
            requestFailure: (status, code, field) => new TaxRateRequestException(status, code, field),
            successStatus: HttpStatusCode.OK, acceptsNotFound: false);

    private static async Task<TaxRatesInfo> ReadTaxRatesAsync(HttpContent content, CancellationToken token)
    {
        RequireJsonContent(content);

        var bytes = await ReadBusinessResponseAsync(content, token);
        var result = RecordPayloadJson.Read<TaxRatesPayload>(bytes);
        if (result.Rates is null)
            throw new ApiConnectionException();

        return new(result.Rates.Select(row =>
        {
            if (row is null || !ReceiptTaxRates.IsValidHistoryRow(row.TaxCategoryCode, row.ValidFrom, row.ValidTo, row.Rate))
                throw new ApiConnectionException();
            return new TaxRatePeriod(row.TaxCategoryCode, row.ValidFrom, row.ValidTo, row.Rate);
        }));
    }
}
