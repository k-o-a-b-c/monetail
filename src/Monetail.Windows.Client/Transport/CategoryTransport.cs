using Monetail.Windows.Authentication;
using System.Net;
using System.Text.Json;
using Monetail.Domain.Masters;
using Monetail.Windows.Client.Ledgers;

namespace Monetail.Windows.Client.Transport;

public sealed record CategoryInfo(Guid CategoryId, string Name, IncomeExpenseKind IncomeExpense, string TaxCategoryCode,
    DateOnly? ValidFrom, DateOnly? ValidTo, Guid Revision);
public sealed record CategoriesInfo(CategoryInfo[] Categories, Guid OrderRevision);

public sealed class CategoryRequestException(HttpStatusCode status, string? code, string? field)
    : DefiniteApiResponseException("科目の操作を完了できませんでした。")
{
    public HttpStatusCode StatusCode { get; } = status;
    public string? Code { get; } = code;
    public string? Field { get; } = field;
}

public sealed partial class MonetailApiClient
{
    public Task<CategoriesInfo> ListCategoriesAsync(Guid ledgerId, CancellationToken token = default) =>
        ExecuteMasterAsync(ledgerId, (access, ct) => FetchCategoriesAsync(access, ledgerId, ct), Masters.UpdateCategories, token);

    public Task<CategoriesInfo> GetCategoriesAsync(Guid ledgerId, CancellationToken token = default) =>
        Masters.GetCategoriesAsync(ledgerId,
            (read, ct) => ReadMasterAsync(read, ledgerId, (access, cancellation) => FetchCategoriesAsync(access, ledgerId, cancellation), ct),
            token);

    private async Task<CategoriesInfo> FetchCategoriesAsync(string access, Guid ledgerId, CancellationToken cancellation)
    {
        using var json = await SendCategoryAsync(HttpMethod.Get, CategoryPath(ledgerId), access, null, cancellation);
        return ReadCategories(json.RootElement);
    }

    public Task<CategoriesInfo> CreateCategoryAsync(Guid ledgerId, CategoryCreationDraft draft, CancellationToken token = default)
    {
        var body = CheckedCategoryBody(BusinessWriteSize.CategoryBody(draft.Input));
        return ExecuteMasterAsync(ledgerId, async (access, cancellation) =>
        {
            using var json = await SendCategoryAsync(HttpMethod.Post, CategoryPath(ledgerId), access,
                body, cancellation, idempotencyKey: draft.RequestId);
            var state = ReadCategories(json.RootElement);
            if (state.Categories.Length == 0) throw new ApiConnectionException();
            return state;
        }, Masters.UpdateCategories, token, write: true);
    }

    public Task<CategoriesInfo> UpdateCategoryAsync(Guid ledgerId, CategoryInfo row, CategoryChanges changes, CancellationToken token = default, Action? onNotFound = null)
    {
        CheckCategoryRow(row);
        var body = CheckedCategoryBody(BusinessWriteSize.Serialize(changes.Body(row)));
        return ExecuteMasterAsync(ledgerId, async (access, cancellation) =>
        {
            using var json = await SendCategoryAsync(HttpMethod.Patch, $"{CategoryPath(ledgerId)}/{row.CategoryId:D}", access, body, cancellation);
            return ReadCategories(json.RootElement);
        }, Masters.UpdateCategories, token, write: true, onNotFound: onNotFound);
    }

    public Task<CategoriesInfo> DeleteCategoryAsync(Guid ledgerId, CategoryInfo row, CancellationToken token = default, Action? onNotFound = null) =>
        ExecuteMasterAsync(ledgerId, async (access, cancellation) =>
        {
            CheckCategoryRow(row);
            using var json = await SendCategoryAsync(HttpMethod.Delete, $"{CategoryPath(ledgerId)}/{row.CategoryId:D}?revision={row.Revision:D}", access, null, cancellation);
            return ReadCategories(json.RootElement);
        }, Masters.UpdateCategories, token, write: true, onNotFound: onNotFound);
    public Task<CategoriesInfo> SaveCategoryOrderAsync(Guid ledgerId, Guid revision, IReadOnlyList<Guid> categoryIds,
        CancellationToken token = default)
    {
        var ids = categoryIds.ToArray();
        CategoryInput.CheckId(revision, "revision");
        if (ids.Any(id => id == Guid.Empty) || ids.Distinct().Count() != ids.Length)
            throw new CategoryInputException("categoryIds", "科目のIDを重複なく指定してください。");
        var body = CheckedCategoryBody(BusinessWriteSize.Serialize(new { revision, categoryIds = ids }));
        return ExecuteMasterAsync(ledgerId, async (access, cancellation) =>
        {
            using var json = await SendCategoryAsync(HttpMethod.Put, $"{CategoryPath(ledgerId)}/order", access, body, cancellation);
            return ReadCategories(json.RootElement);
        }, Masters.UpdateCategories, token, write: true);
    }
    private static byte[] CheckedCategoryBody(byte[] bytes) =>
        CheckRequestSize(bytes, static () => new CategoryRequestException(HttpStatusCode.RequestEntityTooLarge, null, null));

    private static void CheckCategoryRow(CategoryInfo row)
    {
        CategoryInput.CheckId(row.CategoryId, "categoryId"); CategoryInput.CheckId(row.Revision, "revision");
    }
    private static string CategoryPath(Guid ledgerId)
    {
        CategoryInput.CheckId(ledgerId, "ledgerId");
        return $"ledgers/{ledgerId:D}/categories";
    }
    private async Task<JsonDocument> SendCategoryAsync(HttpMethod method, string path, string access, byte[]? body,
        CancellationToken token, Guid? idempotencyKey = null)
    {
        return ReadBusinessJson(await SendAsync(method, path, access, token, body,
            requestFailure: (status, code, field) => new CategoryRequestException(status, code, field), idempotencyKey: idempotencyKey, acceptsForbidden: method != HttpMethod.Get,
            master: MasterResource.Categories));
    }
    private static CategoriesInfo ReadCategories(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object || !json.TryGetProperty("categories", out var rows) || rows.ValueKind != JsonValueKind.Array)
            throw new ApiConnectionException();
        var values = rows.EnumerateArray().Select(ReadCategory).ToArray();
        if (values.Select(item => item.CategoryId).Distinct().Count() != values.Length)
            throw new ApiConnectionException();
        var revision = ReadUuidProperty(json, "orderRevision");
        return new(values, revision);
    }

    private static CategoryInfo ReadCategory(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object || String(json, "name") is not { Length: > 0 and <= 100 } name || string.IsNullOrWhiteSpace(name) ||
            !TryReadEnum<IncomeExpenseKind>(String(json, "incomeExpense"), out var incomeExpense) || !TaxCategoryCodes.IsKnown(String(json, "taxCategoryCode")))
            throw new ApiConnectionException();
        var from = ReadPersonDate(json, "validFrom"); var to = ReadPersonDate(json, "validTo");
        if (!ValidityPeriod.IsOrdered(from, to)) throw new ApiConnectionException();
        return new(ReadUuidProperty(json, "categoryId"), name, incomeExpense, String(json, "taxCategoryCode")!,
            from, to, ReadUuidProperty(json, "revision"));
    }
}
