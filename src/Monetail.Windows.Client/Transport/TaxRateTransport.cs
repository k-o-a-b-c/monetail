using Monetail.Domain.Masters;
using Monetail.Windows.Authentication;
using System.Collections.ObjectModel;
using System.Net;
using System.Text.Json;
using Monetail.Domain.Receipts;
using Monetail.Windows.Client.Ledgers;

namespace Monetail.Windows.Client.Transport;

public sealed record TaxRateInfo(string TaxCategoryCode, DateOnly ValidFrom, DateOnly? ValidTo, decimal? Rate)
{
    public bool IsValidOn(DateOnly date) => ValidityPeriod.Contains(date, ValidFrom, ValidTo);
}

/// <summary>全期間を保持する不変の読取結果。候補化・初期値の選択は呼出側の明示操作で行う。</summary>
public sealed class TaxRatesInfo
{
    public ReadOnlyCollection<TaxRateInfo> Rates { get; }
    public TaxRatesInfo(IEnumerable<TaxRateInfo> rates) => Rates = Array.AsReadOnly(rates.ToArray());
}
internal sealed record TaxRatesPayload(TaxRateInfo[] Rates);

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

    private Task<TaxRatesInfo> LoadTaxRatesAsync(MasterCache.Generation? generation, CancellationToken token, bool refresh) =>
        Masters.GetTaxRatesAsync((read, ct) => FetchMasterAsync(read, FetchTaxRatesAsync, ct), token, generation, refresh);

    private Task<TaxRatesInfo> FetchTaxRatesAsync(string access, CancellationToken token) =>
        SendResponseAsync(HttpMethod.Get, "tax-rates", access, token, ReadTaxRatesAsync,
            requestFailure: (status, code, field) => new TaxRateRequestException(status, code, field),
            successStatus: HttpStatusCode.OK, acceptsNotFound: false);

    private static async Task<TaxRatesInfo> ReadTaxRatesAsync(HttpContent content, CancellationToken token)
    {
        var media = content.Headers.ContentType;
        if (!string.Equals(media?.MediaType, "application/json", StringComparison.OrdinalIgnoreCase) ||
            media!.Parameters.Any(p => string.Equals(p.Name, "charset", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(p.Value?.Trim('"'), "utf-8", StringComparison.OrdinalIgnoreCase)))
            throw new ApiConnectionException();

        // 全履歴を一括DOM化しない。未知拡張は検証後に破棄し、履歴だけをキャッシュする。
        try
        {
            var result = await ReadStreamedJsonAsync<TaxRatesPayload>(content, ReceiptJson.TaxRateOptions, token);
            if (result.Rates is null || result.Rates.Any(row => row is null ||
                !ReceiptTaxRates.IsValidHistoryRow(row.TaxCategoryCode, row.ValidFrom, row.ValidTo, row.Rate)))
                throw new ApiConnectionException();
            return new(result.Rates);
        }
        catch (Exception error) when (error is InvalidOperationException or JsonException)
        {
            throw new ApiConnectionException();
        }
    }
}
