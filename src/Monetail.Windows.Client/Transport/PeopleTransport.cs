using Monetail.Domain.Masters;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Authentication;
using System.Globalization;
using System.Net;
using System.Text.Json;

namespace Monetail.Windows.Client.Transport;

public sealed record PersonInfo(Guid PersonId, string Name, DateOnly? ValidFrom, DateOnly? ValidTo, Guid Revision);
public sealed record PeopleInfo(PersonInfo[] People, Guid OrderRevision);

/// <summary>人物管理の業務エラー。表示文はクライアントで選ぶ。</summary>
public sealed class PeopleRequestException(HttpStatusCode statusCode, string? code, string? field)
    : DefiniteApiResponseException("人物の操作を完了できませんでした。")
{
    public HttpStatusCode StatusCode { get; } = statusCode;
    public string? Code { get; } = code;
    public string? Field { get; } = field;
}

public sealed partial class MonetailApiClient
{
    public Task<PeopleInfo> ListPeopleAsync(Guid ledgerId, CancellationToken token = default) =>
        ExecuteMasterAsync(ledgerId, (access, ct) => FetchPeopleAsync(access, ledgerId, ct), Masters.UpdatePeople, token);

    public Task<PeopleInfo> GetPeopleAsync(Guid ledgerId, CancellationToken token = default) =>
        Masters.GetPeopleAsync(ledgerId,
            (read, ct) => ReadMasterAsync(read, ledgerId, (access, cancellation) => FetchPeopleAsync(access, ledgerId, cancellation), ct),
            token);

    private Task<PeopleInfo> FetchPeopleAsync(string access, Guid ledgerId, CancellationToken token) =>
        SendPeopleAsync(HttpMethod.Get, PeoplePath(ledgerId), access, null, token);

    public Task<PeopleInfo> CreatePersonAsync(Guid ledgerId, PersonCreationDraft draft, CancellationToken token = default)
    {
        var body = PeopleBody(BusinessWriteSize.PersonBody(draft.Input, null, includePeriod: true));
        return ExecuteMasterAsync(ledgerId, (access, ct) => SendPeopleAsync(HttpMethod.Post, PeoplePath(ledgerId), access,
            body, ct, idempotencyKey: draft.RequestId), Masters.UpdatePeople, token, write: true);
    }

    /// <summary>本人の名前だけの変更では、管理者専用の期間項目を本文へ含めない。</summary>
    public Task<PeopleInfo> UpdatePersonAsync(Guid ledgerId, PersonInfo person, PersonInput input,
        bool includePeriod, CancellationToken token = default, Action? onNotFound = null)
    {
        var body = PeopleBody(BusinessWriteSize.PersonBody(input, person, includePeriod));
        return ExecuteMasterAsync(ledgerId, (access, ct) => SendPeopleAsync(HttpMethod.Patch, $"{PeoplePath(ledgerId)}/{person.PersonId:D}", access,
            body, ct), Masters.UpdatePeople, token, write: true, onNotFound: onNotFound);
    }

    public Task<PeopleInfo> DeletePersonAsync(Guid ledgerId, PersonInfo person, CancellationToken token = default, Action? onNotFound = null) =>
        ExecuteMasterAsync(ledgerId, (access, ct) => SendPeopleAsync(HttpMethod.Delete, $"{PeoplePath(ledgerId)}/{person.PersonId:D}?revision={person.Revision:D}", access,
            null, ct), Masters.UpdatePeople, token, write: true, onNotFound: onNotFound);

    public Task<PeopleInfo> SavePeopleOrderAsync(Guid ledgerId, Guid revision,
        IReadOnlyList<Guid> personIds, CancellationToken token = default)
    {
        var body = PeopleBody(BusinessWriteSize.Serialize(new { revision, personIds }));
        return ExecuteMasterAsync(ledgerId, (access, ct) => SendPeopleAsync(HttpMethod.Put, $"{PeoplePath(ledgerId)}/order", access,
            body, ct), Masters.UpdatePeople, token, write: true);
    }

    private static byte[] PeopleBody(byte[] body) =>
        CheckRequestSize(body, static () => new PeopleRequestException(HttpStatusCode.RequestEntityTooLarge, null, null));

    private static string PeoplePath(Guid ledgerId) => $"ledgers/{ledgerId:D}/people";

    private async Task<PeopleInfo> SendPeopleAsync(HttpMethod method, string path, string access, byte[]? body,
        CancellationToken token, Guid? idempotencyKey = null)
    {
        var bytes = await SendAsync(method, path, access, token, body,
            requestFailure: (status, code, field) => new PeopleRequestException(status, code, field), idempotencyKey: idempotencyKey, acceptsForbidden: method != HttpMethod.Get,
            master: MasterResource.People);
        using var document = ReadBusinessJson(bytes);
        var result = ReadPeople(document.RootElement);
        if (method == HttpMethod.Post && result.People.Length == 0) throw new ApiConnectionException();
        return result;
    }

    internal static bool TryReadEnum<T>(string? name, out T value) where T : struct, Enum =>
        Enum.TryParse(name, out value) && Enum.IsDefined(value) && value.ToString() == name;

    private static PeopleInfo ReadPeople(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object || !json.TryGetProperty("people", out var rows) || rows.ValueKind != JsonValueKind.Array)
            throw new ApiConnectionException();
        var values = rows.EnumerateArray().Select(ReadPerson).ToArray();
        if (values.Select(item => item.PersonId).Distinct().Count() != values.Length)
            throw new ApiConnectionException();
        var revision = ReadUuidProperty(json, "orderRevision");
        return new(values, revision);
    }

    private static PersonInfo ReadPerson(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object || String(json, "name") is not { Length: > 0 and <= 100 } name ||
            string.IsNullOrWhiteSpace(name))
            throw new ApiConnectionException();
        var from = ReadPersonDate(json, "validFrom");
        var to = ReadPersonDate(json, "validTo");
        if (!ValidityPeriod.IsOrdered(from, to)) throw new ApiConnectionException();
        return new(ReadUuidProperty(json, "personId"), name, from, to, ReadUuidProperty(json, "revision"));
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
