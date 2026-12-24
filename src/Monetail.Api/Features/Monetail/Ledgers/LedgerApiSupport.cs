using Monetail.Domain.Ledgers;
using System.Globalization;
using System.Text.Json;
using System.Text.Unicode;
using Monetail.Api.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Monetail.Authentication;
using Monetail.Api.Features.Monetail.Operations;
using Monetail.Api.Persistence;
using Monetail.Domain.Text;

namespace Monetail.Api.Features.Monetail.Ledgers;

/// <summary>利用者へ公開できる業務エラーだけをHTTP境界へ渡す。</summary>
public sealed class LedgerApiFault(int status, string code, string message, string? fieldName = null, object? latest = null,
    LedgerPermissions? permissions = null)
    : Exception(message)
{
    public int Status { get; } = status;
    internal string Code => code;
    internal string? FieldName => fieldName;
    internal object? Latest => latest;
    public bool HasLatest => latest is not null;
    public LedgerPermissions? Permissions { get; private set; } = permissions;
    public object Body => new { code, message = Message, field = fieldName, latest, permissions = Permissions };
    public LedgerApiFault WithPermissions(LedgerPermissions current)
    {
        Permissions = current;
        return this;
    }
}

/// <summary>操作者自身の現在の参加・役割・人物対応だけを返す。未参加は両方null。</summary>
public sealed record LedgerPermissions(string? CurrentRole, string? MyPersonId);

/// <summary>業務エラーと保存障害を分け、DBの詳細や招待トークンを公開しない。</summary>
public sealed class LedgerApiFilter(ILogger<LedgerApiFilter> logger) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        try { return await next(invocation); }
        catch (LedgerApiFault error) when (error.Status == 400 && error.Code == "invalid_input")
        {
            return BusinessErrors.Input(error);
        }
        catch (LedgerApiFault error) when (error.Status == 400 && error.Code is "invalid_cursor" or "master_changed")
        {
            return BusinessErrors.FieldProblem(error);
        }
        catch (LedgerApiFault error) when (error.Status == 403 && error.Code is "self_role_change" or "self_exclusion")
        {
            return BusinessErrors.SelfOperationForbidden(error);
        }
        catch (LedgerApiFault error) when (error.Status == 422 && error.Code == "request_conflict") { return BusinessErrors.RequestConflict(); }
        catch (LedgerApiFault error) when (error.Status == 409 && error.Code == "revision_conflict")
        {
            return BusinessErrors.RevisionConflict(error);
        }
        catch (LedgerApiFault error) when (error.Status == 409 && error.Code is "duplicate_name" or "created_result_deleted" or "referenced" or "period_conflict" or "category_income_expense_conflict" or "person_already_assigned")
        {
            return BusinessErrors.MasterConflict(error);
        }
        catch (LedgerApiFault error) when (error.Status == 404 && error.Code == "not_found")
        {
            return BusinessErrors.NotFound();
        }
        catch (LedgerApiFault error) when (error.Status == 404 && error.Code == "invitation_invalid" ||
            error.Status == 409 && error.Code is "invitation_used" or "invitation_revoked" or "invitation_expired")
        {
            return BusinessErrors.InvitationState(error);
        }
        catch (LedgerApiFault error) { return Results.Json(error.Body, statusCode: error.Status); }
        catch (BadHttpRequestException error) { return Results.StatusCode(error.StatusCode); }
        catch (Exception error) when (error is DbUpdateException or SqliteException or InvalidOperationException)
        {
            logger.LogWarning("家計簿の保存処理に失敗しました。エラー種類={ErrorType}", error.GetType().Name);
            return BusinessErrors.StoreUnavailable();
        }
    }
}

internal static class BusinessErrors
{
    private const string TypePrefix = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#";

    internal static IResult Input(LedgerApiFault error)
    {
        const string type = TypePrefix + "invalid_input";
        const string title = "入力内容を確認してください。";
        return error.FieldName is { } field
            ? Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [error.Message] },
                type: type, title: title, detail: error.Message)
            : Results.Problem(statusCode: StatusCodes.Status400BadRequest, type: type, title: title, detail: error.Message);
    }

    internal static IResult FieldProblem(LedgerApiFault error) =>
        Results.Problem(statusCode: StatusCodes.Status400BadRequest, type: TypePrefix + error.Code,
            title: error.Code == "invalid_cursor" ? "続きの取得位置を確認できません。" : "参照しているマスタが変更されています。", detail: error.Message,
            extensions: new Dictionary<string, object?> { ["field"] = error.FieldName });

    internal static IResult SelfOperationForbidden(LedgerApiFault error) =>
        Results.Problem(statusCode: StatusCodes.Status403Forbidden, type: TypePrefix + error.Code,
            title: "自分に対してこの操作はできません。", detail: error.Message);

    internal static IResult NotFound() =>
        Results.Problem(statusCode: StatusCodes.Status404NotFound, type: TypePrefix + "not_found",
            title: "対象を確認できません。", detail: "指定した対象が見つからないか、この家計簿に参加していません。");

    internal static IResult InvitationState(LedgerApiFault error) =>
        Results.Problem(statusCode: error.Status, type: TypePrefix + error.Code,
            title: "この招待リンクは利用できません。", detail: error.Message);

    internal static IResult StoreUnavailable() =>
        Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, type: TypePrefix + "store_unavailable",
            title: "保存先を利用できません。", detail: "保存先を利用できません。時間をおいてやり直してください。");

    internal static IResult RevisionConflict(LedgerApiFault error) =>
        Results.Problem(statusCode: StatusCodes.Status409Conflict, type: TypePrefix + error.Code,
            title: "ほかの操作で更新されています。", detail: error.Message,
            extensions: new Dictionary<string, object?> { ["latest"] = error.Latest });

    internal static IResult MasterConflict(LedgerApiFault error) =>
        Results.Problem(statusCode: StatusCodes.Status409Conflict, type: TypePrefix + error.Code,
            title: error.Code switch
            {
                "duplicate_name" => "同じ名前が登録されています。",
                "created_result_deleted" => "作成結果は削除されています。",
                "person_already_assigned" => "この人物は別の参加者に設定されています。",
                "referenced" => "参照されているため削除できません。",
                "category_income_expense_conflict" => "使用済み科目の収支区分は変更できません。",
                _ => "既存の記録が期間外になります。"
            },
            detail: error.Message, extensions: error.FieldName is { } field
                ? new Dictionary<string, object?> { ["field"] = field }
                : null);

    internal static IResult RequestConflict() =>
        Results.Problem(statusCode: 422, type: TypePrefix + "request_conflict",
            title: "要求IDが使用済みです。", detail: "この要求IDは別の操作で使用済みです。");
}

/// <summary>項目省略とnullを区別し、許可したJSON本文だけを受け付ける。</summary>
public sealed class LedgerPayload(JsonElement root)
{
    internal static void RequireEmptyQuery(IQueryCollection query)
    {
        if (query.Count != 0)
            throw Bad("検索項目を確認してください。", query.Keys.First());
    }

    public static async Task<LedgerPayload> ReadAsync(HttpContext http, params string[] allowed)
    {
        var root = await ReadRootAsync(http);
        if (root.ValueKind != JsonValueKind.Object) throw Bad("入力内容を確認してください。");
        foreach (var property in root.EnumerateObject())
            if (!allowed.Contains(property.Name, StringComparer.Ordinal))
                throw Bad("入力項目を確認してください。");
        return new(root);
    }

    // 文字コードとJSONの形式は、個別の業務値を読む前に本文全体で確認する。
    internal static async Task<JsonElement> ReadRootAsync(HttpContext http)
    {
        using var body = new MemoryStream();
        await ApiBodyCoding.ReadBoundedAsync(http.Request.Body, body, http.RequestAborted);
        var bytes = body.GetBuffer().AsMemory(0, (int)body.Length);
        var parameters = http.Request.GetTypedHeaders().ContentType?.Parameters;
        if (parameters?.Any(parameter => parameter.Name.Equals("charset", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(parameter.Value.ToString().Trim('"'), "utf-8", StringComparison.OrdinalIgnoreCase)) == true ||
            bytes.Span.StartsWith("\uFEFF"u8) || !Utf8.IsValid(bytes.Span))
            throw Bad("入力内容を確認してください。");

        try
        {
            using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { AllowDuplicateProperties = false });
            ValidateStrings(document.RootElement);
            return document.RootElement.Clone();
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            throw Bad("入力内容を確認してください。");
        }
    }

    private static void ValidateStrings(JsonElement element)
    {
        // 標準JSONの文字列展開で、不正なサロゲート等を未使用の値も含めて拒否する。
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    _ = property.Name;
                    ValidateStrings(property.Value);
                }
                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                    ValidateStrings(item);
                break;
            case JsonValueKind.String:
                _ = element.GetString();
                break;
        }
    }

    public bool Has(string name) => root.TryGetProperty(name, out _);
    internal static string SavedName(string value, string lengthError, string? emptyError = null)
    {
        if (!SavedText.TryNormalize(value, required: false, out var name))
            throw Bad(lengthError, "name");
        return name ?? throw Bad(emptyError ?? lengthError, "name");
    }

    public JsonElement Value(string name) => root.TryGetProperty(name, out var value) ? value : default;
    public string Text(string name)
    {
        var value = Value(name);
        if (value.ValueKind != JsonValueKind.String) throw Bad("文字列を指定してください。", name);
        return value.GetString()!;
    }
    internal List<Guid> UuidList(string name, string notArray, string invalidItem)
    {
        var array = Value(name);
        if (array.ValueKind != JsonValueKind.Array)
            throw Bad(notArray, name);

        var ids = new List<Guid>();
        foreach (var value in array.EnumerateArray())
        {
            if (value.ValueKind != JsonValueKind.String || !Guid.TryParse(value.GetString(), out var id) || id == Guid.Empty)
                throw Bad(invalidItem, name);
            ids.Add(id);
        }
        return ids;
    }

    public Guid Uuid(string name)
    {
        if (!Guid.TryParse(Text(name), out var id) || id == Guid.Empty) throw Bad("有効な識別子を指定してください。", name);
        return id;
    }
    public DateOnly? Date(string name)
    {
        if (Value(name).ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return null;
        if (!DateOnly.TryParseExact(Text(name), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            throw Bad("正しい日付をYYYY-MM-DDで指定してください。", name);
        return date;
    }
    public static LedgerApiFault Bad(string message, string? field = null) => new(400, "invalid_input", message, field);
}

public sealed record PersonInfo(string PersonId, string Name, DateOnly? ValidFrom, DateOnly? ValidTo, int DisplayOrder, string Revision);
public sealed record PeopleResponse(PersonInfo[] People, string? MyPersonId, string CurrentRole, string OrderRevision)
{
    internal object OrderSnapshot() => new { People, OrderRevision };
}
public sealed record MemberInfo(string AccountId, string? DisplayName, string Role, string? PersonId, string? PersonName,
    int? PersonDisplayOrder, DateTime JoinedAtUtc, string Revision);
public sealed record MembersResponse(MemberInfo[] Members, string CurrentAccountId, string CurrentRole);
public sealed record PersonCandidate(string PersonId, string Name, bool IsSelectable);
public sealed record MemberEditResponse(MemberInfo Member, PersonCandidate[] PersonCandidates);

/// <summary>現在の参加・権限を前後で照合し、要求ごとに保存を原子的に確定する。</summary>
public sealed partial class LedgerManagementService(ApiDbContext context, LedgerService ledgers, TimeProvider time, PasskeySettings settings,
    SessionService sessions)
{
    private static Guid Version() => Guid.NewGuid();
    private DateTime Now => time.GetUtcNow().UtcDateTime;
    private static LedgerApiFault Missing() => new(404, "not_found", "対象が見つからないか、この家計簿に参加していません。");
    private static LedgerApiFault Forbidden() => new(403, "forbidden", "この操作を行う権限がありません。");
    private static LedgerApiFault Conflict(object latest) =>
        new(409, "revision_conflict", "ほかの操作で変更されています。最新の内容を確認してください。", latest: latest);

    // 所有者未取得時（成功済みの再送を含む）は基本ロールだけを確認する。
    private static bool CanWriteRecord(LedgerMember member, HashSet<Guid> owners) =>
        owners.Count == 0
            ? member.Role is LedgerRole.Admin or LedgerRole.Editor
            : owners.All(owner => LedgerWriteRules.CanWriteForPaymentOwner(member.Role, member.PersonId, owner));

    internal async Task RequireLedgerWriterAsync(Guid ledger, CurrentSession actor, CancellationToken token) =>
        await RequireMemberAsync(ledger, actor, member => member.Role is LedgerRole.Admin or LedgerRole.Editor, token);

    internal async Task RequireLedgerAdminAsync(Guid ledger, CurrentSession actor, CancellationToken token) =>
        await RequireMemberAsync(ledger, actor, member => member.Role == LedgerRole.Admin, token);

    internal async Task RequireLedgerParticipantAsync(Guid ledger, CurrentSession actor, CancellationToken token) =>
        await RequireMemberAsync(ledger, actor, _ => true, token);

    private async Task<LedgerMember> RequireMemberAsync(Guid ledgerId, CurrentSession actor, Func<LedgerMember, bool> permission, CancellationToken token)
    {
        await RequireLoginAsync(actor, token);
        var member = await context.Set<LedgerMember>().AsNoTracking().SingleOrDefaultAsync(
            row => row.LedgerId == ledgerId && row.AuthUserId == actor.AuthUserId, token)
            ?? throw Missing();
        if (!permission(member)) throw Forbidden().WithPermissions(new(member.Role.ToString(), member.PersonId?.ToString("N")));
        return member;
    }

    private async Task RequireLoginAsync(CurrentSession actor, CancellationToken token)
    {
        if (!await sessions.IsCurrentAsync(actor, token)) throw new LedgerApiFault(401, "authentication_changed", "ログインを継続できません。ログインし直してください。");
    }

    private async Task<object> InLedgerAsync(Guid ledgerId, CurrentSession actor, Func<LedgerMember, bool> permission,
        Func<LedgerMember, Task<object>> action, CancellationToken token)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(token);
        var member = await RequireMemberAsync(ledgerId, actor, permission, token);
        object result;
        try { result = await action(member); }
        catch (LedgerApiFault error)
        {
            // 競合による早期応答でも、最新情報を読み込んだ後の本人・権限を確認する。
            if (error.HasLatest) await RequireMemberAsync(ledgerId, actor, permission, token);
            if (error.Status == 403 && error.Permissions is null)
                error.WithPermissions(new(member.Role.ToString(), member.PersonId?.ToString("N")));
            throw;
        }
        await RequireMemberAsync(ledgerId, actor, permission, token);
        await transaction.CommitAsync(token);
        return result;
    }

    private async Task<OperationRequest?> PreviousAsync(Guid requestId, string operation, byte[] hash, CurrentSession actor, CancellationToken token)
    {
        var previous = await context.Set<OperationRequest>().AsNoTracking().SingleOrDefaultAsync(row => row.RequestId == requestId, token);
        if (previous is not null && !previous.Matches(operation, actor.AuthUserId, hash))
            throw new LedgerApiFault(422, "request_conflict", "この要求IDは別の操作で使用済みです。");
        return previous;
    }

    private void Record(Guid requestId, string operation, byte[] hash, Guid resultId, CurrentSession actor) => context.Add(new OperationRequest
    {
        RequestId = requestId, OperationType = operation, RequestHash = hash, ResultId = resultId,
        ActorAuthUserId = actor.AuthUserId, CreatedAtUtc = Now
    });

    private async Task<PeopleResponse> PeopleAsync(Guid ledgerId, CurrentSession actor, CancellationToken token)
    {
        var people = await context.Set<LedgerPerson>().AsNoTracking().Where(row => row.LedgerId == ledgerId)
            .OrderBy(row => row.DisplayOrder).ThenBy(row => row.Id)
            .Select(row => new PersonInfo(row.Id.ToString("N"), row.Name, row.ValidFrom, row.ValidTo, row.DisplayOrder, row.Revision.ToString("N"))).ToArrayAsync(token);
        var member = await RequireMemberAsync(ledgerId, actor, _ => true, token);
        var revision = await context.Set<Ledger>().AsNoTracking().Where(row => row.Id == ledgerId).Select(row => row.PeopleOrderRevision).SingleAsync(token);
        return new(people, member.PersonId?.ToString("N"), member.Role.ToString(), revision.ToString("N"));
    }

    private IQueryable<MemberInfo> MemberRows(Guid ledgerId, string? accountId = null) =>
        from member in context.Set<LedgerMember>().AsNoTracking()
        join account in context.Users.AsNoTracking() on member.AuthUserId equals account.Id
        join person in context.Set<LedgerPerson>().AsNoTracking() on new { member.LedgerId, Id = member.PersonId }
            equals new { person.LedgerId, Id = (Guid?)person.Id } into matches
        from person in matches.DefaultIfEmpty()
        where member.LedgerId == ledgerId && (accountId == null || member.AuthUserId == accountId)
        select new MemberInfo(member.AuthUserId, account.DisplayName, member.Role.ToString(), member.PersonId.HasValue ? member.PersonId.Value.ToString("N") : null,
            person == null ? null : person.Name, person == null ? null : person.DisplayOrder,
            member.JoinedAtUtc, member.Revision.ToString("N"));

    private async Task<MembersResponse> MembersAsync(Guid ledgerId, CurrentSession actor, CancellationToken token)
    {
        var member = await RequireMemberAsync(ledgerId, actor, row => row.Role == LedgerRole.Admin, token);
        var rows = await MemberRows(ledgerId).ToArrayAsync(token);
        return new(rows.OrderByDescending(row => row.AccountId == member.AuthUserId)
            .ThenByDescending(row => row.PersonId != null).ThenBy(row => row.PersonDisplayOrder)
            .ThenBy(row => row.JoinedAtUtc).ThenBy(row => row.AccountId, StringComparer.Ordinal)
            .Select(row => row with { AccountId = AuthAccountId.ForApi(row.AccountId) }).ToArray(),
            AuthAccountId.ForApi(member.AuthUserId), member.Role.ToString());
    }
}
