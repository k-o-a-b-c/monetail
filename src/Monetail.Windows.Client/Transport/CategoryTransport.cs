using Monetail.Domain.Ledgers;
using Monetail.Windows.Authentication;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Monetail.Domain.Masters;
using Monetail.Windows.Client.Ledgers;

namespace Monetail.Windows.Client.Transport;

public sealed record CategoryInfo(Guid CategoryId, string Name, IncomeExpenseKind IncomeExpense, string TaxCategoryCode,
    DateOnly? ValidFrom, DateOnly? ValidTo, int DisplayOrder, Guid Revision);
public sealed record CategoriesOrderInfo(CategoryInfo[] Categories, Guid OrderRevision)
{
    public CategoriesInfo ApplyTo(CategoriesInfo current) => current with { Categories = Categories, OrderRevision = OrderRevision };
}
public sealed record CategoriesInfo(CategoryInfo[] Categories, Guid OrderRevision, LedgerRole CurrentRole);
public sealed record CategoryCreationInfo(Guid CategoryId, CategoriesInfo State);

public sealed class CategoryRequestException(HttpStatusCode status, string? code, string? field,
    CategoryInfo? latestCategory = null, CategoriesOrderInfo? latestOrder = null, PeoplePermissions? permissions = null)
    : DefiniteApiResponseException("科目の操作を完了できませんでした。")
{
    public HttpStatusCode StatusCode { get; } = status;
    public string? Code { get; } = code;
    public string? Field { get; } = field;
    public CategoryInfo? LatestCategory { get; } = latestCategory;
    public CategoriesOrderInfo? LatestOrder { get; } = latestOrder;
    public PeoplePermissions? Permissions { get; } = permissions;
}

public sealed partial class MonetailApiClient
{
    public Task<CategoriesInfo> ListCategoriesAsync(Guid ledgerId, CancellationToken token = default) =>
        ExecuteMasterAsync(ledgerId, (access, ct) => FetchCategoriesAsync(access, ledgerId, ct), Masters.UpdateCategories, token);

    public Task<CategoriesInfo> GetCategoriesAsync(Guid ledgerId, CancellationToken token = default) =>
        Masters.GetCategoriesAsync(ledgerId,
            (read, ct) => ReadMasterAsync(read, ledgerId, (access, cancellation) => FetchCategoriesAsync(access, ledgerId, cancellation), ct),
            token, confirm: mismatch => ConfirmMasterReadAsync(ledgerId, mismatch, token));

    private async Task<CategoriesInfo> FetchCategoriesAsync(string access, Guid ledgerId, CancellationToken cancellation)
    {
        using var json = await SendCategoryAsync(HttpMethod.Get, CategoryPath(ledgerId), access, null, cancellation);
        return ReadCategories(json.RootElement);
    }

    public Task<CategoryCreationInfo> CreateCategoryAsync(Guid ledgerId, CategoryCreationDraft draft, CancellationToken token = default) =>
        ExecuteMasterAsync(ledgerId, async (access, cancellation) =>
        {
            using var json = await SendCategoryAsync(HttpMethod.Post, CategoryPath(ledgerId), access,
                new { draft.Input.Name, IncomeExpense = draft.Input.IncomeExpense.ToString(), draft.Input.TaxCategoryCode, draft.Input.ValidFrom, draft.Input.ValidTo }, cancellation, idempotencyKey: draft.RequestId);
            var state = ReadCategories(json.RootElement); var id = ReadUuidProperty(json.RootElement, "categoryId");
            if (!state.Categories.Any(row => row.CategoryId == id)) throw new ApiConnectionException();
            return new CategoryCreationInfo(id, state);
        }, (generation, ledger, created) => Masters.UpdateCategories(generation, ledger, created.State), token, write: true);
    public Task<CategoriesInfo> UpdateCategoryAsync(Guid ledgerId, CategoryInfo row, CategoryChanges changes, CancellationToken token = default) =>
        ExecuteMasterAsync(ledgerId, async (access, cancellation) =>
        {
            CheckCategoryRow(row);
            using var json = await SendCategoryAsync(HttpMethod.Patch, $"{CategoryPath(ledgerId)}/{row.CategoryId:N}", access, changes.Body(row), cancellation, row);
            return ReadCategories(json.RootElement);
        }, Masters.UpdateCategories, token, write: true);
    public Task<CategoriesInfo> DeleteCategoryAsync(Guid ledgerId, CategoryInfo row, CancellationToken token = default) =>
        ExecuteMasterAsync(ledgerId, async (access, cancellation) =>
        {
            CheckCategoryRow(row);
            using var json = await SendCategoryAsync(HttpMethod.Delete, $"{CategoryPath(ledgerId)}/{row.CategoryId:N}?revision={row.Revision:D}", access, null, cancellation, row);
            return ReadCategories(json.RootElement);
        }, Masters.UpdateCategories, token, write: true);
    public Task<CategoriesInfo> SaveCategoryOrderAsync(Guid ledgerId, Guid revision, IReadOnlyList<Guid> categoryIds,
        CancellationToken token = default)
    {
        var ids = categoryIds.ToArray();
        return ExecuteMasterAsync(ledgerId, async (access, cancellation) =>
        {
            CategoryInput.CheckId(revision, "revision");
            if (ids.Any(id => id == Guid.Empty) || ids.Distinct().Count() != ids.Length)
                throw new CategoryInputException("categoryIds", "科目のIDを重複なく指定してください。");
            using var json = await SendCategoryAsync(HttpMethod.Put, $"{CategoryPath(ledgerId)}/order", access, new { revision, categoryIds = ids }, cancellation);
            return ReadCategories(json.RootElement);
        }, Masters.UpdateCategories, token, (generation, ledger, error) =>
        {
            if (error is CategoryRequestException { Code: "revision_conflict", LatestOrder: { } latest })
                Masters.UpdateCategoriesOrder(generation, ledger, latest);
        }, write: true);
    }
    private static void CheckCategoryRow(CategoryInfo row)
    {
        CategoryInput.CheckId(row.CategoryId, "categoryId"); CategoryInput.CheckId(row.Revision, "revision");
    }
    private static string CategoryPath(Guid ledgerId)
    {
        CategoryInput.CheckId(ledgerId, "ledgerId"); return $"ledgers/{ledgerId:N}/categories";
    }
    private async Task<JsonDocument> SendCategoryAsync(HttpMethod method, string path, string access, object? input,
        CancellationToken token, CategoryInfo? row = null, Guid? idempotencyKey = null)
    {
        using var body = input is null ? null : JsonContent.Create(input);
        return Parse(await SendAsync(method, path, access, token, body,
            ReadCategoryFailure,
            problemFailure: (status, code, field) => new CategoryRequestException(status, code, field), idempotencyKey: idempotencyKey,
            master: MasterResource.Categories, revisionConflict: method == HttpMethod.Put
                ? latest => new CategoryRequestException(HttpStatusCode.Conflict, "revision_conflict", null, latestOrder: ReadCategoriesOrder(latest))
                : row is null ? null : latest =>
            {
                var value = ReadCategory(latest);
                if (value.CategoryId != row.CategoryId) throw new ApiConnectionException();
                return new CategoryRequestException(HttpStatusCode.Conflict, "revision_conflict", null, latestCategory: value);
            }));
    }
    private static CategoryRequestException ReadCategoryFailure(HttpStatusCode status, byte[] bytes)
    {
        if (status is HttpStatusCode.Forbidden or HttpStatusCode.NotFound or HttpStatusCode.TooManyRequests)
        {
            var error = ReadPeopleFailure(status, bytes);
            return new(status, error.Code, error.Field, permissions: error.Permissions);
        }
        using var json = Parse(bytes); var root = json.RootElement; var code = String(root, "code"); var field = String(root, "field");
        return new(status, code, field);
    }
    private static CategoriesOrderInfo ReadCategoriesOrder(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object || !json.TryGetProperty("categories", out var rows) || rows.ValueKind != JsonValueKind.Array)
            throw new ApiConnectionException();
        var values = rows.EnumerateArray().Select(ReadCategory).ToArray();
        if (values.Select(item => item.CategoryId).Distinct().Count() != values.Length)
            throw new ApiConnectionException();
        return new(values, ReadUuidProperty(json, "orderRevision"));
    }

    private static CategoriesInfo ReadCategories(JsonElement json)
    {
        var order = ReadCategoriesOrder(json);
        if (!TryReadEnum<LedgerRole>(String(json, "currentRole"), out var currentRole)) throw new ApiConnectionException();
        return new(order.Categories, order.OrderRevision, currentRole);
    }

    private static CategoryInfo ReadCategory(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object || String(json, "name") is not { Length: > 0 and <= 100 } name || string.IsNullOrWhiteSpace(name) ||
            !TryReadEnum<IncomeExpenseKind>(String(json, "incomeExpense"), out var incomeExpense) || !TaxCategoryCodes.IsKnown(String(json, "taxCategoryCode")) ||
            !json.TryGetProperty("displayOrder", out var order) || order.ValueKind != JsonValueKind.Number || !order.TryGetInt32(out var position) || position < 0)
            throw new ApiConnectionException();
        var from = ReadPersonDate(json, "validFrom"); var to = ReadPersonDate(json, "validTo");
        if (from > to) throw new ApiConnectionException();
        return new(ReadUuidProperty(json, "categoryId"), name, incomeExpense, String(json, "taxCategoryCode")!,
            from, to, position, ReadUuidProperty(json, "revision"));
    }
}
