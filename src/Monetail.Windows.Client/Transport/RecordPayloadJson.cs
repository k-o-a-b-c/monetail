using Monetail.Domain.Receipts;
using Monetail.Windows.Authentication;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Monetail.Windows.Client.Transport;

/// <summary>レシート・候補・税率・残高の型と必須項目を検証し、妥当な未知の応答項目は無視する。</summary>
internal static class RecordPayloadJson
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, NumberHandling = JsonNumberHandling.Strict,
        RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, AllowDuplicateProperties = false,
        Converters =
        {
            new NonEmptyGuidConverter(), new LocalTimestamp(), new DecimalString(), new NamedEnum<TaxInclusionMode>(), new NamedEnum<TaxRoundingMode>(),
            new NamedEnum<RecurrenceUnit>(), new NamedEnum<ExpenseType>(), new NamedEnum<OccurrenceType>()
        }
    };
    private static readonly JsonSerializerOptions ResponseOptions = MonetailApiClient.WithValidatedExtensions(
        new JsonSerializerOptions(Options) { Converters = { new Int64Amount() } },
        typeof(ReceiptPagePayload), typeof(ReceiptSummaryInfo), typeof(ReceiptInfo), typeof(ReceiptGroupInfo), typeof(ReceiptDetailInfo),
        typeof(HistorySuggestionsPayload), typeof(ReceiptAutofillInfo), typeof(TaxRatesPayload), typeof(TaxRateRowPayload),
        typeof(BalanceListInfo), typeof(BalanceInfo), typeof(BalanceEstimatesPayload), typeof(BalanceEstimateRowPayload),
        typeof(PaymentMemosPayload), typeof(PaymentMemoInfo), typeof(CashFlowInfo), typeof(CashFlowAmounts),
        typeof(CategoryReportInfo), typeof(CategoryReportRow), typeof(CategoryReportTotal), typeof(CategoryBreakdownInfo), typeof(CategoryBreakdownRow),
        typeof(InspectionPage<ReceiptInspectionRow>), typeof(ReceiptInspectionRow),
        typeof(InspectionPage<BalanceInspectionRow>), typeof(BalanceInspectionRow),
        typeof(BalanceReportInfo), typeof(BalanceReportRow), typeof(BalanceReportTotal), typeof(BalanceReportCell));

    internal static T Read<T>(byte[] bytes) where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(bytes, ResponseOptions) ?? throw new JsonException();
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            throw new ApiConnectionException();
        }
    }

    internal static byte[] Serialize<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, Options);

    private sealed class NamedEnum<T> : JsonConverter<T> where T : struct, Enum
    {
        public override T Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
            reader.TokenType == JsonTokenType.String && MonetailApiClient.TryReadEnum<T>(reader.GetString(), out var value)
                ? value : throw new JsonException();

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.ToString());
    }

    private sealed class LocalTimestamp : JsonConverter<DateTime>
    {
        public override DateTime Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
            reader.TokenType == JsonTokenType.String && DateTime.TryParseExact(reader.GetString(), "yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                ? DateTime.SpecifyKind(date, DateTimeKind.Unspecified) : throw new JsonException();
        public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options) => writer.WriteStringValue(value.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture));
    }
    private sealed class Int64Amount : JsonConverter<long>
    {
        public override long Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
            reader.TokenType == JsonTokenType.String && reader.GetString() is { } text && !text.Contains('\0') &&
            long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value)
                ? value : throw new JsonException();

        public override void Write(Utf8JsonWriter writer, long value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.ToString(CultureInfo.InvariantCulture));
    }

    private sealed class DecimalString : JsonConverter<decimal>
    {
        public override decimal Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.String) throw new JsonException();
            var text = reader.GetString()!;
            if (!decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) ||
                Canonical(text) != Canonical(value.ToString("0.############################", CultureInfo.InvariantCulture))) throw new JsonException();
            return value;
        }
        // APIと同じ精度照合で、TryParseによる暗黙の丸めを拒否する。表記は保存/表示の都合で変更しない。
        private static string Canonical(string text)
        {
            var negative = text.StartsWith('-'); var parts = text.TrimStart('+', '-').Split('.');
            var whole = parts[0].TrimStart('0'); if (whole.Length == 0) whole = "0";
            var fraction = parts.Length == 2 ? parts[1].TrimEnd('0') : "";
            return (negative && (whole != "0" || fraction.Length > 0) ? "-" : "") + whole + (fraction.Length > 0 ? "." + fraction : "");
        }
        public override void Write(Utf8JsonWriter writer, decimal value, JsonSerializerOptions options) => writer.WriteStringValue(value.ToString(CultureInfo.InvariantCulture));
    }
}

internal sealed record ReceiptPagePayload(ReceiptSummaryInfo[] Receipts, string? NextCursor);
