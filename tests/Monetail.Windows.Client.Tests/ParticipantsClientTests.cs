using Monetail.Domain.Ledgers;
using Monetail.Windows.Authentication;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Monetail.Windows.Client;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;
using Xunit;

namespace Monetail.Windows.Client.Tests;

public sealed class ParticipantsClientTests
{
    private static readonly Guid Ledger = Guid.NewGuid(), Me = Guid.NewGuid();
    private static readonly MemberInfo Own = new(Me, "同じ名前", LedgerRole.Admin, null, Guid.NewGuid());
    private static readonly MemberInfo Other = new(Guid.NewGuid(), "同じ名前", LedgerRole.Viewer, null, Guid.NewGuid());
    private static readonly MembersInfo Members = new([Own, Other]);
    private static readonly LedgerInvitationInfo Invitation = new(Guid.NewGuid(), DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(7));
    private static readonly string IssuedUrl = "https://synthetic-api.example/ledger-invitation#token=" + new string('S', 43);

    [Fact]
    public async Task ListPreservesServerOrderAndDistinguishesSameNamesByAccountId()
    {
        var third = Other with { AccountId = Guid.NewGuid(), PersonId = Guid.NewGuid() };
        using var fixture = new Fixture(_ => Json(new MembersInfo([Own, third, Other])));
        var list = await fixture.Api.ListMembersAsync(Ledger, Me);
        Assert.Equal(new[] { Me, third.AccountId, Other.AccountId }, list.Members.Select(row => row.AccountId));
        Assert.Equal(3, list.Members.Count(row => row.DisplayName == "同じ名前"));
        Assert.Equal($"/ledgers/{Ledger:D}/members", Assert.Single(fixture.Requests).Path);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SaveUsesOriginalRevisionAndExplicitNullWithoutExtraGet(bool self)
    {
        using var fixture = new Fixture(_ => Json(Members));
        var member = self ? Own : Other;
        await fixture.Api.UpdateMemberAsync(Ledger, member, self ? LedgerRole.Admin : LedgerRole.Editor, null, Me);
        var request = Assert.Single(fixture.Requests);
        Assert.Equal(HttpMethod.Patch, request.Method);
        using var body = JsonDocument.Parse(request.Body!);
        Assert.Equal(member.Revision.ToString("D"), body.RootElement.GetProperty("revision").GetString());
        Assert.Equal(JsonValueKind.Null, body.RootElement.GetProperty("personId").ValueKind);
        Assert.Equal(!self, body.RootElement.TryGetProperty("role", out _));
        Assert.Equal($"/ledgers/{Ledger:D}/members/{member.AccountId:D}", request.Path);
    }
    [Fact]
    public async Task SelfRoleChangeAndExclusionNeverSendRequests()
    {
        using var fixture = new Fixture(_ => Json(Members));
        await Assert.ThrowsAsync<ArgumentException>(() => fixture.Api.UpdateMemberAsync(Ledger, Own, LedgerRole.Viewer, null, Me));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await fixture.Api.ExcludeMemberAsync(Ledger, Own, Me));
        Assert.Empty(fixture.Requests);
    }
    [Fact]
    public async Task ExclusionUsesRevisionBodyAndReturnsUpdatedList()
    {
        using var fixture = new Fixture(_ => Json(Members with { Members = [Own] }));
        var updated = await fixture.Api.ExcludeMemberAsync(Ledger, Other, Me);
        Assert.Single(updated.Members);
        var request = Assert.Single(fixture.Requests);
        Assert.Equal(HttpMethod.Delete, request.Method);
        Assert.Null(request.Body);
        Assert.Equal($"/ledgers/{Ledger:D}/members/{Other.AccountId:D}", request.Path);
        Assert.Equal($"?revision={Other.Revision:D}", request.Query);
    }
    private static readonly MemberInfo Latest = new(Other.AccountId, "同じ名前", LedgerRole.Editor, Guid.NewGuid(), Guid.NewGuid());

    private static HttpResponseMessage Problem(string code, object? latest = null, string? field = null, int http = 409)
    {
        var body = new Dictionary<string, object?>
        {
            ["type"] = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#" + code,
            ["title"] = "競合",
            ["detail"] = "変更されています。",
            ["status"] = 409,
            ["extension"] = new { arbitrary = 7 }
        };
        if (latest is not null) body["latest"] = latest;
        if (field is not null) body["field"] = field;
        return new((HttpStatusCode)http)
        {
            Content = JsonContent.Create(body, mediaType: new("application/problem+json"), options: BusinessResponseJson.Options)
        };
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task RevisionConflictCarriesOnlyTargetMemberWithoutFetchingOrRetrying(bool delete, bool assigned)
    {
        var latest = Latest with { PersonId = assigned ? Latest.PersonId : null };
        using var fixture = new Fixture(_ => Problem("revision_conflict", latest));
        var error = await Assert.ThrowsAsync<ParticipantRequestException>(() => delete
            ? fixture.Api.ExcludeMemberAsync(Ledger, Other, Me)
            : fixture.Api.UpdateMemberAsync(Ledger, Other, LedgerRole.Editor, null, Me));
        Assert.Equal(latest, error.Latest);
        Assert.Single(fixture.Requests);
    }

    [Theory]
    [InlineData("old")]
    [InlineData("oldEdit")]
    [InlineData("another")]
    [InlineData("invalidName")]
    [InlineData("blankName")]
    [InlineData("longName")]
    [InlineData("invalidRole")]
    [InlineData("missingPerson")]
    [InlineData("emptyPerson")]
    [InlineData("emptyVersion")]
    [InlineData("sameVersion")]
    [InlineData("wrongType")]
    [InlineData("wrongField")]
    [InlineData("wrongStatus")]
    public async Task InvalidConflictCannotReplaceMemberOrVersion(string change)
    {
        var latest = JsonSerializer.SerializeToNode(Latest, BusinessResponseJson.Options)!.AsObject();
        var oldEdit = new { member = Other, personCandidates = Array.Empty<object>() };
        switch (change)
        {
            case "another":
                latest["accountId"] = Me;
                break;
            case "invalidName":
                latest["displayName"] = null;
                break;
            case "blankName":
                latest["displayName"] = " ";
                break;
            case "longName":
                latest["displayName"] = new string('x', 101);
                break;
            case "invalidRole":
                latest["role"] = "Owner";
                break;
            case "missingPerson":
                latest.Remove("personId");
                break;
            case "emptyPerson":
                latest["personId"] = Guid.Empty;
                break;
            case "emptyVersion":
                latest["revision"] = Guid.Empty;
                break;
            case "sameVersion":
                latest["revision"] = Other.Revision;
                break;
        }
        using var fixture = new Fixture(_ => change switch
        {
            "old" => Json(new { code = "revision_conflict", latest = oldEdit }, HttpStatusCode.Conflict),
            "oldEdit" => Problem("revision_conflict", oldEdit),
            "wrongType" => Problem("duplicate_name", field: "name"),
            "wrongField" => Problem("revision_conflict", latest, field: "personId"),
            "wrongStatus" => Problem("revision_conflict", latest, http: 429),
            _ => Problem("revision_conflict", latest)
        });
        await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.UpdateMemberAsync(Ledger, Other, LedgerRole.Editor, null, Me));
        Assert.Single(fixture.Requests);
    }

    [Theory]
    [InlineData("old")]
    [InlineData("latest")]
    [InlineData("missingField")]
    [InlineData("wrongField")]
    [InlineData("wrongStatus")]
    [InlineData("delete")]
    [InlineData("clear")]
    public async Task DuplicateAssignmentOnlyAppliesToAssigningPersonOnPatch(string change)
    {
        const string code = "person_already_assigned";
        using var fixture = new Fixture(_ => change switch
        {
            "old" => Json(new { code, field = "personId" }, HttpStatusCode.Conflict),
            "latest" => Problem(code, Latest, "personId"),
            "missingField" => Problem(code),
            "wrongField" => Problem(code, field: "role"),
            "wrongStatus" => Problem(code, field: "personId", http: 403),
            _ => Problem(code, field: "personId")
        });
        await Assert.ThrowsAsync<ApiConnectionException>(() => change == "delete"
            ? fixture.Api.ExcludeMemberAsync(Ledger, Other, Me)
            : fixture.Api.UpdateMemberAsync(Ledger, Other, LedgerRole.Editor, change == "clear" ? null : Guid.NewGuid(), Me));
        Assert.Single(fixture.Requests);
    }

    [Theory]
    [InlineData("revision_conflict", 409)]
    [InlineData("person_already_assigned", 409)]
    [InlineData("person_already_assigned", 429)]
    public async Task WrongParticipantProblemCannotEndInvitationIssuance(string code, int status)
    {
        using var fixture = new Fixture(_ => code == "revision_conflict" ? Problem(code, Latest) : Problem(code, field: "personId", http: status));
        var draft = new LedgerInvitationDraft();
        for (var attempt = 0; attempt < 2; attempt++)
            await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.CreateInvitationAsync(Ledger, draft));
        Assert.Equal(2, fixture.Requests.Count);
        Assert.All(fixture.Requests, request => Assert.Equal($"\"{draft.RequestId:D}\"", request.Key));
        Assert.Equal(fixture.Requests[0].Body, fixture.Requests[1].Body);
    }

    [Theory]
    [InlineData("self_role_change", 403, "selfPatch", false)]
    [InlineData("self_role_change", 403, "otherPatch", false)]
    [InlineData("self_exclusion", 403, "delete", false)]
    [InlineData("self_exclusion", 403, "selfPatch", false)]
    [InlineData("self_role_change", 404, "otherPatch", false)]
    [InlineData("self_exclusion", 429, "delete", false)]
    [InlineData("self_role_change", 409, "otherPatch", false)]
    [InlineData("self_role_change", 403, "selfPatch", true)]
    [InlineData("self_exclusion", 403, "delete", true)]
    [InlineData("self_exclusion", 429, "invitation", true)]
    [InlineData("self_role_change", 403, "invitation", false)]
    [InlineData("self_role_change", 429, "invitation", false)]
    public async Task ImpossibleSelfOperationRejectionsAreNotDefinite(string code, int status, string operation, bool old)
    {
        using var fixture = new Fixture(_ => old
            ? Json(new { code }, (HttpStatusCode)status)
            : new((HttpStatusCode)status)
            {
                Content = JsonContent.Create(new
                {
                    type = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#" + code,
                    status,
                    title = "禁止",
                    detail = "禁止されています。",
                    extension = new { extra = 1 }
                }, mediaType: new("application/problem+json"))
            });
        var draft = new LedgerInvitationDraft();
        var personId = Guid.NewGuid();
        for (var attempt = 0; attempt < 2; attempt++)
        {
            await Assert.ThrowsAsync<ApiConnectionException>(() => operation switch
            {
                "selfPatch" => (Task)fixture.Api.UpdateMemberAsync(Ledger, Own, Own.Role, personId, Me),
                "otherPatch" => fixture.Api.UpdateMemberAsync(Ledger, Other, LedgerRole.Editor, null, Me),
                "delete" => fixture.Api.ExcludeMemberAsync(Ledger, Other, Me),
                _ => fixture.Api.CreateInvitationAsync(Ledger, draft)
            });
        }
        Assert.Equal(2, fixture.Requests.Count);
        if (operation == "invitation")
            Assert.All(fixture.Requests, request => Assert.Equal($"\"{draft.RequestId:D}\"", request.Key));
        Assert.Equal(fixture.Requests[0].Body, fixture.Requests[1].Body);
        Assert.NotNull(fixture.Store.Current);
    }

    [Theory]
    [InlineData("self_role_change")]
    [InlineData("invitation_invalid")]
    public async Task KnownTypeTakesPrecedenceOverUnknownCodeExtensionAndBodylessForbiddenRemainsDefinite(string extensionCode)
    {
        using var fixture = new Fixture(request => request.Method == HttpMethod.Get
            ? new(HttpStatusCode.Forbidden)
            : new(HttpStatusCode.BadRequest)
            {
                Content = JsonContent.Create(new
                {
                    type = InputProblemResponse.Type,
                    status = 400,
                    title = "入力不正",
                    detail = "入力不正です。",
                    code = extensionCode
                }, mediaType: new("application/problem+json"))
            });
        var refusal = await Assert.ThrowsAsync<ParticipantRequestException>(() => fixture.Api.ListMembersAsync(Ledger, Me));
        Assert.Equal(HttpStatusCode.Forbidden, refusal.StatusCode);
        var input = await Assert.ThrowsAsync<ParticipantRequestException>(() => fixture.Api.UpdateMemberAsync(Ledger, Other, LedgerRole.Editor, null, Me));
        Assert.Equal("invalid_input", input.Code);
    }

    [Theory]
    [InlineData(false, "personId")]
    [InlineData(true, null)]
    public async Task OnlySinglePersonInputErrorIdentifiesPersonField(bool multiple, string? field)
    {
        var errors = new Dictionary<string, string[]> { ["personId"] = ["入力不正です。"] };
        if (multiple)
            errors.Add("role", ["入力不正です。"]);
        using var fixture = new Fixture(_ => new(HttpStatusCode.BadRequest)
        {
            Content = JsonContent.Create(new { type = InputProblemResponse.Type, status = 400, title = "入力不正", detail = "入力不正", errors },
                mediaType: new("application/problem+json"))
        });
        var error = await Assert.ThrowsAsync<ParticipantRequestException>(() =>
            fixture.Api.UpdateMemberAsync(Ledger, Other, LedgerRole.Editor, Guid.NewGuid(), Me));
        Assert.Equal("invalid_input", error.Code);
        Assert.Equal(field, error.Field);
        Assert.Single(fixture.Requests);
    }

    [Fact]
    public async Task NormalForbiddenReportsDenialWithoutPrivateContext()
    {
        using var f = new Fixture(_ => ForbiddenProblemResponse.Create());
        var error = await Assert.ThrowsAsync<ParticipantRequestException>(() => f.Api.ListMembersAsync(Ledger, Me));
        Assert.Equal(HttpStatusCode.Forbidden, error.StatusCode);
        Assert.Equal("forbidden", error.Code);
        Assert.Null(error.Field);
        Assert.Single(f.Requests);
    }
    [Theory]
    [InlineData(400, "invalid_input", "role")]
    [InlineData(409, "person_already_assigned", "personId")]
    [InlineData(429, null, null)]
    public async Task ConstraintsAndRateLimitAreTypedWithoutLosingAuthentication(int status, string? code, string? field)
    {
        using var fixture = new Fixture(_ => status == 400 ? InputProblemResponse.Create(field) : status == 409 ? Problem(code!, field: field) : Json(new { code, field }, (HttpStatusCode)status));
        var error = await Assert.ThrowsAsync<ParticipantRequestException>(() => fixture.Api.UpdateMemberAsync(Ledger, Other, LedgerRole.Editor, Guid.NewGuid(), Me));
        Assert.Equal((HttpStatusCode)status, error.StatusCode);
        Assert.Equal(code, error.Code); Assert.Equal(field, error.Field);
        Assert.NotNull(fixture.Store.Current);
        Assert.Single(fixture.Requests);
    }
    [Theory]
    [InlineData("invitation_used")]
    [InlineData("invitation_revoked")]
    [InlineData("invitation_expired")]
    public async Task InvitationStateProblemRequiresReplayOrReplacement(string code)
    {
        using var fixture = new Fixture(_ => Problem(code));
        var draft = new LedgerInvitationDraft();
        await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.CreateInvitationAsync(Ledger, draft));
        var error = await Assert.ThrowsAsync<ParticipantRequestException>(() =>
            fixture.Api.CreateInvitationAsync(Ledger, draft, default, null, replay: true));
        Assert.Equal(code, error.Code);
        Assert.Equal(HttpStatusCode.Conflict, error.StatusCode);
        Assert.Equal(2, fixture.Requests.Count);
        Assert.All(fixture.Requests, request => Assert.Equal($"\"{draft.RequestId:D}\"", request.Key));
        Assert.Equal(fixture.Requests[0].Body, fixture.Requests[1].Body);
        var replacement = new LedgerInvitationDraft(Invitation.InvitationId);
        var first = await Assert.ThrowsAsync<ParticipantRequestException>(() => fixture.Api.CreateInvitationAsync(Ledger, replacement));
        Assert.Equal(code, first.Code);
        Assert.Equal(HttpStatusCode.Conflict, first.StatusCode);
    }

    [Theory]
    [InlineData("invitation_used", 400)]
    [InlineData("invitation_revoked", 403)]
    [InlineData("invitation_expired", 404)]
    [InlineData("invitation_used", 429)]
    [InlineData("invitation_revoked", 422)]
    [InlineData("invitation_expired", 503)]
    public async Task InvitationStateProblemCannotBeBoundaryOrOtherStatus(string code, int status)
    {
        using var fixture = new Fixture(_ => Problem(code, http: status));
        await Assert.ThrowsAsync<ApiConnectionException>(() =>
            fixture.Api.CreateInvitationAsync(Ledger, new(), default, null, replay: true));
    }

    [Theory]
    [InlineData(400, false)]
    [InlineData(403, false)]
    [InlineData(404, false)]
    [InlineData(409, false)]
    [InlineData(422, false)]
    [InlineData(429, false)]
    [InlineData(503, false)]
    [InlineData(403, true)]
    [InlineData(404, true)]
    [InlineData(429, true)]
    public async Task InvitationInvalidCannotBeDefiniteForWindowsOperations(int status, bool old)
    {
        using var fixture = new Fixture(_ => old
            ? Json(new { code = "invitation_invalid" }, (HttpStatusCode)status)
            : new((HttpStatusCode)status)
            {
                Content = JsonContent.Create(new
                {
                    type = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#invitation_invalid",
                    title = "招待不明", detail = "招待を確認できません。", status = 404
                }, mediaType: new("application/problem+json"))
            });
        var draft = new LedgerInvitationDraft();
        await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.CreateInvitationAsync(Ledger, draft));
        await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.CreateInvitationAsync(Ledger, draft, default, null, replay: true));
        await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.ListInvitationsAsync(Ledger));
        await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.CancelLedgerInvitationAsync(Ledger, Invitation.InvitationId));
        await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.UpdateMemberAsync(Ledger, Other, LedgerRole.Editor, null, Me));
        Assert.Equal(5, fixture.Requests.Count);
        Assert.All(fixture.Requests.Take(2), request => Assert.Equal($"\"{draft.RequestId:D}\"", request.Key));
        Assert.Equal(fixture.Requests[0].Body, fixture.Requests[1].Body);
        Assert.NotNull(fixture.Store.Current);
    }

    [Theory]
    [InlineData("field")]
    [InlineData("latest")]
    [InlineData("errors")]
    [InlineData("permissions")]
    [InlineData("title")]
    [InlineData("detail")]
    [InlineData("status")]
    [InlineData("type")]
    [InlineData("old")]
    [InlineData("media")]
    [InlineData("innerStatus")]
    public async Task MalformedInvitationStateProblemCannotEndReplay(string defect)
    {
        using var fixture = new Fixture(_ =>
        {
            var data = new Dictionary<string, object?>
            {
                ["type"] = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#invitation_used",
                ["title"] = "競合", ["detail"] = "使用済み", ["status"] = 409
            };
            if (defect == "old")
                return Json(new { code = "invitation_used" }, HttpStatusCode.Conflict);
            if (defect == "innerStatus") data["status"] = 400;
            else if (defect != "media") data[defect] = null;
            return new(HttpStatusCode.Conflict)
            {
                Content = JsonContent.Create(data, mediaType: new(defect == "media" ? "application/json" : "application/problem+json"))
            };
        });
        await Assert.ThrowsAsync<ApiConnectionException>(() =>
            fixture.Api.CreateInvitationAsync(Ledger, new(), default, null, replay: true));
    }

    [Theory]
    [InlineData("\"extension\":{\"key\":1,\"key\":2}")]
    [InlineData("\"extension\":\"\\ud800\"")]
    public async Task InvitationStateProblemRejectsInvalidJsonExtensions(string extension)
    {
        const string prefix = """{"type":"https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#invitation_used","status":409,"title":"競合","detail":"使用済み",""";
        using var fixture = new Fixture(_ => new(HttpStatusCode.Conflict)
        {
            Content = new StringContent(prefix + extension + "}", System.Text.Encoding.UTF8, "application/problem+json")
        });
        await Assert.ThrowsAsync<ApiConnectionException>(() =>
            fixture.Api.CreateInvitationAsync(Ledger, new(), default, null, replay: true));
    }

    [Fact]
    public async Task BodylessRateLimitRemainsDefiniteForInvitationIssuance()
    {
        using var fixture = new Fixture(_ => new(HttpStatusCode.TooManyRequests));
        var error = await Assert.ThrowsAsync<ParticipantRequestException>(() =>
            fixture.Api.CreateInvitationAsync(Ledger, new()));
        Assert.Equal(HttpStatusCode.TooManyRequests, error.StatusCode);
    }

    [Theory]
    [InlineData("invitation_used")]
    [InlineData("invitation_revoked")]
    [InlineData("invitation_expired")]
    public async Task InvitationStateProblemCannotBeReceivedByOtherOperations(string code)
    {
        using var fixture = new Fixture(_ => Problem(code));
        await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.ListInvitationsAsync(Ledger));
        await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.CancelLedgerInvitationAsync(Ledger, Invitation.InvitationId));
        await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.UpdateMemberAsync(Ledger, Other, LedgerRole.Editor, null, Me));
        Assert.Equal(3, fixture.Requests.Count);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task InvitationIssueRetainsRequestContentAndReadsActualSuccessStatus(bool replacement, bool alreadyIssued)
    {
        var count = 0;
        var draft = new LedgerInvitationDraft(replacement ? Guid.NewGuid() : null);
        using var fixture = new Fixture(_ => ++count == 1 ? new(HttpStatusCode.ServiceUnavailable) :
            Json(new LedgerInvitationIssueResult([Invitation], Invitation.InvitationId, alreadyIssued ? null : IssuedUrl),
                alreadyIssued ? HttpStatusCode.OK : HttpStatusCode.Created));
        await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.CreateInvitationAsync(Ledger, draft));
        var issued = await fixture.Api.CreateInvitationAsync(Ledger, draft, default, null, replay: true);
        Assert.Equal(Invitation, Assert.Single(issued.Invitations));
        Assert.Equal(Invitation.InvitationId, issued.InvitationId);
        Assert.Equal(alreadyIssued ? null : IssuedUrl, issued.Url);
        Assert.DoesNotContain(IssuedUrl, issued.ToString());
        Assert.Equal(fixture.Requests[0].Body, fixture.Requests[1].Body);
        using var body = JsonDocument.Parse(fixture.Requests[1].Body!);
        if (draft.ReplaceInvitationId is Guid replaced)
        {
            Assert.Single(body.RootElement.EnumerateObject());
            Assert.Equal(replaced.ToString("D"), body.RootElement.GetProperty("replaceInvitationId").GetString());
        }
        else
            Assert.Empty(body.RootElement.EnumerateObject());
        Assert.All(fixture.Requests, request => Assert.Equal($"\"{draft.RequestId:D}\"", request.Key));
        Assert.NotEqual(draft.RequestId, new LedgerInvitationDraft().RequestId);
        Assert.Equal(2, fixture.Requests.Count);
    }

    [Fact]
    public async Task ExistingInvitationHasNoCopyableUrlAndCancellationUsesResponseList()
    {
        // 未知拡張は無視し、一覧から後日URLを取得できるDTOは返さない。
        using var fixture = new Fixture(request => request.Method == HttpMethod.Get
            ? Json(new { invitations = new[] { new { Invitation.InvitationId, Invitation.CreatedAtUtc, Invitation.ExpiresAtUtc, url = IssuedUrl } } })
            : Json(new LedgerInvitationsInfo([])));
        var row = Assert.Single((await fixture.Api.ListInvitationsAsync(Ledger)).Invitations);
        Assert.Equal(Invitation, row);
        Assert.DoesNotContain(IssuedUrl, JsonSerializer.Serialize(row));
        Assert.Empty((await fixture.Api.CancelLedgerInvitationAsync(Ledger, Invitation.InvitationId)).Invitations);
        Assert.Equal(2, fixture.Requests.Count);
        Assert.Equal($"/ledgers/{Ledger:D}/invitations", fixture.Requests[0].Path);
        Assert.Equal($"/ledgers/{Ledger:D}/invitations/{Invitation.InvitationId:D}", fixture.Requests[1].Path);
        Assert.Null(fixture.Requests[1].Body);
    }

    [Theory]
    [InlineData("missingUrl")]
    [InlineData("nullUrl201")]
    [InlineData("url200")]
    [InlineData("wrongTypeUrl")]
    [InlineData("missingIssuedId")]
    [InlineData("emptyIssuedId")]
    [InlineData("missingIssuedRow")]
    [InlineData("duplicateRow")]
    [InlineData("oldRowRetained")]
    [InlineData("wrongExpiry")]
    [InlineData("notUtc")]
    [InlineData("missingOffset")]
    [InlineData("missingList")]
    [InlineData("wrongList")]
    [InlineData("duplicateKey")]
    [InlineData("invalidUnicodeExtension")]
    [InlineData("wrongMedia")]
    [InlineData("wrongCharset")]
    [InlineData("wrongStatus")]
    public async Task InvalidIssueResponseIsUncertainAndCanBeRetriedWithTheSameTargetAndKey(string defect)
    {
        var draft = new LedgerInvitationDraft(Guid.NewGuid());
        var data = JsonSerializer.SerializeToNode(new LedgerInvitationIssueResult([Invitation], Invitation.InvitationId, IssuedUrl),
            BusinessResponseJson.Options)!.AsObject();
        var list = data["invitations"]!.AsArray();
        var row = list[0]!.AsObject();
        var status = HttpStatusCode.Created;
        switch (defect)
        {
            case "missingUrl":
                data.Remove("url");
                break;
            case "nullUrl201":
                data["url"] = null;
                break;
            case "url200":
                status = HttpStatusCode.OK;
                break;
            case "wrongTypeUrl":
                data["url"] = 1;
                break;
            case "missingIssuedId":
                data.Remove("invitationId");
                break;
            case "emptyIssuedId":
                data["invitationId"] = Guid.Empty.ToString();
                break;
            case "missingIssuedRow":
                list.Clear();
                break;
            case "duplicateRow":
                list.Add(row.DeepClone());
                break;
            case "oldRowRetained":
                data["invitationId"] = draft.ReplaceInvitationId!.Value.ToString();
                row["invitationId"] = draft.ReplaceInvitationId.Value.ToString();
                break;
            case "wrongExpiry":
                row["expiresAtUtc"] = row["createdAtUtc"]!.DeepClone();
                break;
            case "notUtc":
                row["createdAtUtc"] = "2020-01-01T10:00:00+09:00";
                break;
            case "missingOffset":
                row["createdAtUtc"] = "2020-01-01T10:00:00";
                break;
            case "missingList":
                data.Remove("invitations");
                break;
            case "wrongList":
                data["invitations"] = "bad";
                break;
            case "wrongStatus":
                status = HttpStatusCode.Accepted;
                break;
        }
        var json = data.ToJsonString();
        if (defect == "duplicateKey")
            json = "{\"url\":null," + json[1..];
        if (defect == "invalidUnicodeExtension")
            json = "{\"extension\":\"\\uD800\"," + json[1..];
        var writes = 0;
        using var fixture = new Fixture(_ =>
        {
            if (++writes == 2)
                return Json(new LedgerInvitationIssueResult([Invitation], Invitation.InvitationId, null));
            var content = new StringContent(json, Encoding.UTF8, defect == "wrongMedia" ? "text/plain" : "application/json");
            if (defect == "wrongCharset")
                content.Headers.ContentType!.CharSet = "us-ascii";
            return new(status) { Content = content };
        });
        await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.CreateInvitationAsync(Ledger, draft));
        var result = await fixture.Api.CreateInvitationAsync(Ledger, draft, default, null, replay: true);
        Assert.Null(result.Url);
        Assert.Equal(Invitation.InvitationId, result.InvitationId);
        Assert.Equal(fixture.Requests[0], fixture.Requests[1]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InvitationListRejectsWrongApiOrder(bool tied)
    {
        var first = Invitation with { InvitationId = Guid.Parse("10000000-0000-0000-0000-000000000000") };
        var second = Invitation with { InvitationId = Guid.Parse("20000000-0000-0000-0000-000000000000"),
            CreatedAtUtc = tied ? first.CreatedAtUtc : first.CreatedAtUtc.AddHours(1) };
        using var fixture = new Fixture(_ => Json(new LedgerInvitationsInfo([second, first])));
        await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.ListInvitationsAsync(Ledger));
        using var proper = new Fixture(_ => Json(new LedgerInvitationsInfo([first, second])));
        Assert.Equal(new[] { first, second }, (await proper.Api.ListInvitationsAsync(Ledger)).Invitations);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task InvitationReadAndCancelRequire200AndJson(bool cancel, bool wrongMedia)
    {
        using var fixture = new Fixture(_ => new(wrongMedia ? HttpStatusCode.OK : HttpStatusCode.Created)
        {
            Content = new StringContent("""{"invitations":[]}""", Encoding.UTF8, wrongMedia ? "text/plain" : "application/json")
        });
        await Assert.ThrowsAsync<ApiConnectionException>(() => cancel
            ? fixture.Api.CancelLedgerInvitationAsync(Ledger, Invitation.InvitationId)
            : fixture.Api.ListInvitationsAsync(Ledger));
    }

    [Fact]
    public async Task CancelResponseCannotStillContainTheTarget()
    {
        using var fixture = new Fixture(_ => Json(new LedgerInvitationsInfo([Invitation])));
        await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.CancelLedgerInvitationAsync(Ledger, Invitation.InvitationId));
    }

    [Theory]
    [InlineData("duplicateAccount")]
    [InlineData("duplicatePerson")]
    [InlineData("empty")]
    [InlineData("missingSelf")]
    [InlineData("selfNotFirst")]
    [InlineData("notAdmin")]
    [InlineData("missingAccount")]
    [InlineData("missingDisplayName")]
    [InlineData("missingRole")]
    [InlineData("missingPerson")]
    [InlineData("missingRevision")]
    [InlineData("nullMember")]
    [InlineData("blankName")]
    [InlineData("role")]
    [InlineData("revision")]
    [InlineData("person")]
    public async Task InvalidMemberPayloadIsRejected(string change)
    {
        var json = JsonSerializer.SerializeToNode(Members, BusinessResponseJson.Options)!;
        var rows = json["members"]!.AsArray();
        var member = rows[0]!.AsObject();
        switch (change)
        {
            case "duplicateAccount":
                rows.Add(member.DeepClone());
                break;
            case "duplicatePerson":
                member["personId"] = Me;
                rows[1]!["personId"] = Me;
                break;
            case "empty":
                rows.Clear();
                break;
            case "missingSelf":
                rows.RemoveAt(0);
                break;
            case "selfNotFirst":
                rows.RemoveAt(0);
                rows.Add(member);
                break;
            case "notAdmin":
                member["role"] = "Viewer";
                break;
            case "missingAccount":
                member.Remove("accountId");
                break;
            case "missingDisplayName":
                member.Remove("displayName");
                break;
            case "missingRole":
                member.Remove("role");
                break;
            case "missingPerson":
                member.Remove("personId");
                break;
            case "missingRevision":
                member.Remove("revision");
                break;
            case "nullMember":
                rows[0] = null;
                break;
            case "blankName":
                member["displayName"] = " ";
                break;
            case "role":
                member["role"] = "Owner";
                break;
            case "revision":
                member["revision"] = Guid.Empty;
                break;
            case "person":
                member["personId"] = "invalid";
                break;
        }
        using var fixture = new Fixture(_ => Json(json));
        await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.ListMembersAsync(Ledger, Me));
        Assert.Single(fixture.Requests);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WrongTargetInSuccessCannotConfirmMemberWriteOrInvalidatePermissions(bool exclude)
    {
        using var fixture = new Fixture(_ => Json(exclude ? Members : new MembersInfo([Own])));
        var personId = Guid.NewGuid();
        var ledger = new LedgerInfo(Ledger, "家計簿", LedgerRole.Admin, Guid.NewGuid(), personId);
        fixture.Api.Masters.Activate(fixture.Api.Masters.Capture(), ledger, default);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            await Assert.ThrowsAsync<ApiConnectionException>(() => exclude
                ? fixture.Api.ExcludeMemberAsync(Ledger, Other, Me)
                : fixture.Api.UpdateMemberAsync(Ledger, Other, LedgerRole.Editor, personId, Me));
            Assert.Equal(new PeoplePermissions(LedgerRole.Admin, personId), fixture.Api.Masters.Permissions(Ledger));
        }
        Assert.Equal(2, fixture.Requests.Count);
        Assert.Equal(fixture.Requests[0], fixture.Requests[1]);
        Assert.Equal(exclude ? HttpMethod.Delete : HttpMethod.Patch, fixture.Requests[0].Method);
    }

    [Theory]
    [InlineData("get")]
    [InlineData("patch")]
    [InlineData("delete")]
    public async Task AllMemberOperationsIgnoreValidUnknownAndOldPermissionFields(string operation)
    {
        var json = JsonSerializer.SerializeToNode(new MembersInfo([Own]), BusinessResponseJson.Options)!;
        json["currentAccountId"] = Other.AccountId;
        json["currentRole"] = "Viewer";
        var row = json["members"]![0]!;
        row["personName"] = 42;
        row["personDisplayOrder"] = -1;
        row["joinedAtUtc"] = "unused";
        row["extra"] = new JsonObject { ["nested"] = true };
        using var fixture = new Fixture(_ => Json(json));
        var result = await CallMembersAsync(fixture, operation);
        Assert.Equal(Own, Assert.Single(result.Members));
        Assert.Single(fixture.Requests);
    }

    public static IEnumerable<object[]> InvalidSuccesses() =>
        from operation in new[] { "get", "patch", "delete" }
        from defect in new[] { "status", "missingMedia", "wrongMedia", "charset", "bom", "utf8", "duplicate", "keyUnicode", "valueUnicode" }
        select new object[] { operation, defect };

    [Theory]
    [MemberData(nameof(InvalidSuccesses))]
    public async Task AllMemberOperationsRejectMalformedSuccessWithoutRepeatingRequest(string operation, string defect)
    {
        var valid = JsonSerializer.Serialize(new MembersInfo([Own]), BusinessResponseJson.Options);
        var prefix = valid[..^1] + ",\"extra\":[{";
        byte[] bytes = defect switch
        {
            "bom" => [0xef, 0xbb, 0xbf, .. Encoding.UTF8.GetBytes(valid)],
            "utf8" => [.. Encoding.UTF8.GetBytes(prefix + "\"text\":\""), 0xff, .. "\"}]}"u8.ToArray()],
            "duplicate" => Encoding.UTF8.GetBytes(prefix + """ "x":1,"x":2}]}"""),
            "keyUnicode" => Encoding.UTF8.GetBytes(prefix + """ "\ud800":1}]}"""),
            "valueUnicode" => Encoding.UTF8.GetBytes(prefix + """ "text":"\ud800"}]}"""),
            _ => Encoding.UTF8.GetBytes(valid)
        };
        using var fixture = new Fixture(_ =>
        {
            var content = new ByteArrayContent(bytes);
            content.Headers.ContentType = defect switch
            {
                "missingMedia" => null,
                "wrongMedia" => new("application/problem+json"),
                "charset" => MediaTypeHeaderValue.Parse("application/json; charset=utf-16"),
                _ => new("application/json")
            };
            return new(defect == "status" ? HttpStatusCode.Accepted : HttpStatusCode.OK) { Content = content };
        });
        await Assert.ThrowsAsync<ApiConnectionException>(() => CallMembersAsync(fixture, operation));
        Assert.Single(fixture.Requests);
        Assert.NotNull(fixture.Store.Current);
    }

    private static Task<MembersInfo> CallMembersAsync(Fixture fixture, string operation) => operation switch
    {
        "get" => fixture.Api.ListMembersAsync(Ledger, Me),
        "patch" => fixture.Api.UpdateMemberAsync(Ledger, Own, Own.Role, null, Me),
        "delete" => fixture.Api.ExcludeMemberAsync(Ledger, Other, Me),
        _ => throw new ArgumentOutOfRangeException(nameof(operation))
    };

    [Theory]
    [InlineData("https://other.example/ledger-invitation#token=")]
    [InlineData("http://synthetic-api.example/ledger-invitation#token=")]
    [InlineData("https://synthetic-api.example/auth/enroll#token=")]
    [InlineData("https://synthetic-api.example/ledger-invitation?token=secret#token=")]
    [InlineData("https://user@synthetic-api.example/ledger-invitation#token=")]
    public async Task InvitationCannotCopyForeignOriginOrAccountRegistrationLink(string prefix)
    {
        using var fixture = new Fixture(_ => Json(new LedgerInvitationIssueResult([Invitation], Invitation.InvitationId, prefix + new string('S', 43)),
            HttpStatusCode.Created));
        await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.CreateInvitationAsync(Ledger, new()));
    }
    [Fact]
    public async Task TokenRefreshRetainsMemberWriteAndNeverRequestsAccountEnrollment()
    {
        var first = true;
        using var fixture = new Fixture(request => request.RequestUri!.AbsolutePath == "/connect/token"
            ? Json(new { access_token = "new", refresh_token = "new-refresh", token_type = "Bearer", expires_in = 900 })
            : first ? Reject() : Json(Members));
        HttpResponseMessage Reject() { first = false; return new(HttpStatusCode.Unauthorized); }
        await fixture.Api.UpdateMemberAsync(Ledger, Other, LedgerRole.Editor, null, Me);
        Assert.Equal(fixture.Requests[0].Body, fixture.Requests[2].Body);
        Assert.All(fixture.Requests, request => Assert.DoesNotContain("enrollment", request.Path));
    }

    private static HttpResponseMessage Json(object data, HttpStatusCode status = HttpStatusCode.OK) => new(status) { Content = JsonContent.Create(data, options: BusinessResponseJson.Options) };
    private sealed class Fixture : IDisposable
    {
        private readonly HttpClient http;
        internal PeopleClientTests.Store Store { get; } = new();
        internal List<(HttpMethod Method, string Path, string? Body, string Query, string? Key)> Requests { get; } = [];
        internal MonetailApiClient Api { get; }
        internal Fixture(Func<HttpRequestMessage, HttpResponseMessage> respond)
        {
            var endpoint = ApiEndpoint.Parse("https://synthetic-api.example");
            http = new(new Handler(request =>
            {
                Requests.Add((request.Method, request.RequestUri!.AbsolutePath, request.Content?.ReadAsStringAsync().GetAwaiter().GetResult(), request.RequestUri.Query, request.Headers.TryGetValues("Idempotency-Key", out var keys) ? keys.Single() : null));
                return respond(request);
            }));
            Api = new MonetailApiClient(new(new AuthenticationApiClient(endpoint, http, "monetail-windows"), endpoint, Store), http);
        }
        public void Dispose() => http.Dispose();
    }
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> action) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => Task.FromResult(action(request));
    }
}
