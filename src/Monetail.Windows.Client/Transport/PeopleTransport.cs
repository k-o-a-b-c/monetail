using Monetail.Domain.Ledgers;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Authentication;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Monetail.Windows.Client.Transport;

public sealed record PersonInfo(Guid PersonId, string Name, DateOnly? ValidFrom, DateOnly? ValidTo, int DisplayOrder, Guid Revision);
public sealed record PeopleOrderInfo(PersonInfo[] People, Guid OrderRevision)
{
    public PeopleInfo ApplyTo(PeopleInfo current) => current with { People = People, OrderRevision = OrderRevision };
}
public sealed record PeopleInfo(PersonInfo[] People, Guid? MyPersonId, LedgerRole CurrentRole, Guid OrderRevision);
public sealed record PeoplePermissions(LedgerRole? CurrentRole, Guid? MyPersonId);

/// <summary>人物管理の業務エラー。最新情報だけを型付きで受け取り、表示文はクライアントで選ぶ。</summary>
public sealed class PeopleRequestException(HttpStatusCode statusCode, string? code, string? field,
    PersonInfo? latestPerson = null, PeopleOrderInfo? latestOrder = null, PeoplePermissions? permissions = null)
    : DefiniteApiResponseException("人物の操作を完了できませんでした。")
{
    public HttpStatusCode StatusCode { get; } = statusCode;
    public string? Code { get; } = code;
    public string? Field { get; } = field;
    public PersonInfo? LatestPerson { get; } = latestPerson;
    public PeopleOrderInfo? LatestOrder { get; } = latestOrder;
    public PeoplePermissions? Permissions { get; } = permissions;
}

public sealed partial class MonetailApiClient
{
    public Task<PeopleInfo> ListPeopleAsync(Guid ledgerId, CancellationToken token = default) =>
        ExecuteMasterAsync(ledgerId, (access, ct) => FetchPeopleAsync(access, ledgerId, ct), Masters.UpdatePeople, token);

    public Task<PeopleInfo> GetPeopleAsync(Guid ledgerId, CancellationToken token = default) =>
        Masters.GetPeopleAsync(ledgerId,
            (read, ct) => ReadMasterAsync(read, ledgerId, (access, cancellation) => FetchPeopleAsync(access, ledgerId, cancellation), ct),
            token, confirm: mismatch => ConfirmMasterReadAsync(ledgerId, mismatch, token));

    private Task<PeopleInfo> FetchPeopleAsync(string access, Guid ledgerId, CancellationToken token) =>
        SendPeopleAsync(HttpMethod.Get, PeoplePath(ledgerId), access, null, null, token);

    public Task<PeopleInfo> CreatePersonAsync(Guid ledgerId, PersonCreationDraft draft, CancellationToken token = default) =>
        ExecuteMasterAsync(ledgerId, (access, ct) => SendPeopleAsync(HttpMethod.Post, PeoplePath(ledgerId), access,
            new { draft.Input.Name, draft.Input.ValidFrom, draft.Input.ValidTo }, null, ct, idempotencyKey: draft.RequestId), Masters.UpdatePeople, token, write: true);

    /// <summary>本人の名前だけの変更では、管理者専用の期間項目を本文へ含めない。</summary>
    public Task<PeopleInfo> UpdatePersonAsync(Guid ledgerId, PersonInfo person, PersonInput input,
        bool includePeriod, CancellationToken token = default) =>
        ExecuteMasterAsync(ledgerId, (access, ct) => SendPeopleAsync(HttpMethod.Patch, $"{PeoplePath(ledgerId)}/{person.PersonId:N}", access,
            includePeriod ? new { person.Revision, input.Name, input.ValidFrom, input.ValidTo } :
                (object)new { person.Revision, input.Name }, person, ct), Masters.UpdatePeople, token, write: true);

    public Task<PeopleInfo> DeletePersonAsync(Guid ledgerId, PersonInfo person, CancellationToken token = default) =>
        ExecuteMasterAsync(ledgerId, (access, ct) => SendPeopleAsync(HttpMethod.Delete, $"{PeoplePath(ledgerId)}/{person.PersonId:N}?revision={person.Revision:D}", access,
            null, person, ct), Masters.UpdatePeople, token, write: true);

    public Task<PeopleInfo> SavePeopleOrderAsync(Guid ledgerId, Guid revision,
        IReadOnlyList<Guid> personIds, CancellationToken token = default)
    {
        var ids = personIds.ToArray();
        return ExecuteMasterAsync(ledgerId, (access, ct) => SendPeopleAsync(HttpMethod.Put, $"{PeoplePath(ledgerId)}/order", access,
            new { revision, personIds = ids }, null, ct), Masters.UpdatePeople, token, (generation, ledger, error) =>
            {
                if (error is PeopleRequestException { Code: "revision_conflict", LatestOrder: { } latest })
                    Masters.UpdatePeopleOrder(generation, ledger, latest);
            }, write: true);
    }

    private static string PeoplePath(Guid ledgerId) => $"ledgers/{ledgerId:N}/people";

    private async Task<PeopleInfo> SendPeopleAsync(HttpMethod method, string path, string access, object? input,
        PersonInfo? row, CancellationToken token, Guid? idempotencyKey = null)
    {
        using var body = input is null ? null : JsonContent.Create(input);
        var bytes = await SendAsync(method, path, access, token, body,
            ReadPeopleFailure,
            problemFailure: (status, code, field) => new PeopleRequestException(status, code, field), idempotencyKey: idempotencyKey,
            master: MasterResource.People, revisionConflict: method == HttpMethod.Put
                ? latest => new PeopleRequestException(HttpStatusCode.Conflict, "revision_conflict", null, latestOrder: ReadPeopleOrder(latest))
                : row is null ? null : latest =>
            {
                var value = ReadPerson(latest);
                if (value.PersonId != row.PersonId) throw new ApiConnectionException();
                return new PeopleRequestException(HttpStatusCode.Conflict, "revision_conflict", null, latestPerson: value);
            });
        using var document = Parse(bytes);
        return ReadPeople(document.RootElement);
    }

    private static PeopleRequestException ReadPeopleFailure(HttpStatusCode status, byte[] bytes)
    {
        // 回数制限や共通の権限拒否は、業務エラー本文がなくても区別する。
        if (status == HttpStatusCode.TooManyRequests) return new(status, null, null);
        if (status is HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
        {
            if (bytes.Length == 0) return new(status, null, null);
            using var failure = Parse(bytes);
            var context = failure.RootElement;
            if (!context.TryGetProperty("permissions", out var permission) || permission.ValueKind == JsonValueKind.Null)
                return new(status, String(context, "code"), String(context, "field"));
            if (permission.ValueKind != JsonValueKind.Object || !permission.TryGetProperty("currentRole", out var role) ||
                !permission.TryGetProperty("myPersonId", out var mine)) throw new ApiConnectionException();
            var currentRole = ReadPermissionRole(role);
            Guid? myId = mine.ValueKind == JsonValueKind.Null ? null : ReadUuid(mine);
            if (currentRole is null && myId is not null) throw new ApiConnectionException();
            return new(status, String(context, "code"), String(context, "field"), permissions: new(currentRole, myId));
        }
        using var document = Parse(bytes);
        var json = document.RootElement;
        var code = String(json, "code");
        var field = String(json, "field");
        return new(status, code, field);
    }

    private static LedgerRole? ReadPermissionRole(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Null) return null;
        if (value.ValueKind == JsonValueKind.String && TryReadEnum<LedgerRole>(value.GetString(), out var role)) return role;
        throw new ApiConnectionException();
    }

    internal static bool TryReadEnum<T>(string? name, out T value) where T : struct, Enum =>
        Enum.TryParse(name, out value) && Enum.IsDefined(value) && value.ToString() == name;

    private static PeopleOrderInfo ReadPeopleOrder(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object || !json.TryGetProperty("people", out var rows) || rows.ValueKind != JsonValueKind.Array)
            throw new ApiConnectionException();
        var values = rows.EnumerateArray().Select(ReadPerson).ToArray();
        if (values.Select(item => item.PersonId).Distinct().Count() != values.Length)
            throw new ApiConnectionException();
        return new(values, ReadUuidProperty(json, "orderRevision"));
    }

    private static PeopleInfo ReadPeople(JsonElement json)
    {
        var order = ReadPeopleOrder(json);
        if (!TryReadEnum<LedgerRole>(String(json, "currentRole"), out var currentRole) || !json.TryGetProperty("myPersonId", out var mine))
            throw new ApiConnectionException();
        Guid? myId = mine.ValueKind == JsonValueKind.Null ? null : ReadUuid(mine);
        if (order.People.Select(row => row.DisplayOrder).Distinct().Count() != order.People.Length ||
            myId is not null && !order.People.Any(row => row.PersonId == myId))
            throw new ApiConnectionException();
        return new(order.People, myId, currentRole, order.OrderRevision);
    }

    private static PersonInfo ReadPerson(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object || String(json, "name") is not { Length: > 0 and <= 100 } name ||
            string.IsNullOrWhiteSpace(name) || !json.TryGetProperty("displayOrder", out var order) ||
            order.ValueKind != JsonValueKind.Number || !order.TryGetInt32(out var position) || position < 0) throw new ApiConnectionException();
        var from = ReadPersonDate(json, "validFrom");
        var to = ReadPersonDate(json, "validTo");
        if (from > to) throw new ApiConnectionException();
        return new(ReadUuidProperty(json, "personId"), name, from, to, position, ReadUuidProperty(json, "revision"));
    }

    private static Guid ReadUuidProperty(JsonElement json, string field) =>
        json.TryGetProperty(field, out var value) ? ReadUuid(value) : throw new ApiConnectionException();

    private static Guid ReadUuid(JsonElement value) => value.ValueKind == JsonValueKind.String &&
        Guid.TryParse(value.GetString(), out var id) && id != Guid.Empty ? id : throw new ApiConnectionException();

    private static DateOnly? ReadPersonDate(JsonElement json, string field)
    {
        if (!json.TryGetProperty(field, out var value)) throw new ApiConnectionException();
        if (value.ValueKind == JsonValueKind.Null) return null;
        return value.ValueKind == JsonValueKind.String && DateOnly.TryParseExact(value.GetString(), "yyyy-MM-dd",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : throw new ApiConnectionException();
    }
}
