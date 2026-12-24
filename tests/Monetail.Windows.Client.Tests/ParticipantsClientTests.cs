using Monetail.Domain.Ledgers;
using Monetail.Windows.Authentication;
using System.Net;
using System.Net.Http.Json;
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
    private static readonly MemberInfo Own = new(Me, "同じ名前", LedgerRole.Admin, null, null, null, DateTimeOffset.UtcNow, Guid.NewGuid());
    private static readonly MemberInfo Other = new(Guid.NewGuid(), "同じ名前", LedgerRole.Viewer, null, null, null, DateTimeOffset.UtcNow.AddDays(-1), Guid.NewGuid());
    private static readonly MembersInfo Members = new([Own, Other], Me, LedgerRole.Admin);
    private static readonly MemberEditInfo Edit = new(Other, [new(Guid.NewGuid(), "使用中の人物", false), new(Guid.NewGuid(), "未使用", true)]);
    private static readonly LedgerInvitationInfo Invitation = new(Guid.NewGuid(), "https://synthetic-api.example/ledger-invitation#token=" + new string('S', 43), DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(7));

    [Fact]
    public async Task ListPreservesServerOrderAndDistinguishesSameNamesByAccountId()
    {
        var reversed = Members with { Members = [Other, Own] };
        using var fixture = new Fixture(_ => Json(reversed));
        var list = await fixture.Api.ListMembersAsync(Ledger);
        Assert.Equal(new[] { Other.AccountId, Me }, list.Members.Select(row => row.AccountId));
        Assert.Equal(2, list.Members.Count(row => row.DisplayName == "同じ名前"));
        Assert.Single(fixture.Requests);
    }
    [Fact]
    public async Task EditReadsMemberAndDisabledPersonCandidatesInOneRequest()
    {
        using var fixture = new Fixture(_ => Json(Edit));
        var edit = await fixture.Api.GetMemberEditAsync(Ledger, Other.AccountId);
        Assert.Equal(Other, edit.Member);
        Assert.False(edit.PersonCandidates[0].IsSelectable);
        Assert.True(edit.PersonCandidates[1].IsSelectable);
        Assert.EndsWith($"/members/{Other.AccountId:D}/edit", Assert.Single(fixture.Requests).Path);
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
        Assert.Equal(member.Revision, body.RootElement.GetProperty("revision").GetGuid());
        Assert.Equal(JsonValueKind.Null, body.RootElement.GetProperty("personId").ValueKind);
        Assert.Equal(!self, body.RootElement.TryGetProperty("role", out _));
        Assert.EndsWith(member.AccountId.ToString("D"), request.Path);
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
        Assert.Equal($"?revision={Other.Revision:D}", request.Query);
    }
    private static readonly MemberConflictInfo Latest = new(Other.AccountId, "同じ名前", LedgerRole.Editor, Guid.NewGuid(), Guid.NewGuid());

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
            "old" => Json(new { code = "revision_conflict", latest = Edit }, HttpStatusCode.Conflict),
            "oldEdit" => Problem("revision_conflict", Edit),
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
        var refusal = await Assert.ThrowsAsync<ParticipantRequestException>(() => fixture.Api.ListMembersAsync(Ledger));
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

    [Theory]
    [InlineData(403, "Editor")]
    [InlineData(404, null)]
    [InlineData(404, "Admin")]
    public async Task PermissionFailureCarriesCurrentContextWithoutAnotherRequest(int status, string? role)
    {
        using var fixture = new Fixture(_ => Json(new { code = "forbidden", permissions = new { currentRole = role, myPersonId = (Guid?)null } }, (HttpStatusCode)status));
        var error = await Assert.ThrowsAsync<ParticipantRequestException>(() => fixture.Api.ListMembersAsync(Ledger));
        Assert.Equal(role, error.Permissions!.CurrentRole?.ToString());
        Assert.Null(error.Latest);
        Assert.Single(fixture.Requests);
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
    public async Task InvitationStateProblemRequiresReplay(string code)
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

    [Fact]
    public async Task FailedInvitationCreationReusesRequestIdAndSuccessDoesNotFetchListAgain()
    {
        var count = 0;
        using var fixture = new Fixture(_ => ++count == 1 ? new(HttpStatusCode.ServiceUnavailable) : Json(new { invitation = Invitation, invitations = new[] { Invitation } }));
        var draft = new LedgerInvitationDraft();
        await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.CreateInvitationAsync(Ledger, draft));
        Assert.Equal(Invitation, Assert.Single((await fixture.Api.CreateInvitationAsync(Ledger, draft)).Invitations));
        Assert.Equal(fixture.Requests[0].Body, fixture.Requests[1].Body);
        Assert.Equal("{}", fixture.Requests[1].Body);
        Assert.All(fixture.Requests, request => Assert.Equal($"\"{draft.RequestId:D}\"", request.Key));
        Assert.NotEqual(draft.RequestId, new LedgerInvitationDraft().RequestId);
        Assert.Equal(2, fixture.Requests.Count);
    }
    [Fact]
    public async Task ExistingInvitationCanBeCopiedAndCancellationUsesResponseList()
    {
        using var fixture = new Fixture(request => request.Method == HttpMethod.Get ? Json(new LedgerInvitationsInfo([Invitation])) : Json(new LedgerInvitationsInfo([])));
        Assert.Equal(Invitation.Url, Assert.Single((await fixture.Api.ListInvitationsAsync(Ledger)).Invitations).Url);
        Assert.Empty((await fixture.Api.CancelLedgerInvitationAsync(Ledger, Invitation.InvitationId)).Invitations);
        Assert.DoesNotContain("#token=", Invitation.ToString());
        Assert.DoesNotContain(Invitation.Url, Invitation.ToString());
        Assert.Equal(2, fixture.Requests.Count);
        Assert.All(fixture.Requests, request => Assert.DoesNotContain("token=", request.Path));
    }
    [Theory]
    [InlineData("duplicate")]
    [InlineData("missingSelf")]
    [InlineData("missingDisplayName")]
    [InlineData("nullDisplayName")]
    [InlineData("role")]
    [InlineData("revision")]
    [InlineData("person")]
    [InlineData("date")]
    public async Task InvalidMemberPayloadIsRejected(string change)
    {
        var json = JsonSerializer.SerializeToNode(Members, BusinessResponseJson.Options)!;
        var member = json["members"]![0]!;
        switch (change)
        {
            case "duplicate": json["members"]!.AsArray().Add(member.DeepClone()); break;
            case "missingSelf": json["currentAccountId"] = Guid.NewGuid(); break;
            case "missingDisplayName": member.AsObject().Remove("displayName"); break;
            case "nullDisplayName": member["displayName"] = null; break;
            case "role": member["role"] = "Owner"; break;
            case "revision": member["revision"] = Guid.Empty; break;
            case "person": member["personId"] = Guid.NewGuid(); break;
            case "date": member["joinedAtUtc"] = "invalid"; break;
        }
        using var fixture = new Fixture(_ => Json(json));
        await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.ListMembersAsync(Ledger));
    }
    [Theory]
    [InlineData("https://other.example/ledger-invitation#token=")]
    [InlineData("http://synthetic-api.example/ledger-invitation#token=")]
    [InlineData("https://synthetic-api.example/auth/enroll#token=")]
    [InlineData("https://synthetic-api.example/ledger-invitation?token=secret#token=")]
    [InlineData("https://user@synthetic-api.example/ledger-invitation#token=")]
    public async Task InvitationCannotCopyForeignOriginOrAccountRegistrationLink(string prefix)
    {
        using var fixture = new Fixture(_ => Json(new LedgerInvitationsInfo([Invitation with { Url = prefix + new string('S', 43) }])));
        await Assert.ThrowsAsync<ApiConnectionException>(() => fixture.Api.ListInvitationsAsync(Ledger));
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
