using Monetail.Domain.Masters;
using Monetail.Domain.Ledgers;
using Monetail.Windows.Authentication;
using System.Net;
using System.Net.Http.Json;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Management;
using Xunit;
using static Monetail.Windows.Presentation.Tests.ManagementTestContext;

namespace Monetail.Windows.Presentation.Tests;

public sealed class ManagementFeatureViewModelTests
{
    private static readonly CategoryInfo Category = new(Guid.NewGuid(), "食品", IncomeExpenseKind.Expense, "ReducedFood", null, null, Guid.NewGuid());
    private static readonly CategoriesInfo Categories = new([Category], Guid.NewGuid());

    [Fact]
    public async Task UsedCategoryRetainsSelectionAndUnsavedValuesAndShowsReasonAtIncomeField()
    {
        using var fixture = new ManagementTestContext(_ => new(HttpStatusCode.Conflict)
        {
            Content = new StringContent("""{"type":"https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#category_income_expense_conflict","title":"競合","status":409,"detail":"内部の文言","field":"incomeExpense"}""", System.Text.Encoding.UTF8, "application/problem+json")
        });
        using var model = new CategoriesManagementViewModel(fixture.Context);
        model.Apply(Categories);
        model.Selected = model.Rows.Single();
        await model.EditCommand.ExecuteAsync(null);
        model.Name = "未保存";
        model.Income = "Income";
        model.Tax = "Standard";
        Assert.False(await model.SaveEditorAsync(null, null));
        Assert.Same(Category, model.Selected?.Category);
        Assert.Same(Category, model.Editing);
        Assert.False(model.HasRowConflict);
        Assert.Equal(("未保存", "Income", "Standard"), (model.Name, model.Income, model.Tax));
        Assert.Contains("使用済み", model.IncomeError);
        Assert.Null(model.TaxError);
        Assert.Null(model.SaveError);
        Assert.True(model.CanSave);
        Assert.Single(fixture.Requests);
        Assert.Equal(0, fixture.PermissionReads);
    }

    [Theory]
    [InlineData("person", null)] [InlineData("person", "validFrom")] [InlineData("person", "validTo")]
    [InlineData("category", null)] [InlineData("category", "validFrom")] [InlineData("category", "validTo")]
    [InlineData("payment", null)] [InlineData("payment", "validFrom")] [InlineData("payment", "validTo")]
    public async Task MasterReferenceAndPeriodConflictsKeepTargetAndEditor(string kind, string? field)
    {
        var owner = Guid.NewGuid();
        var person = new PersonInfo(owner, "本人", null, null, Guid.NewGuid());
        var payment = new PaymentMethodInfo(Guid.NewGuid(), owner, "現金", null, null, Guid.NewGuid());
        var code = field is null ? "referenced" : "period_conflict";
        var body = $$"""{"type":"https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#{{code}}","title":"競合","status":409,"detail":"内部の文言"{{(field is null ? "" : ",\"field\":\"" + field + "\"")}}}""";
        using var fixture = new ManagementTestContext(_ => new(HttpStatusCode.Conflict)
        {
            Content = new StringContent(body, System.Text.Encoding.UTF8, "application/problem+json")
        }, person: owner);
        const string name = "保持する入力";
        const string fromText = "2026/05/01";
        const string toText = "2026/08/01";
        var from = new DateOnly(2026, 5, 1);
        var to = new DateOnly(2026, 8, 1);

        if (kind == "person")
        {
            using var model = new PeopleManagementViewModel(fixture.Context);
            model.Apply(new([person], Guid.NewGuid()));
            model.Selected = model.Rows.Single();
            await (field is null ? model.DeleteCommand.ExecuteAsync(null) : model.EditCommand.ExecuteAsync(null));
            var initial = (model.Name, model.FromText, model.ToText);
            if (field is not null)
            {
                model.Name = name;
                model.FromText = fromText;
                model.ToText = toText;
            }
            Assert.False(await model.SaveEditorAsync(from, to));
            Assert.Same(person, model.Editing);
            Assert.Same(person, model.Rows.Single().Person);
            Assert.False(model.HasRowConflict);
            Assert.Equal(field is null ? initial : (name, fromText, toText), (model.Name, model.FromText, model.ToText));
            Verify(model.InputError, model.SaveError, model.PeriodError, model.CanSave);
        }
        else if (kind == "category")
        {
            using var model = new CategoriesManagementViewModel(fixture.Context);
            model.Apply(Categories);
            model.Selected = model.Rows.Single();
            await (field is null ? model.DeleteCommand.ExecuteAsync(null) : model.EditCommand.ExecuteAsync(null));
            var initial = (model.Name, model.FromText, model.ToText);
            if (field is not null)
            {
                model.Name = name;
                model.FromText = fromText;
                model.ToText = toText;
            }
            Assert.False(await model.SaveEditorAsync(from, to));
            Assert.Same(Category, model.Editing);
            Assert.Same(Category, model.Rows.Single().Category);
            Assert.False(model.HasRowConflict);
            Assert.Equal(field is null ? initial : (name, fromText, toText), (model.Name, model.FromText, model.ToText));
            Verify(model.InputError, model.SaveError, model.PeriodError, model.CanSave);
        }
        else
        {
            using var model = new PaymentMethodsManagementViewModel(fixture.Context);
            model.Apply(new([payment], [new(owner, Guid.NewGuid())]));
            model.Selected = model.Groups.Single().Single();
            await (field is null ? model.DeleteCommand.ExecuteAsync(null) : model.EditCommand.ExecuteAsync(null));
            var initial = (model.Name, model.FromText, model.ToText);
            if (field is not null)
            {
                model.Name = name;
                model.FromText = fromText;
                model.ToText = toText;
            }
            Assert.False(await model.SaveEditorAsync(from, to));
            Assert.Same(payment, model.Editing);
            Assert.Same(payment, model.Groups.Single().Single().Payment);
            Assert.False(model.HasRowConflict);
            Assert.Equal(field is null ? initial : (name, fromText, toText), (model.Name, model.FromText, model.ToText));
            Verify(model.InputError, model.SaveError, model.PeriodError, model.CanSave);
        }

        void Verify(ManagementInputError? error, string? saveError, string? periodError, bool canSave)
        {
            Assert.NotNull(error);
            Assert.Equal(field, error.Field);
            Assert.DoesNotContain("内部の文言", error.Message);
            if (field is null)
            {
                Assert.NotNull(saveError);
                Assert.Contains("参照", saveError);
                Assert.Null(periodError);
            }
            else
            {
                Assert.NotNull(periodError);
                Assert.Contains("期間外", periodError);
                Assert.Null(saveError);
            }
            Assert.True(canSave);
            Assert.Equal(0, fixture.PermissionReads);
            var request = Assert.Single(fixture.Requests);
            Assert.Equal(field is null ? HttpMethod.Delete : HttpMethod.Patch, request.Method);
        }
    }

    [Theory]
    [InlineData("Admin", true)]
    [InlineData("Viewer", false)]
    public async Task FailedConfirmationKeepsEditorUntilPermissionsAreKnown(string role, bool canSave)
    {
        using var fixture = new ManagementTestContext(_ => new(HttpStatusCode.Forbidden));
        using var model = new CategoriesManagementViewModel(fixture.Context);
        model.Apply(Categories);
        model.Selected = model.Rows[0];
        await model.EditCommand.ExecuteAsync(null);
        model.Name = "保存前の入力";
        fixture.FailPermissionCheck = true;

        Assert.False(await model.SaveEditorAsync(null, null));
        Assert.Null(fixture.Context.Permissions);
        Assert.False(model.CanSave);
        Assert.Same(Category, model.Editing);

        fixture.FailPermissionCheck = false;
        fixture.ConfirmedPermissions = new(role is { } roleName ? Enum.Parse<LedgerRole>(roleName) : null, null);
        await fixture.Context.RetryPermissionCheckAsync(_ => throw new InvalidOperationException());
        fixture.Context.RefreshPermissions();
        Assert.Equal(canSave, model.CanSave);
        fixture.SetPermissions("Admin", null);
        Assert.Equal(canSave, model.CanSave);
        Assert.Equal("保存前の入力", model.Name);
        Assert.Same(Category, model.Editing);
        Assert.Single(fixture.Requests);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task DelayedInvitationsCannotRestoreUrlsAfterAdminLoss(bool issue, bool recoverAdmin)
    {
        var now = DateTimeOffset.UtcNow;
        var invitation = new LedgerInvitationInfo(Guid.NewGuid(), now, now.AddDays(1));
        ManagementTestContext fixture = null!;
        using (fixture = new ManagementTestContext(request =>
        {
            if (issue && request.Method == HttpMethod.Get)
                return Json(new LedgerInvitationsInfo([]));
            fixture.SetPermissions("Viewer", null);
            if (recoverAdmin)
                fixture.SetPermissions("Admin", null);
            return request.Method == HttpMethod.Post
                ? Json(new { invitation.InvitationId, Url = "https://synthetic-api.example/ledger-invitation#token=" + new string('a', 43), Invitations = new[] { invitation } }, HttpStatusCode.Created)
                : Json(new LedgerInvitationsInfo([invitation]));
        }))
        {
            using var model = new ParticipantsManagementViewModel(fixture.Context);
            var shown = false;
            model.IssuedUrlRequested += (_, _) =>
            {
                shown = true;
                return Task.CompletedTask;
            };
            await model.OpenInvitationsCommand.ExecuteAsync(null);
            if (issue)
                await model.IssueCommand.ExecuteAsync(null);

            Assert.Null(model.Invitations);
            Assert.Empty(model.InvitationRows);
            Assert.False(shown);
            Assert.Null(model.InvitationDraft);
        }
    }

    [Theory]
    [InlineData("permission")]
    [InlineData("connection")]
    [InlineData("leave")]
    [InlineData("suspend")]
    public async Task IssuedLinkCanOnlyBeCopiedInTheOriginalAdminVisit(string change)
    {
        var now = DateTimeOffset.UtcNow;
        var issued = new LedgerInvitationInfo(Guid.NewGuid(), now, now.AddDays(7));
        var url = "https://synthetic-api.example/ledger-invitation#token=" + new string('a', 43);
        using var fixture = new ManagementTestContext(request => request.Method == HttpMethod.Get
            ? Json(new LedgerInvitationsInfo([]))
            : Json(new { issued.InvitationId, url, invitations = new[] { issued } }, HttpStatusCode.Created));
        using var model = new ParticipantsManagementViewModel(fixture.Context);
        var displays = 0;
        model.IssuedUrlRequested += (link, current) =>
        {
            displays++;
            Assert.True(url == link);
            Assert.True(current());
            switch (change)
            {
                case "permission":
                    fixture.SetPermissions("Viewer", null);
                    fixture.SetPermissions("Admin", null);
                    break;
                case "connection":
                    fixture.RestoreAuthentication();
                    break;
                case "leave":
                    model.Leave();
                    break;
                case "suspend":
                    fixture.Context.IsSuspended = true;
                    break;
            }
            Assert.False(current());
            return Task.CompletedTask;
        };
        await model.OpenInvitationsCommand.ExecuteAsync(null);
        await model.IssueCommand.ExecuteAsync(null);
        Assert.Equal(1, displays);
        Assert.Null(model.InvitationDraft);
    }

    [Theory]
    [InlineData("empty-503")]
    [InlineData("empty-500")]
    [InlineData("problem-500")]
    public async Task ReplacementReplayPreservesTargetAndKeyWithoutRetainingOrReopeningUrl(string firstFailure)
    {
        var issuedAt = DateTimeOffset.UnixEpoch;
        var old = new LedgerInvitationInfo(Guid.NewGuid(), issuedAt, issuedAt.AddDays(7));
        var next = new LedgerInvitationInfo(Guid.NewGuid(), issuedAt.AddDays(1), issuedAt.AddDays(8));
        var writes = 0;
        using var fixture = new ManagementTestContext(request => request.Method == HttpMethod.Get
            ? Json(new LedgerInvitationsInfo([old]))
            : ++writes switch
            {
                1 when firstFailure == "empty-503" => new(HttpStatusCode.ServiceUnavailable),
                1 when firstFailure == "problem-500" => new(HttpStatusCode.InternalServerError)
                {
                    Content = JsonContent.Create(new { type = "about:blank", title = "Internal Server Error", status = 500 },
                        mediaType: new("application/problem+json"))
                },
                1 => new(HttpStatusCode.InternalServerError),
                2 => StoreUnavailable(),
                _ => Json(new { next.InvitationId, url = (string?)null, invitations = new[] { next } })
            });
        using var model = new ParticipantsManagementViewModel(fixture.Context);
        model.IssuedUrlRequested += (_, _) => throw new InvalidOperationException("200再送成功でURLを表示してはいけません。");
        await model.OpenInvitationsCommand.ExecuteAsync(null);
        Assert.False(model.CanReissueSelected);
        // 端末の現在時刻ではなく、APIが有効とした一覧を使う。
        model.SelectedInvitation = Assert.Single(model.InvitationRows);
        Assert.True(model.CanReissueSelected);
        await model.ReissueAsync(old);
        var draft = Assert.IsType<LedgerInvitationDraft>(model.InvitationDraft);
        Assert.Equal(old.InvitationId, draft.ReplaceInvitationId);
        Assert.False(model.CanReissueSelected);
        Assert.False(model.CancelCommand.CanExecute(old));
        await model.ReissueAsync(old);
        Assert.Equal(1, writes);

        await model.IssueCommand.ExecuteAsync(null);
        Assert.Equal(2, writes);
        Assert.Same(draft, model.InvitationDraft);
        Assert.Contains("元の要求を保持", model.InvitationNotice);
        Assert.Equal(old, Assert.Single(model.InvitationRows).Invitation);
        Assert.Equal("再試行", model.IssueText);
        Assert.Equal(3, fixture.Requests.Count);

        await model.IssueCommand.ExecuteAsync(null);
        Assert.Equal(3, writes);
        Assert.Equal(4, fixture.Requests.Count);
        Assert.All(fixture.Requests.Skip(1), request => Assert.Equal(fixture.Requests[1], request));
        Assert.Equal($"\"{draft.RequestId:D}\"", fixture.Requests[1].Key);
        Assert.Equal(0, fixture.PermissionReads);
        using var body = System.Text.Json.JsonDocument.Parse(fixture.Requests[1].Body!);
        Assert.Equal(old.InvitationId, body.RootElement.GetProperty("replaceInvitationId").GetGuid());
        Assert.Null(model.InvitationDraft);
        Assert.Null(model.SelectedInvitation);
        Assert.Equal(next, Assert.Single(model.InvitationRows).Invitation);
        Assert.Contains("必要に応じて再発行", model.InvitationNotice);
    }

    [Theory]
    [InlineData("Admin", false, false)]
    [InlineData("Admin", false, true)]
    [InlineData("Admin", true, false)]
    [InlineData("Viewer", false, false)]
    [InlineData(null, false, false)]
    public async Task CancelNotFoundEndsDeleteAndRefreshesOnlyWithConfirmedAdmin(
        string? confirmedRole, bool failPermissionRead, bool failList)
    {
        var now = DateTimeOffset.UtcNow;
        var old = new LedgerInvitationInfo(Guid.NewGuid(), now, now.AddDays(7));
        var reads = 0;
        using var fixture = new ManagementTestContext(request => request.Method == HttpMethod.Delete
            ? IndividualFailure(HttpStatusCode.NotFound)
            : ++reads == 1 ? Json(new LedgerInvitationsInfo([old]))
            : failList && reads == 2 ? new(HttpStatusCode.ServiceUnavailable) : Json(new LedgerInvitationsInfo([])));
        using var model = new ParticipantsManagementViewModel(fixture.Context);
        fixture.Context.Api.MastersChanged += (_, _, _) => fixture.Context.RefreshPermissions();
        await model.OpenInvitationsCommand.ExecuteAsync(null);
        model.SelectedInvitation = Assert.Single(model.InvitationRows);
        await model.CancelCommand.ExecuteAsync(old);
        fixture.ConfirmedPermissions = new(confirmedRole is null ? null : Enum.Parse<LedgerRole>(confirmedRole), null);
        fixture.FailPermissionCheck = failPermissionRead;
        Assert.True(await model.CancelInvitationAsync());
        Assert.Null(model.SelectedInvitation);
        Assert.Null(model.Cancelling);
        Assert.False(await model.CancelInvitationAsync());
        Assert.Single(fixture.Requests, req => req.Method == HttpMethod.Delete);
        Assert.Equal(1, fixture.PermissionReads);
        Assert.Equal(confirmedRole == "Admin" && !failPermissionRead ? 2 : 1, reads);

        if (failPermissionRead || failList)
        {
            if (failList)
                Assert.Equal(old, Assert.Single(model.InvitationRows).Invitation);
            Assert.False(model.CancelCommand.CanExecute(old));
            Assert.False(model.IssueCommand.CanExecute(null));
            Assert.True(model.RetryInvitationsCommand.CanExecute(null));
            fixture.FailPermissionCheck = false;
            await model.RetryInvitationsCommand.ExecuteAsync(null);
            Assert.Equal(failPermissionRead ? 2 : 1, fixture.PermissionReads);
            Assert.Equal(failList ? 3 : 2, reads);
        }
        Assert.Empty(model.InvitationRows);
        Assert.False(model.CancelCommand.CanExecute(old));
        Assert.False(model.RetryInvitationsCommand.CanExecute(null));
        if (confirmedRole == "Admin")
            Assert.Contains("取消対象", model.InvitationNotice);
        Assert.Single(fixture.Requests, req => req.Method == HttpMethod.Delete);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationResponseCannotRestoreInvitationsAfterLeaving(bool missing)
    {
        var now = DateTimeOffset.UtcNow;
        var old = new LedgerInvitationInfo(Guid.NewGuid(), now, now.AddDays(7));
        var other = new LedgerInvitationInfo(Guid.NewGuid(), now.AddHours(-1), now.AddDays(6));
        var reads = 0;
        ParticipantsManagementViewModel? active = null;
        using var fixture = new ManagementTestContext(request =>
        {
            if (request.Method == HttpMethod.Get && ++reads == 1)
                return Json(new LedgerInvitationsInfo([old]));
            if (request.Method == HttpMethod.Delete && missing)
                return IndividualFailure(HttpStatusCode.NotFound);
            active!.Leave();
            return Json(new LedgerInvitationsInfo([other]));
        });
        using var model = new ParticipantsManagementViewModel(fixture.Context);
        active = model;
        await model.OpenInvitationsCommand.ExecuteAsync(null);
        model.SelectedInvitation = Assert.Single(model.InvitationRows);
        await model.CancelCommand.ExecuteAsync(old);
        await model.CancelInvitationAsync();
        Assert.False(model.IsInvitations);
        Assert.Null(model.Invitations);
        Assert.Null(model.InvitationNotice);
        Assert.Empty(model.InvitationRows);
        Assert.Equal(missing ? 2 : 1, reads);
        Assert.Single(fixture.Requests, req => req.Method == HttpMethod.Delete);
    }

    [Fact]
    public async Task CancelNotFoundResumesOnlyListReadAfterPermissionAuthentication()
    {
        var now = DateTimeOffset.UtcNow;
        var old = new LedgerInvitationInfo(Guid.NewGuid(), now, now.AddDays(7));
        var reads = 0;
        using var fixture = new ManagementTestContext(request => request.Method == HttpMethod.Delete
            ? IndividualFailure(HttpStatusCode.NotFound)
            : Json(new LedgerInvitationsInfo(++reads == 1 ? [old] : [])));
        using var model = new ParticipantsManagementViewModel(fixture.Context);
        await model.OpenInvitationsCommand.ExecuteAsync(null);
        model.SelectedInvitation = Assert.Single(model.InvitationRows);
        await model.CancelCommand.ExecuteAsync(old);
        fixture.RejectPermissionAuthentication = true;
        await Assert.ThrowsAsync<AuthenticationContextChangedException>(() => model.CancelInvitationAsync());
        Assert.Null(model.Cancelling);
        Assert.Null(model.SelectedInvitation);
        Assert.True(model.CanRestoreAuthentication);
        Assert.Equal(1, reads);
        fixture.RejectPermissionAuthentication = false;
        fixture.RestoreAuthentication();
        await fixture.Context.Api.GetLedgerAsync(fixture.Context.LedgerId);
        await model.ResumeAsync(default);
        Assert.Equal(2, reads);
        Assert.Empty(model.InvitationRows);
        Assert.Contains("取消対象", model.InvitationNotice);
        Assert.False(await model.CancelInvitationAsync());
        Assert.Single(fixture.Requests, req => req.Method == HttpMethod.Delete);
    }

    [Theory]
    [InlineData("invitation_expired")]
    [InlineData("invitation_used")]
    [InlineData("invitation_revoked")]
    [InlineData("not_found")]
    public async Task InitialReplacementOfInactiveOrMissingTargetEndsAndRefreshesOnlyList(string reason)
    {
        var issuedAt = DateTimeOffset.UtcNow;
        var old = new LedgerInvitationInfo(Guid.NewGuid(), issuedAt, issuedAt.AddDays(7));
        var reads = 0;
        using var fixture = new ManagementTestContext(request => request.Method == HttpMethod.Get
            ? Json(new LedgerInvitationsInfo(++reads == 1 ? [old] : []))
            : reason == "not_found" ? IndividualFailure(HttpStatusCode.NotFound) : InvitationStateProblem(reason));
        using var model = new ParticipantsManagementViewModel(fixture.Context);
        await model.OpenInvitationsCommand.ExecuteAsync(null);
        model.SelectedInvitation = Assert.Single(model.InvitationRows);
        await model.ReissueAsync(old);
        Assert.Equal(2, reads);
        Assert.Single(fixture.Requests, req => req.Method == HttpMethod.Post);
        Assert.Null(model.InvitationDraft);
        Assert.Null(model.SelectedInvitation);
        Assert.Empty(model.InvitationRows);
        Assert.DoesNotContain("元の発行結果は未確認", model.InvitationNotice!);
    }

    [Fact]
    public async Task EmptyCategoryCreateListKeepsDraftUntilExplicitReplayReturnsCurrentList()
    {
        var calls = 0;
        var renamed = Category with { CategoryId = Guid.NewGuid(), Name = "改名後" };
        using var fixture = new ManagementTestContext(_ => ++calls == 1
            ? Json(Categories with { Categories = [] }, HttpStatusCode.Created)
            : Json(Categories with { Categories = [renamed, Category] }));
        using var model = new CategoriesManagementViewModel(fixture.Context);
        model.Apply(Categories);
        await model.AddCommand.ExecuteAsync(null);
        model.Name = "登録時";
        Assert.False(await model.SaveEditorAsync(null, null));
        Assert.True(model.RecoveryReadOnly);
        Assert.Equal("登録時", model.Name);
        var draft = model.Creation;
        Assert.NotNull(draft);
        Assert.Same(Category, Assert.Single(model.Rows).Category);
        Assert.Single(fixture.Requests);

        Assert.True(await model.SaveEditorAsync(null, null));
        Assert.Same(draft, model.Creation);
        Assert.Equal(fixture.Requests[0], fixture.Requests[1]);
        Assert.Equal(new[] { renamed, Category }, model.Rows.Select(row => row.Category));
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task ConfirmedDemotionDuringReplayKeepsUnknownOutcomeAfterForbiddenHandlerReturns()
    {
        var writes = 0;
        using var fixture = new ManagementTestContext(_ => ++writes == 1
            ? throw new HttpRequestException("応答なし")
            : ForbiddenProblem());
        // Windowと同じく、個別GETが権限キャッシュを更新した時点で表示側へ通知する。
        fixture.Context.Api.MastersChanged += (_, _, _) => fixture.Context.RefreshPermissions();
        using var model = new CategoriesManagementViewModel(fixture.Context);
        model.Apply(Categories);
        await model.AddCommand.ExecuteAsync(null);
        model.Name = "登録結果を断定できない科目";
        Assert.False(await model.SaveEditorAsync(null, null));
        fixture.ConfirmedPermissions = new(LedgerRole.Viewer, null);
        Assert.False(await model.SaveEditorAsync(null, null));

        Assert.Equal(1, fixture.PermissionReads);
        Assert.Equal(2, writes);
        Assert.Equal(fixture.Requests[0], fixture.Requests[1]);
        Assert.Null(model.Creation);
        Assert.True(model.RecoveryReadOnly);
        Assert.Equal("閉じる", model.CloseText);
        Assert.Contains("保存結果を確認できませんでした", model.SaveError);
        Assert.DoesNotContain("保存されていません", model.SaveError);
        fixture.SetPermissions("Admin", null);
        Assert.False(await model.SaveEditorAsync(null, null));
        Assert.Equal(2, writes);
    }

    [Fact]
    public async Task PermissionCheckFailureDoesNotDiscardUnknownCreationRequest()
    {
        var loseResponse = true;
        using var fixture = new ManagementTestContext(_ => loseResponse
            ? throw new HttpRequestException("書込応答なし")
            : ForbiddenProblem());
        using var model = new CategoriesManagementViewModel(fixture.Context);
        model.Apply(Categories);
        await model.AddCommand.ExecuteAsync(null);
        model.Name = "同一の科目";
        Assert.False(await model.SaveEditorAsync(null, null));
        var draft = model.Creation;

        fixture.FailPermissionCheck = true;
        loseResponse = false;
        Assert.False(await model.SaveEditorAsync(null, null));
        Assert.False(model.CanSave);
        Assert.True(model.RecoveryReadOnly);
        Assert.NotNull(draft);
        Assert.Same(draft, model.Creation);
        Assert.Contains("保存結果を確認できませんでした", model.SaveError);
        Assert.Contains(ManagementContext.PermissionCheckFailure, model.SaveError);
        Assert.Equal(fixture.Requests[0].Body, fixture.Requests[1].Body);
        Assert.Equal(fixture.Requests[0].Key, fixture.Requests[1].Key);

        fixture.SetPermissions("Admin", null);
        Assert.True(model.CanSave);
        Assert.Same(draft, model.Creation);
        fixture.SetPermissions("Viewer", null);
        fixture.SetPermissions("Admin", null);
        Assert.Null(model.Creation);
        Assert.False(model.CanSave);
        Assert.Equal("同一の科目", model.Name);
        Assert.Equal(2, fixture.Requests.Count);
    }

    [Fact]
    public async Task FailedPermissionConfirmationDuringOrderDenialKeepsUnsavedOrderAndRevision()
    {
        var other = Category with { CategoryId = Guid.NewGuid() };
        var original = Categories with { Categories = [Category, other] };
        using var fixture = new ManagementTestContext(_ => new(HttpStatusCode.Forbidden));
        using var model = new CategoriesManagementViewModel(fixture.Context);
        model.Apply(original);
        model.OrderCommand.Execute(null);
        model.SelectedOrder = model.OrderRows[1];
        model.MoveUpCommand.Execute(null);
        fixture.FailPermissionCheck = true;

        await model.SaveOrderCommand.ExecuteAsync(null);

        Assert.Equal(new[] { other.CategoryId, Category.CategoryId }, model.OrderRows.Select(row => row.Category.CategoryId));
        Assert.Equal(original.OrderRevision, model.OrderRevision);
        Assert.False(model.SaveOrderCommand.CanExecute(null));
        fixture.SetPermissions("Admin", null);
        Assert.True(model.SaveOrderCommand.CanExecute(null));
        Assert.Single(fixture.Requests);
    }

    [Theory]
    [InlineData("valid")] [InlineData("unexpectedLatest")] [InlineData("legacy")]
    public async Task OrderRevisionLocksOnlyAValidConflictUntilExplicitReload(string variant)
    {
        var other = Category with { CategoryId = Guid.NewGuid() };
        var added = Category with { CategoryId = Guid.NewGuid() };
        var original = Categories with { Categories = [Category, other] };
        var latest = original with { Categories = [added, Category], OrderRevision = Guid.NewGuid() };
        using var fixture = new ManagementTestContext(request => request.Method == HttpMethod.Get ? Json(latest) : variant switch
        {
            "legacy" => Json(new { code = "revision_conflict", latest = original }, HttpStatusCode.Conflict),
            "unexpectedLatest" => RevisionProblem(unexpectedLatest: true),
            _ => RevisionProblem()
        });
        using var model = new CategoriesManagementViewModel(fixture.Context);
        model.Apply(original);
        model.OrderCommand.Execute(null);
        model.SelectedOrder = model.OrderRows[1];
        model.MoveUpCommand.Execute(null);
        await model.SaveOrderCommand.ExecuteAsync(null);
        Assert.Equal(new[] { other.CategoryId, Category.CategoryId },
            model.OrderRows.Select(row => row.Category.CategoryId));
        Assert.Equal(original.OrderRevision, model.OrderRevision);
        Assert.Equal(variant == "valid", model.HasOrderConflict);
        Assert.Equal(0, fixture.PermissionReads);
        Assert.Equal(HttpMethod.Put, Assert.Single(fixture.Requests).Method);
        Assert.Equal(LedgerRole.Admin, fixture.Context.Permissions!.CurrentRole);
        if (variant == "valid")
        {
            Assert.False(model.SaveOrderCommand.CanExecute(null));
            Assert.False(model.MoveDownCommand.CanExecute(null));
            await model.SaveOrderCommand.ExecuteAsync(null);
            Assert.Single(fixture.Requests);
            await model.ReloadConflictCommand.ExecuteAsync(null);
            Assert.Equal(new[] { added.CategoryId, Category.CategoryId }, model.OrderRows.Select(row => row.Category.CategoryId));
            Assert.Equal(latest.OrderRevision, model.OrderRevision);
            Assert.False(model.HasOrderConflict);
            Assert.Equal(HttpMethod.Get, fixture.Requests[1].Method);
        }
    }

    [Fact]
    public async Task FailedConfirmationDoesNotTurnDefiniteInvitationRejectionIntoAnUnknownWrite()
    {
        using var fixture = new ManagementTestContext(_ => ForbiddenProblem()) { FailPermissionCheck = true };
        using var model = new ParticipantsManagementViewModel(fixture.Context);

        await model.IssueCommand.ExecuteAsync(null);

        Assert.Equal(ManagementContext.PermissionCheckFailure, model.InvitationNotice);
        Assert.Null(model.InvitationDraft);
        Assert.False(model.HasInvitationDraft);
        Assert.False(model.IssueCommand.CanExecute(null));
        fixture.SetPermissions("Viewer", null);
        fixture.SetPermissions("Admin", null);
        Assert.Null(model.InvitationDraft);
        Assert.Single(fixture.Requests);
    }

    [Fact]
    public async Task CategoryDefaultsValidationConflictAndExplicitLatestKeepClientContracts()
    {
        var latest = Category with { Name = "最新科目", IncomeExpense = IncomeExpenseKind.Income, TaxCategoryCode = "Exempt", Revision = Guid.NewGuid() };
        using var fixture = new ManagementTestContext(request => request.Method == HttpMethod.Get
            ? Json(Categories with { Categories = [latest] }) : RevisionProblem());
        using var model = new CategoriesManagementViewModel(fixture.Context);
        model.Apply(Categories);
        await model.AddCommand.ExecuteAsync(null);
        Assert.Equal("Expense", model.Income);
        Assert.Equal("Standard", model.Tax);
        Assert.Equal("", model.FromText);
        model.Name = "  ";
        Assert.False(await model.SaveEditorAsync(null, null));
        Assert.Equal("  ", model.Name);
        Assert.Empty(fixture.Requests);
        model.CloseEditor();
        model.Selected = model.Rows[0];
        await model.EditCommand.ExecuteAsync(null);
        model.Name = "未保存";
        Assert.False(await model.SaveEditorAsync(null, null));
        Assert.Equal("未保存", model.Name);
        Assert.Same(Category, model.Editing);
        Assert.True(model.HasRowConflict);
        Assert.True(model.RecoveryReadOnly);
        Assert.False(model.CanSave);
        Assert.Single(fixture.Requests);
        await model.ReloadConflictCommand.ExecuteAsync(null);
        Assert.Equal(latest, model.Editing);
        Assert.Equal("Income", model.Income);
        Assert.Equal("Exempt", model.Tax);
        Assert.Equal(HttpMethod.Get, fixture.Requests[1].Method);
    }

    [Fact]
    public async Task CategoryResumeKeepsRawInputAndOriginalRevision()
    {
        using var fixture = new ManagementTestContext(_ => Json(Categories with { Categories = [Category with { Name = "別の保存値" }] }));
        using var model = new CategoriesManagementViewModel(fixture.Context);
        model.Apply(Categories);
        model.Selected = model.Rows[0];
        await model.EditCommand.ExecuteAsync(null);
        model.Name = "未保存";
        model.FromText = "2026/";
        await model.ResumeAsync(default);
        Assert.Same(Category, model.Editing);
        Assert.Equal("未保存", model.Name);
        Assert.Equal("2026/", model.FromText);
        Assert.True(model.CanSave);
        Assert.Single(fixture.Requests);
        Assert.Equal(HttpMethod.Get, fixture.Requests[0].Method);
    }

    [Theory]
    [InlineData("Admin", true)]
    [InlineData("Editor", false)]
    [InlineData("Viewer", false)]
    public void CategoryRoleAndOrderCommandsAreIndependentFromSelection(string role, bool writable)
    {
        using var fixture = new ManagementTestContext(_ => throw new InvalidOperationException(), role);
        using var model = new CategoriesManagementViewModel(fixture.Context);
        model.Apply(Categories);
        Assert.Equal(writable, model.AddCommand.CanExecute(null));
        model.Selected = model.Rows[0];
        Assert.Equal(writable, model.EditCommand.CanExecute(null));
        Assert.Equal(writable, model.OrderCommand.CanExecute(null));
        fixture.Context.IsBusy = true;
        Assert.False(model.AddCommand.CanExecute(null));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PaymentOwnerSelectionCreationRetryAndGroupPermissionsArePreserved(bool wrongOwnerOnly)
    {
        var mine = Guid.NewGuid();
        var other = Guid.NewGuid();
        var person = new PersonInfo(mine, "本人", null, null, Guid.NewGuid());
        var method = new PaymentMethodInfo(Guid.NewGuid(), mine, "現金", null, null, Guid.NewGuid());
        var state = new PaymentMethodsInfo([method], [new(mine, Guid.NewGuid()), new(other, Guid.NewGuid())]);
        var calls = 0;
        using var fixture = new ManagementTestContext(request => request.Method == HttpMethod.Get
            ? request.RequestUri!.AbsolutePath.EndsWith("/people") ? Json(new PeopleInfo([person], Guid.NewGuid())) : Json(state)
            : ++calls == 1
                ? wrongOwnerOnly ? Json(state with { PaymentMethods = [method with { OwnerPersonId = other }] }, HttpStatusCode.Created) : new(HttpStatusCode.ServiceUnavailable)
                : Json(state with { PaymentMethods = [method with { Name = "改名後" }] }), person: mine);
        using var model = new PaymentMethodsManagementViewModel(fixture.Context);
        await model.LoadAsync(default);
        Assert.Single(model.Groups);
        Assert.True(model.Groups[0].CanOrder);
        await model.AddCommand.ExecuteAsync(null);
        Assert.Null(model.ChosenOwner);
        Assert.False(model.CanSave);
        model.SelectedOwner = model.Owners[0];
        model.Name = "新しい現金";
        Assert.False(await model.SaveEditorAsync(null, null));
        var creation = model.Creation;
        Assert.NotNull(creation);
        Assert.True(model.RecoveryReadOnly);
        Assert.Equal("新しい現金", model.Name);
        Assert.Equal(method, model.Groups.Single().Single().Payment);
        model.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(model.Owners))
                model.SelectedOwner = null; // ComboBoxのItemsSource差替えを模擬する。
        };
        await model.ResumeAsync(default);
        Assert.Equal(mine, model.ChosenOwner);
        Assert.Same(creation, model.Creation);
        Assert.True(await model.SaveEditorAsync(null, null));
        Assert.Equal("改名後", model.Groups.Single().Single().Payment.Name);
        Assert.Same(creation, model.Creation);
        Assert.Equal(fixture.Requests.Where(r => r.Method == HttpMethod.Post).First().Body, fixture.Requests[^1].Body);
        Assert.Equal(fixture.Requests.Where(r => r.Method == HttpMethod.Post).First().Key, fixture.Requests[^1].Key);
        model.CloseEditor();
        fixture.SetPermissions("Editor", mine);
        model.Apply(state);
        Assert.True(model.OrderCommand.CanExecute(mine));
        Assert.False(model.OrderCommand.CanExecute(other));
    }

    [Theory]
    [InlineData("Admin", false, false)]
    [InlineData("Editor", false, true)]
    [InlineData("Editor", true, false)]
    public async Task PaymentRecoveryPreservesChosenOwnerAndReevaluatesCurrentRights(string initialRole, bool remapped, bool canSave)
    {
        var mine = Guid.NewGuid();
        var other = Guid.NewGuid();
        var people = new[]
        {
            new PersonInfo(mine, "本人", null, null, Guid.NewGuid()),
            new PersonInfo(other, "別の人物", null, null, Guid.NewGuid())
        };
        var state = new PaymentMethodsInfo([], [new(mine, Guid.NewGuid()), new(other, Guid.NewGuid())]);
        using var fixture = new ManagementTestContext(request => request.Method == HttpMethod.Get
            ? request.RequestUri!.AbsolutePath.EndsWith("/people")
                ? Json(new PeopleInfo(people, Guid.NewGuid())) : Json(state)
            : new(HttpStatusCode.ServiceUnavailable), initialRole, mine);
        using var model = new PaymentMethodsManagementViewModel(fixture.Context);
        await model.LoadAsync(default);
        await model.AddCommand.ExecuteAsync(null);
        var chosen = initialRole == "Admin" ? other : mine;
        if (initialRole == "Admin")
            model.SelectedOwner = model.Owners.Single(row => row.Person.PersonId == chosen);
        Assert.Equal(chosen, model.ChosenOwner);
        model.Name = "入力を維持";
        Assert.False(await model.SaveEditorAsync(null, null));
        var creation = model.Creation;
        var writes = fixture.Requests.Where(request => request.Method == HttpMethod.Post).ToArray();
        Assert.Single(writes);
        fixture.SetPermissions("Editor", remapped ? other : mine);
        await model.ResumeAsync(default);
        Assert.Equal(chosen, model.ChosenOwner);
        Assert.Equal(people.Single(person => person.PersonId == chosen).Name, model.OwnerName);
        Assert.Equal("入力を維持", model.Name);
        Assert.Same(canSave ? creation : null, model.Creation);
        Assert.Equal(canSave, model.CanSave);
        Assert.Single(fixture.Requests, request => request.Method == HttpMethod.Post);
        Assert.False(await model.SaveEditorAsync(null, null));
        var retried = fixture.Requests.Where(request => request.Method == HttpMethod.Post).ToArray();
        Assert.Equal(canSave ? 2 : 1, retried.Length);
        Assert.Equal(writes[0].Body, retried[^1].Body);
        Assert.Equal(writes[0].Key, retried[^1].Key);
        Assert.Same(canSave ? creation : null, model.Creation);
    }

    [Fact]
    public async Task PaymentRecoveryEndsReplayWhenTheLedgerReadLosesTheMapping()
    {
        var owner = Guid.NewGuid();
        var payment = new PaymentMethodsInfo([], [new(owner, Guid.NewGuid())]);
        var people = new PeopleInfo([new(owner, "本人", null, null, Guid.NewGuid())], Guid.NewGuid());
        using var fixture = new ManagementTestContext(request => request.Method == HttpMethod.Post
            ? throw new HttpRequestException("応答を取得できません")
            : request.RequestUri!.AbsolutePath.EndsWith("/people", StringComparison.Ordinal) ? Json(people) : Json(payment), "Editor", owner);
        using var model = new PaymentMethodsManagementViewModel(fixture.Context);
        await model.LoadAsync(default);
        await model.AddCommand.ExecuteAsync(null);
        model.Name = "同じ要求";
        Assert.False(await model.SaveEditorAsync(null, null));
        var request = model.Creation;
        fixture.ConfirmedPermissions = new(LedgerRole.Editor, null);
        payment = payment with { OwnerOrderRevisions = [] };
        await fixture.Context.Api.GetLedgerAsync(fixture.Context.LedgerId);

        await model.ResumeAsync(default);

        Assert.False(model.CanManageOwner(owner));
        Assert.True(model.RecoveryReadOnly);
        Assert.False(model.CanSave);
        Assert.NotNull(request);
        Assert.Null(model.Creation);
        Assert.False(await model.SaveEditorAsync(null, null));
        var writes = fixture.Requests.Where(row => row.Method == HttpMethod.Post).ToArray();
        Assert.Single(writes);
        Assert.Equal(owner, model.ChosenOwner);
    }

    [Fact]
    public async Task CategoryRecoveryDisablesSaveWhenTheLedgerReadShowsDemotion()
    {
        using var fixture = new ManagementTestContext(_ => Json(Categories));
        using var model = new CategoriesManagementViewModel(fixture.Context);
        model.Apply(Categories);
        await model.AddCommand.ExecuteAsync(null);
        model.Name = "保持";
        fixture.ConfirmedPermissions = new(LedgerRole.Viewer, null);
        await fixture.Context.Api.GetLedgerAsync(fixture.Context.LedgerId);

        await model.ResumeAsync(default);

        Assert.Equal(LedgerRole.Viewer, fixture.Context.Permissions?.CurrentRole);
        Assert.Equal("保持", model.Name);
        Assert.False(model.CanSave);

        fixture.SetPermissions("Admin", null);
        Assert.False(model.CanSave);
        Assert.Equal("保持", model.Name);
    }

    private static MemberInfo Actor(ParticipantsManagementViewModel model) =>
        new(model.Context.AccountId, "本人", LedgerRole.Admin, null, Guid.NewGuid());

    private static PersonInfo Person(string name) => new(Guid.NewGuid(), name, null, null, Guid.NewGuid());

    private static PeopleInfo People(PersonInfo[] rows) => new(rows, Guid.NewGuid());

    private static void ShowParticipants(ParticipantsManagementViewModel model, MembersInfo members, params PersonInfo[] rows)
    {
        var people = People(rows);
        var cache = model.Context.Api.Masters;
        cache.UpdatePeople(cache.Capture(), model.Context.LedgerId, people);
        model.Apply(members, people);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ParticipantEntryReadsAllPeopleAndRetriesOnlyTheFailedRead(bool failPeople)
    {
        MembersInfo? members = null;
        var person = Person("利用期間終了") with { ValidTo = new DateOnly(2000, 1, 1) };
        var memberReads = 0;
        var peopleReads = 0;
        using var fixture = new ManagementTestContext(request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            if (request.RequestUri!.AbsolutePath.EndsWith("/members", StringComparison.Ordinal))
            {
                memberReads++;
                return !failPeople && memberReads == 1 ? StoreUnavailable() : Json(members!);
            }
            Assert.EndsWith("/people", request.RequestUri.AbsolutePath);
            peopleReads++;
            return failPeople && peopleReads == 1 ? StoreUnavailable() : Json(People([person]));
        });
        using var model = new ParticipantsManagementViewModel(fixture.Context);
        var actor = Actor(model);
        members = new([actor]);

        await model.LoadAsync(default);

        Assert.True(model.ShowMembersRetry);
        Assert.False(model.EditCommand.CanExecute(actor));
        await model.RetryMembersCommand.ExecuteAsync(null);
        Assert.Equal(failPeople ? 1 : 2, memberReads);
        Assert.Equal(failPeople ? 2 : 1, peopleReads);
        Assert.False(model.ShowMembersRetry);
        Assert.True(model.EditCommand.CanExecute(actor));
        var reads = fixture.Requests.Count;
        await model.EditCommand.ExecuteAsync(actor);
        Assert.Equal(person.PersonId, model.PersonChoices.Single(choice => choice.Name == person.Name).PersonId);
        Assert.True(model.IsSelf);
        Assert.Equal(reads, fixture.Requests.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ParticipantEditorPreservesCommonPersonOrderAndResolvesAvailabilityByAccount(bool editSelf)
    {
        var expired = Person("対象者の人物") with { ValidTo = new DateOnly(2000, 1, 1) };
        var mine = Person("本人の人物");
        var available = Person("未対応の人物");
        using var fixture = new ManagementTestContext(_ => throw new InvalidOperationException("編集開始時の追加取得"), person: mine.PersonId);
        using var model = new ParticipantsManagementViewModel(fixture.Context);
        var actor = Actor(model) with { PersonId = mine.PersonId };
        var other = new MemberInfo(Guid.NewGuid(), "対象者", LedgerRole.Editor, expired.PersonId, Guid.NewGuid());
        ShowParticipants(model, new([actor, other]), expired, mine, available);

        await model.EditCommand.ExecuteAsync(editSelf ? actor : other);

        Assert.Equal(new Guid?[] { null, expired.PersonId, mine.PersonId, available.PersonId },
            model.PersonChoices.Select(choice => choice.PersonId));
        Assert.Equal(new[] { true, !editSelf, editSelf, true },
            model.PersonChoices.Select(choice => choice.IsSelectable));
        Assert.Equal(editSelf ? mine.PersonId : expired.PersonId, model.SelectedPerson?.PersonId);
        Assert.Empty(fixture.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnknownAssignedPersonIsRefreshedOnceAndNeverCleared(bool found)
    {
        MembersInfo? members = null;
        var unknown = Person("見つかった人物");
        var peopleReads = 0;
        using var fixture = new ManagementTestContext(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/members", StringComparison.Ordinal))
                return Json(members!);
            Assert.EndsWith("/people", request.RequestUri.AbsolutePath);
            return Json(People(++peopleReads == 2 && found ? [unknown] : []));
        });
        using var model = new ParticipantsManagementViewModel(fixture.Context);
        var actor = Actor(model);
        var other = actor with { AccountId = Guid.NewGuid(), Role = LedgerRole.Viewer, PersonId = unknown.PersonId };
        members = new([actor, other]);

        await model.LoadAsync(default);
        await model.EditCommand.ExecuteAsync(other);

        Assert.Equal(2, peopleReads);
        Assert.Equal(found ? unknown.Name : "取得できない人物", model.Rows[1].Person);
        Assert.Equal(unknown.PersonId, model.SelectedPerson?.PersonId);
        Assert.Equal(found, model.CanSave);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task SavedMemberWriteIsNotRepeatedWhenOnlyPeopleReadFails(bool exclude, bool unauthorized)
    {
        MembersInfo? written = null;
        var missing = Person("新たに対応した人物");
        var writes = 0;
        var reads = 0;
        using var fixture = new ManagementTestContext(request =>
        {
            if (request.Method == (exclude ? HttpMethod.Delete : HttpMethod.Patch))
            {
                writes++;
                return Json(written!);
            }
            if (request.RequestUri!.AbsolutePath == "/connect/token")
                return Json(new { error = "invalid_grant" }, HttpStatusCode.BadRequest);
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.EndsWith("/people", request.RequestUri.AbsolutePath);
            return ++reads == 1 ? unauthorized ? new(HttpStatusCode.Unauthorized) : StoreUnavailable()
                : Json(People([missing]));
        });
        using var model = new ParticipantsManagementViewModel(fixture.Context);
        var actor = Actor(model);
        var other = actor with { AccountId = Guid.NewGuid(), DisplayName = "変更対象", Role = LedgerRole.Viewer };
        var updated = other with { AccountId = Guid.NewGuid(), DisplayName = "別の参加者", PersonId = missing.PersonId };
        written = new(exclude ? [actor, updated] : [actor, other with { Role = LedgerRole.Editor }, updated]);
        ShowParticipants(model, new([actor, other]));

        await (exclude ? model.ExcludeCommand.ExecuteAsync(other) : model.EditCommand.ExecuteAsync(other));
        model.Role = nameof(LedgerRole.Editor);
        if (unauthorized)
        {
            var error = await Record.ExceptionAsync(() => model.SaveEditorAsync());
            Assert.True(error is AuthenticationRejectedException or AuthenticationContextChangedException);
            Assert.True(model.CanRestoreAuthentication);
        }
        else
        {
            Assert.True(await model.SaveEditorAsync());
            Assert.Equal(2, model.Rows.Count);
        }
        Assert.False(model.HasEditor);
        Assert.False(model.CanSave);
        Assert.True(model.ShowMembersRetry);
        Assert.Contains(exclude ? "除外しました" : "保存しました", model.ListError);
        Assert.False(model.EditCommand.CanExecute(other));

        if (unauthorized)
        {
            fixture.RestoreAuthentication();
            await fixture.Context.Api.GetLedgerAsync(fixture.Context.LedgerId);
            await model.ResumeAsync(default);
        }
        else
            await model.RetryMembersCommand.ExecuteAsync(null);

        Assert.Equal(1, writes);
        Assert.Equal(2, reads);
        Assert.Equal(written.Members, model.Info!.Members);
        Assert.Equal(missing.Name, model.Rows.Last().Person);
        Assert.False(model.ShowMembersRetry);
        Assert.False(model.CanRestoreAuthentication);
    }

    [Theory]
    [InlineData("Admin")]
    [InlineData("Viewer")]
    [InlineData("leave")]
    public async Task ConfirmedMemberEditClosesBeforePermissionLoginAndNeverResends(string recovery)
    {
        MembersInfo? written = null;
        using var fixture = new ManagementTestContext(request =>
        {
            if (request.Method == HttpMethod.Patch)
                return Json(written!);
            Assert.EndsWith("/people", request.RequestUri!.AbsolutePath);
            return Json(People([]));
        });
        using var model = new ParticipantsManagementViewModel(fixture.Context);
        var actor = Actor(model);
        var other = actor with { AccountId = Guid.NewGuid(), Role = LedgerRole.Viewer };
        written = new([actor, other with { Role = LedgerRole.Editor, Revision = Guid.NewGuid() }]);
        ShowParticipants(model, new([actor, other]));
        await model.EditCommand.ExecuteAsync(other);
        model.Role = nameof(LedgerRole.Editor);
        fixture.RejectPermissionAuthentication = true;

        await Assert.ThrowsAsync<AuthenticationRejectedException>(() => model.SaveEditorAsync());

        Assert.True(model.CanRestoreAuthentication);
        Assert.False(model.HasEditor);
        Assert.False(model.CanSave);
        Assert.Null(model.Info);
        Assert.Contains("保存しました", model.ListError);
        Assert.False(await model.SaveEditorAsync());
        if (recovery == "leave")
            model.Leave();
        else
        {
            fixture.RejectPermissionAuthentication = false;
            fixture.RestoreAuthentication();
            fixture.ConfirmedPermissions = new(Enum.Parse<LedgerRole>(recovery), null);
            await fixture.Context.Api.GetLedgerAsync(fixture.Context.LedgerId);
            await model.ResumeAsync(default);
        }

        Assert.False(model.HasEditor);
        Assert.False(model.CanRestoreAuthentication);
        Assert.Single(fixture.Requests, row => row.Method == HttpMethod.Patch);
        if (recovery == "Admin")
            Assert.Equal(written.Members, model.Info!.Members);
        else
        {
            Assert.Null(model.Info);
            Assert.Empty(model.Rows);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MemberPeopleReadCannotApplyAfterApiChangeOrAdminLoss(bool replaceApi)
    {
        ManagementTestContext? current = null;
        MembersInfo? members = null;
        using var fixture = new ManagementTestContext(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/members", StringComparison.Ordinal))
                return Json(members!);
            Assert.EndsWith("/people", request.RequestUri.AbsolutePath);
            if (replaceApi)
                current!.RestoreAuthentication();
            else
                current!.SetPermissions("Viewer", null);
            return Json(People([]));
        });
        using var model = new ParticipantsManagementViewModel(fixture.Context);
        current = fixture;
        members = new([Actor(model)]);
        try
        {
            await model.LoadAsync(default);
        }
        catch (Exception error) when (error is AuthenticationContextChangedException or OperationCanceledException)
        {
            // 旧Clientの寿命切れによって読取自体を取り消す場合もある。
        }
        Assert.Null(model.Info);
        Assert.Empty(model.Rows);
        Assert.False(model.CanUseMembers);
        Assert.False(model.CanRestoreAuthentication);
    }

    [Theory]
    [InlineData(false, false, false, false)]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, false, false)]
    [InlineData(true, false, true, false)]
    [InlineData(false, false, true, true)]
    [InlineData(true, false, false, true)]
    public async Task ParticipantNotFoundChecksPermissionsThenRefreshesWithoutRepeatingWrite(
        bool exclude, bool failPermission, bool failList, bool targetReturns)
    {
        var member = new MemberInfo(Guid.NewGuid(), "同名", LedgerRole.Viewer, null, Guid.NewGuid());
        MembersInfo? latest = null;
        var listReads = 0;
        using var fixture = new ManagementTestContext(request =>
        {
            if (request.Method == HttpMethod.Get)
            {
                Assert.EndsWith("/members", request.RequestUri!.AbsolutePath);
                listReads++;
                return failList && listReads == 1 ? StoreUnavailable() : Json(latest!);
            }
            Assert.Equal(exclude ? HttpMethod.Delete : HttpMethod.Patch, request.Method);
            return IndividualFailure(HttpStatusCode.NotFound);
        });
        using var model = new ParticipantsManagementViewModel(fixture.Context);
        var actor = Actor(model) with { DisplayName = member.DisplayName };
        latest = new(targetReturns ? [actor, member with { Revision = Guid.NewGuid() }] : [actor]);
        ShowParticipants(model, new([actor, member]));
        model.SelectedParticipant = model.Rows.Last();
        var command = exclude ? model.ExcludeCommand : model.EditCommand;
        await command.ExecuteAsync(model.SelectedMember);
        model.Role = "Editor";
        fixture.FailPermissionCheck = failPermission;

        Assert.False(await model.SaveEditorAsync());
        Assert.Equal(1, fixture.PermissionReads);
        if (failPermission)
        {
            Assert.Equal(0, listReads);
            Assert.False(model.CanSave);
            fixture.FailPermissionCheck = false;
            await model.RetryPermissionCheckAsync();
            Assert.Equal(2, fixture.PermissionReads);
        }
        if (failList)
        {
            Assert.Equal(2, model.Rows.Count);
            Assert.False(model.CanSave);
            Assert.True(model.ShowMembersRetry);
            Assert.True(model.CanRetryEditorRead);
            await model.RetryEditorReadAsync();
        }
        Assert.Equal(failList ? 2 : 1, listReads);
        Assert.Equal(LedgerRole.Admin, fixture.Context.Permissions?.CurrentRole);
        Assert.Equal(member, model.Editing);
        Assert.Equal("Editor", model.Role);
        Assert.Equal(targetReturns, model.CanSave);
        Assert.Equal(targetReturns ? member.AccountId : (Guid?)null, model.SelectedMember?.AccountId);
        Assert.False(model.ShowMembersRetry);
        if (!targetReturns)
            Assert.Contains("除外されています", model.EditorError);
        Assert.Single(fixture.Requests.Where(r => r.Method != HttpMethod.Get));
    }

    [Fact]
    public async Task ParticipantNotFoundClosingFailedRefreshAllowsOnlyListRetry()
    {
        var member = new MemberInfo(Guid.NewGuid(), "対象", LedgerRole.Viewer, null, Guid.NewGuid());
        MembersInfo? latest = null;
        var listReads = 0;
        using var fixture = new ManagementTestContext(request => request.Method != HttpMethod.Get
            ? IndividualFailure(HttpStatusCode.NotFound)
            : ++listReads == 1 ? StoreUnavailable() : Json(latest!));
        using var model = new ParticipantsManagementViewModel(fixture.Context);
        var actor = Actor(model);
        latest = new([actor]);
        ShowParticipants(model, new([actor, member]));
        model.SelectedParticipant = model.Rows.Last();
        await model.ExcludeCommand.ExecuteAsync(model.SelectedMember);
        Assert.False(await model.SaveEditorAsync());
        model.CloseEditor();
        Assert.False(model.ExcludeCommand.CanExecute(member));
        Assert.True(model.RetryMembersCommand.CanExecute(null));
        await model.RetryMembersCommand.ExecuteAsync(null);
        Assert.Null(model.SelectedMember);
        Assert.True(model.EditCommand.CanExecute(actor));
        Assert.False(model.ExcludeCommand.CanExecute(member));
        Assert.Equal(2, listReads);
        Assert.Single(fixture.Requests.Where(r => r.Method != HttpMethod.Get));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ParticipantNotFoundNeverReadsParticipantsAfterConfirmedDemotion(bool exclude)
    {
        var member = new MemberInfo(Guid.NewGuid(), "対象", LedgerRole.Viewer, null, Guid.NewGuid());
        using var fixture = new ManagementTestContext(request =>
        {
            Assert.NotEqual(HttpMethod.Get, request.Method);
            return IndividualFailure(HttpStatusCode.NotFound);
        });
        using var model = new ParticipantsManagementViewModel(fixture.Context);
        ShowParticipants(model, new([Actor(model), member]));
        fixture.ConfirmedPermissions = new(LedgerRole.Viewer, null);
        await (exclude ? model.ExcludeCommand : model.EditCommand).ExecuteAsync(member);
        Assert.False(await model.SaveEditorAsync());
        Assert.Equal(1, fixture.PermissionReads);
        Assert.Equal(LedgerRole.Viewer, fixture.Context.Permissions?.CurrentRole);
        Assert.False(model.CanSave);
        Assert.False(model.CanViewMembers);
        Assert.Empty(model.Rows);
        Assert.Single(fixture.Requests);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task ParticipantNotFoundWhenPersonReadFailsRetriesPeopleOnly(bool close)
    {
        var person = Person("未取得の人物");
        var member = new MemberInfo(Guid.NewGuid(), "除外対象", LedgerRole.Viewer, null, Guid.NewGuid());
        var another = member with { AccountId = Guid.NewGuid(), PersonId = person.PersonId };
        MembersInfo? latest = null;
        var peopleReads = 0;
        using var fixture = new ManagementTestContext(request => request.Method == HttpMethod.Delete
            ? IndividualFailure(HttpStatusCode.NotFound)
            : request.RequestUri!.AbsolutePath.EndsWith("/members", StringComparison.Ordinal) ? Json(latest!)
            : ++peopleReads == 1 ? StoreUnavailable() : Json(People([person])));
        using var model = new ParticipantsManagementViewModel(fixture.Context);
        var actor = Actor(model);
        latest = new([actor, another]);
        ShowParticipants(model, new([actor, member]));
        await model.ExcludeCommand.ExecuteAsync(member);
        Assert.False(await model.SaveEditorAsync());
        Assert.True(model.ShowMembersRetry);
        Assert.False(model.CanSave);
        if (close)
        {
            model.CloseEditor();
            await model.RetryMembersCommand.ExecuteAsync(null);
        }
        else
            await model.RetryEditorReadAsync();
        Assert.Equal(2, peopleReads);
        Assert.Single(fixture.Requests.Where(r => r.Path.EndsWith("/members", StringComparison.Ordinal)));
        Assert.Single(fixture.Requests.Where(r => r.Method == HttpMethod.Delete));
        Assert.Equal(another.AccountId, model.Rows.Last().Member.AccountId);
        Assert.Equal(person.Name, model.Rows.Last().Person);
        Assert.False(model.ShowMembersRetry);
        Assert.False(model.CanSave);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task ParticipantNotFoundThenPermission401RestoresEditOnlyWithoutRepeatingWrite(bool exclude)
    {
        var member = new MemberInfo(Guid.NewGuid(), "対象", LedgerRole.Viewer, null, Guid.NewGuid());
        MembersInfo? latest = null;
        using var fixture = new ManagementTestContext(request => request.Method != HttpMethod.Get
            ? IndividualFailure(HttpStatusCode.NotFound)
            : request.RequestUri!.AbsolutePath.EndsWith("/members", StringComparison.Ordinal)
                ? Json(latest!) : Json(People([])));
        using var model = new ParticipantsManagementViewModel(fixture.Context);
        var actor = Actor(model);
        latest = new([actor]);
        ShowParticipants(model, new([actor, member]));
        await (exclude ? model.ExcludeCommand : model.EditCommand).ExecuteAsync(member);
        model.Role = "Editor";
        fixture.RejectPermissionAuthentication = true;
        await Assert.ThrowsAsync<AuthenticationContextChangedException>(() => model.SaveEditorAsync());
        Assert.Equal(!exclude, model.CanRestoreAuthentication);

        if (!exclude)
        {
            fixture.RejectPermissionAuthentication = false;
            fixture.RestoreAuthentication();
            await fixture.Context.Api.GetLedgerAsync(fixture.Context.LedgerId);
            await model.ResumeAsync(default);
            Assert.Equal(member, model.Editing);
            Assert.Equal("Editor", model.Role);
            Assert.False(model.CanSave);
            Assert.Single(model.Rows);
            Assert.Contains("除外されています", model.EditorError);
        }
        Assert.Single(fixture.Requests.Where(r => r.Method != HttpMethod.Get));
    }

    [Fact]
    public async Task ParticipantRecoveryRetainsInputAndDisablesSaveWhenTargetIsMissing()
    {
        var member = new MemberInfo(Guid.NewGuid(), "参加者", LedgerRole.Viewer, null, Guid.NewGuid());
        MembersInfo? latest = null;
        using var fixture = new ManagementTestContext(request => request.RequestUri!.AbsolutePath.EndsWith("/people", StringComparison.Ordinal) ? Json(People([])) : Json(latest!));
        var actor = member with { AccountId = fixture.Context.AccountId, Role = LedgerRole.Admin };
        latest = new([actor]);
        using var model = new ParticipantsManagementViewModel(fixture.Context);
        ShowParticipants(model, new([actor, member]));
        await model.EditCommand.ExecuteAsync(member);
        model.Role = "Editor";

        await model.ResumeAsync(default);

        Assert.Equal("Editor", model.Role);
        Assert.Equal(member.Revision, model.Editing!.Revision);
        Assert.False(model.CanSave);
        Assert.True(model.RecoveryReadOnly);
    }

    [Theory]
    [InlineData(null)] [InlineData("members")] [InlineData("people")]
    public async Task ParticipantConflictKeepsRawChoiceAndOnlyExplicitReloadReadsCurrentCandidates(string? failure)
    {
        var member = new MemberInfo(Guid.NewGuid(), "参加者", LedgerRole.Viewer, null, Guid.NewGuid());
        var choice = Person("人物");
        var refreshed = member with { Role = LedgerRole.Admin, Revision = Guid.NewGuid() };
        MembersInfo? members = null;
        var fail = failure;
        using var fixture = new ManagementTestContext(request =>
        {
            if (request.Method == HttpMethod.Patch)
                return RevisionProblem();
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/members", StringComparison.Ordinal))
            {
                if (fail == "members")
                {
                    fail = null;
                    return StoreUnavailable();
                }
                return Json(members!);
            }
            Assert.EndsWith("/people", path);
            if (fail == "people")
            {
                fail = null;
                return StoreUnavailable();
            }
            return Json(new PeopleInfo([new(choice.PersonId, "人物", null, null, Guid.NewGuid())], Guid.NewGuid()));
        }, person: choice.PersonId);
        var actor = member with { AccountId = fixture.Context.AccountId, Role = LedgerRole.Admin, PersonId = choice.PersonId };
        members = new([actor, refreshed]);
        using var model = new ParticipantsManagementViewModel(fixture.Context);
        ShowParticipants(model, new([actor with { PersonId = null }, member]), choice);
        await model.EditCommand.ExecuteAsync(member);
        model.Role = "Editor";
        model.SelectedPerson = model.PersonChoices[1];
        Assert.False(await model.SaveEditorAsync());
        Assert.Equal("Editor", model.Role);
        Assert.Equal(choice.PersonId, model.SelectedPerson!.PersonId);
        Assert.Equal(member.Revision, model.Editing!.Revision);
        Assert.True(model.IsConflicted);
        Assert.True(model.RecoveryReadOnly);
        Assert.False(model.CanSave);
        Assert.Single(fixture.Requests);

        await model.ReloadConflictCommand.ExecuteAsync(null);
        if (failure is not null)
        {
            Assert.True(model.IsConflicted);
            Assert.Equal(member.Revision, model.Editing!.Revision);
            Assert.Equal(choice.PersonId, model.SelectedPerson!.PersonId);
            Assert.True(model.CanReloadConflict);
            Assert.False(model.CanSave);
            await model.ReloadConflictCommand.ExecuteAsync(null);
        }
        Assert.False(model.IsConflicted);
        Assert.Equal(refreshed, model.Editing!);
        Assert.Equal("Admin", model.Role);
        Assert.Null(model.SelectedPerson!.PersonId);
        Assert.False(model.PersonChoices.Single(person => person.PersonId == choice.PersonId).IsSelectable);
        Assert.True(model.CanSave);
        Assert.Equal(failure switch { null => 3, "people" => 5, _ => 4 }, fixture.Requests.Count);
        Assert.Single(fixture.Requests.Where(row => row.Method == HttpMethod.Patch));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task ParticipantExcludeConflictReloadsAndConfirmsCurrentTargetOrReturnsToList(bool removed)
    {
        var member = new MemberInfo(Guid.NewGuid(), "参加者", LedgerRole.Viewer, null, Guid.NewGuid());
        var fresh = member with { DisplayName = "再読込時", Role = LedgerRole.Editor, Revision = Guid.NewGuid() };
        MembersInfo? members = null;
        var deletes = 0;
        using var fixture = new ManagementTestContext(request =>
        {
            if (request.Method == HttpMethod.Get)
                return request.RequestUri!.AbsolutePath.EndsWith("/members", StringComparison.Ordinal)
                    ? Json(members!) : Json(People([]));
            Assert.Equal(HttpMethod.Delete, request.Method);
            Assert.Equal(member.AccountId, Guid.Parse(request.RequestUri!.Segments.Last()));
            Assert.Equal(deletes == 0 ? member.Revision : fresh.Revision, Guid.Parse(request.RequestUri.Query.Split('=').Last()));
            return ++deletes == 1 ? RevisionProblem() : Json(new MembersInfo([members!.Members[0]]));
        });
        using var model = new ParticipantsManagementViewModel(fixture.Context);
        var actor = Actor(model);
        members = new(removed ? [actor] : [actor, fresh]);
        ShowParticipants(model, new([actor, member]));
        await model.ExcludeCommand.ExecuteAsync(member);
        Assert.False(await model.SaveEditorAsync());
        Assert.Equal(member.Revision, model.Editing!.Revision);
        Assert.False(model.CanSave);
        Assert.True(model.IsConflicted);
        Assert.Single(fixture.Requests);
        // 人物表示の更新やダイアログの閉じ直しで、未取得の参加者行を最新扱いしない。
        model.CloseEditor();
        model.Apply(model.Info!, People([]));
        await model.EditCommand.ExecuteAsync(actor);
        Assert.True(model.CanSave);
        model.CloseEditor();
        await model.EditCommand.ExecuteAsync(member);
        Assert.False(model.CanSave);
        Assert.False(await model.SaveEditorAsync());
        model.CloseEditor();
        await model.ExcludeCommand.ExecuteAsync(member);
        await model.ReloadConflictCommand.ExecuteAsync(null);
        Assert.False(model.IsConflicted);
        Assert.Equal(3, fixture.Requests.Count);
        Assert.Equal(1, deletes);
        if (removed)
        {
            Assert.False(model.HasEditor);
            Assert.False(model.CanSave);
            Assert.NotNull(model.ListError);
        }
        else
        {
            Assert.Equal(fresh, model.Editing);
            Assert.Contains("再読込時", model.ExcludeNotice);
            Assert.True(model.CanSave);
            Assert.True(await model.SaveEditorAsync());
            Assert.Equal(2, deletes);
        }
        Assert.Single(model.Rows);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task ParticipantSuccessfulPatchRemainsSavedWhenPermissionConfirmationFailsOrDemotes(bool failed)
    {
        var member = new MemberInfo(Guid.NewGuid(), "参加者", LedgerRole.Viewer, null, Guid.NewGuid());
        MembersInfo? result = null;
        using var fixture = new ManagementTestContext(request => Json(result!));
        var actor = member with { AccountId = fixture.Context.AccountId, Role = LedgerRole.Admin };
        result = new([actor, member with { Role = LedgerRole.Editor, Revision = Guid.NewGuid() }]);
        fixture.FailPermissionCheck = failed;
        fixture.ConfirmedPermissions = new(LedgerRole.Viewer, null);
        using var model = new ParticipantsManagementViewModel(fixture.Context);
        ShowParticipants(model, new([actor, member]));
        await model.EditCommand.ExecuteAsync(member);
        model.Role = "Editor";
        Assert.True(await model.SaveEditorAsync());
        Assert.Equal(1, fixture.PermissionReads);
        Assert.Single(fixture.Requests.Where(row => row.Method == HttpMethod.Patch));
        Assert.False(model.CanSave);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task ParticipantAssignmentConflictRefreshesChoicesWithoutChangingInputOrRevision(bool failFirstRead)
    {
        var member = new MemberInfo(Guid.NewGuid(), "参加者", LedgerRole.Viewer, null, Guid.NewGuid());
        var choice = Person("人物");
        MembersInfo? members = null;
        var fail = failFirstRead;
        using var fixture = new ManagementTestContext(request =>
        {
            if (request.Method == HttpMethod.Patch)
                return new(HttpStatusCode.Conflict)
                {
                    Content = new StringContent("""{"type":"https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#person_already_assigned","title":"競合","status":409,"detail":"内部の文言","field":"personId"}""", System.Text.Encoding.UTF8, "application/problem+json")
                };
            Assert.EndsWith("/members", request.RequestUri!.AbsolutePath);
            if (fail)
            {
                fail = false;
                return StoreUnavailable();
            }
            return Json(members!);
        }, person: choice.PersonId);
        var actor = member with { AccountId = fixture.Context.AccountId, Role = LedgerRole.Admin, PersonId = choice.PersonId };
        members = new([actor, member with { Revision = Guid.NewGuid() }]);
        using var model = new ParticipantsManagementViewModel(fixture.Context);
        ShowParticipants(model, new([actor with { PersonId = null }, member]), choice);
        await model.EditCommand.ExecuteAsync(member);
        model.Role = "Editor";
        model.SelectedPerson = model.PersonChoices[1];
        Assert.False(await model.SaveEditorAsync());
        Assert.Equal("Editor", model.Role);
        Assert.Equal(member.Revision, model.Editing!.Revision);
        Assert.Equal(choice.PersonId, model.SelectedPerson!.PersonId);
        Assert.NotNull(model.PersonError);
        Assert.False(model.CanSave);
        if (failFirstRead)
        {
            Assert.True(model.CanRetryEditorRead);
            Assert.Equal("再試行", model.PrimaryText);
            await model.RetryEditorReadAsync();
        }
        Assert.False(model.CanRetryEditorRead);
        Assert.False(model.SelectedPerson!.IsSelectable);
        Assert.False(model.CanSave);
        Assert.Equal(choice.PersonId, model.SelectedPerson.PersonId);
        Assert.Equal(member.Revision, model.Editing!.Revision);
        model.SelectedPerson = model.PersonChoices[0];
        Assert.True(model.CanSave);
        Assert.Single(fixture.Requests.Where(row => row.Method == HttpMethod.Patch));
        Assert.Equal(failFirstRead ? 3 : 2, fixture.Requests.Count);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task ParticipantMissingPersonRefreshesPeopleOnlyAndRetainsOriginalInput(bool failFirstRead)
    {
        var member = new MemberInfo(Guid.NewGuid(), "参加者", LedgerRole.Viewer, null, Guid.NewGuid());
        var missing = Person("消えた人物");
        var assigned = Person("別の参加者の人物");
        var available = Person("選び直せる人物");
        var fail = failFirstRead;
        using var fixture = new ManagementTestContext(request =>
        {
            if (request.Method == HttpMethod.Patch)
                return MemberInputProblem("personId");
            var path = request.RequestUri!.AbsolutePath;
            Assert.EndsWith("/people", path);
            if (fail)
            {
                fail = false;
                return StoreUnavailable();
            }
            return Json(People([available, assigned]));
        }, person: assigned.PersonId);
        using var model = new ParticipantsManagementViewModel(fixture.Context);
        ShowParticipants(model, new([Actor(model) with { PersonId = assigned.PersonId }, member]), assigned, missing, available);
        await model.EditCommand.ExecuteAsync(member);
        model.Role = "Editor";
        model.SelectedPerson = model.PersonChoices.Single(person => person.PersonId == missing.PersonId);
        Assert.False(await model.SaveEditorAsync());
        Assert.Equal("Editor", model.Role);
        Assert.Equal(member.Revision, model.Editing!.Revision);
        Assert.Equal(missing.PersonId, model.SelectedPerson!.PersonId);
        Assert.Contains("存在しません", model.PersonError);
        Assert.False(model.CanSave);
        if (failFirstRead)
        {
            Assert.True(model.CanRetryEditorRead);
            Assert.Equal("再試行", model.PrimaryText);
            Assert.NotNull(model.EditorError);
            await model.RetryEditorReadAsync();
        }
        Assert.False(model.CanRetryEditorRead);
        Assert.Null(model.EditorError);
        Assert.Equal("Editor", model.Role);
        Assert.Equal(member.Revision, model.Editing!.Revision);
        Assert.Equal(missing.PersonId, model.SelectedPerson!.PersonId);
        Assert.False(model.SelectedPerson.IsSelectable);
        Assert.Equal(new Guid?[] { null, available.PersonId, assigned.PersonId, missing.PersonId },
            model.PersonChoices.Select(choice => choice.PersonId));
        Assert.False(model.PersonChoices.Single(choice => choice.PersonId == assigned.PersonId).IsSelectable);
        Assert.False(model.CanSave);
        model.SelectedPerson = model.PersonChoices.Single(choice => choice.PersonId == available.PersonId);
        Assert.True(model.CanSave);
        Assert.Single(fixture.Requests.Where(row => row.Method == HttpMethod.Patch));
        Assert.Equal(failFirstRead ? 3 : 2, fixture.Requests.Count);
    }

    [Theory]
    [InlineData("multiple", true)]
    [InlineData("role", true)]
    [InlineData("personId", false)]
    public async Task ParticipantInputErrorCannotAssumePersonMissingForOtherFieldsOrNullPerson(string kind, bool assign)
    {
        var member = new MemberInfo(Guid.NewGuid(), "参加者", LedgerRole.Viewer, null, Guid.NewGuid());
        var candidate = Person("人物");
        using var fixture = new ManagementTestContext(request => request.Method == HttpMethod.Patch
            ? MemberInputProblem(kind == "multiple" ? ["personId", "role"] : [kind])
            : throw new InvalidOperationException("不要な取得"));
        using var model = new ParticipantsManagementViewModel(fixture.Context);
        ShowParticipants(model, new([Actor(model), member]), candidate);
        await model.EditCommand.ExecuteAsync(member);
        model.Role = "Editor";
        if (assign)
            model.SelectedPerson = model.PersonChoices[1];
        Assert.False(await model.SaveEditorAsync());
        Assert.Equal("Editor", model.Role);
        Assert.Equal(member.Revision, model.Editing!.Revision);
        Assert.Equal(assign ? candidate.PersonId : (Guid?)null, model.SelectedPerson!.PersonId);
        Assert.Null(model.PersonError);
        Assert.NotNull(model.EditorError);
        Assert.False(model.CanRetryEditorRead);
        Assert.True(model.CanSave);
        Assert.Single(fixture.Requests);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task ParticipantImpossibleSelfProblemRetainsEditorAndAllowsManualRetry(bool exclude)
    {
        var member = new MemberInfo(Guid.NewGuid(), "参加者", LedgerRole.Viewer, null, Guid.NewGuid());
        var code = exclude ? "self_exclusion" : "self_role_change";
        using var fixture = new ManagementTestContext(request => new(HttpStatusCode.Forbidden)
            {
                Content = JsonContent.Create(new
                {
                    type = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#" + code,
                    status = 403,
                    title = "禁止",
                    detail = "非公開"
                }, mediaType: new("application/problem+json"))
            });
        using var model = new ParticipantsManagementViewModel(fixture.Context);
        ShowParticipants(model, new([Actor(model), member]));
        await (exclude ? model.ExcludeCommand.ExecuteAsync(member) : model.EditCommand.ExecuteAsync(member));
        model.Role = "Editor";
        for (var attempt = 0; attempt < 2; attempt++)
        {
            Assert.False(await model.SaveEditorAsync());
            Assert.Equal(member.Revision, model.Editing!.Revision);
            Assert.Equal("Editor", model.Role);
            Assert.Equal(exclude, model.IsExcluding);
            Assert.False(model.IsConflicted);
            Assert.NotNull(model.EditorError);
            Assert.True(model.CanSave);
        }
        Assert.Equal(0, fixture.PermissionReads);
        var writes = fixture.Requests.Where(row => row.Method != HttpMethod.Get).ToArray();
        Assert.Equal(2, writes.Length);
        Assert.Equal(writes[0], writes[1]);
    }

    private static HttpResponseMessage MemberInputProblem(params string[] fields) => new(HttpStatusCode.BadRequest)
    {
        Content = JsonContent.Create(new
        {
            type = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#invalid_input",
            status = 400, title = "入力不正", detail = "非公開",
            errors = fields.ToDictionary(field => field, _ => new[] { "非公開" })
        }, mediaType: new("application/problem+json"))
    };

    [Theory]
    [InlineData("reload", false)] [InlineData("reload", true)]
    [InlineData("reopenSame", false)] [InlineData("reopenSame", true)]
    [InlineData("assignment", false)] [InlineData("assignment", true)]
    [InlineData("retry", false)] [InlineData("retry", true)]
    [InlineData("missing", false)] [InlineData("missing", true)]
    [InlineData("missingRetry", false)] [InlineData("missingRetry", true)]
    public async Task ParticipantOldRefreshCannotChangeReplacementEditor(string operation, bool failed)
    {
        var member = new MemberInfo(Guid.NewGuid(), "元参加者", LedgerRole.Viewer, null, Guid.NewGuid());
        var replacement = member with { AccountId = Guid.NewGuid(), DisplayName = "別参加者", Revision = Guid.NewGuid() };
        var choice = Person("人物");
        MembersInfo? members = null;
        ParticipantsManagementViewModel? model = null;
        var reads = 0;
        var reopenSame = operation == "reopenSame";
        var reload = operation == "reload" || reopenSame;
        var missing = operation is "missing" or "missingRetry";
        var retry = operation is "retry" or "missingRetry";
        using var fixture = new ManagementTestContext(request =>
        {
            if (request.Method == HttpMethod.Patch)
                return reload ? RevisionProblem() : missing ? MemberInputProblem("personId") : new(HttpStatusCode.Conflict)
                {
                    Content = new StringContent("""{"type":"https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#person_already_assigned","title":"競合","status":409,"detail":"内部の文言","field":"personId"}""", System.Text.Encoding.UTF8, "application/problem+json")
                };
            Assert.EndsWith(missing ? "/people" : "/members", request.RequestUri!.AbsolutePath);
            if (++reads == 1 && retry)
                return StoreUnavailable();

            // 応答受信前に旧画面を破棄。ネットワークへ再入しない除外ダイアログを開く。
            model!.CloseEditor();
            Assert.True(model.ExcludeCommand.ExecuteAsync(reopenSame ? member : replacement).IsCompletedSuccessfully);
            return failed ? StoreUnavailable() : missing
                ? Json(new PeopleInfo([], Guid.NewGuid()))
                : Json(members!);
        });
        var actor = member with { AccountId = fixture.Context.AccountId, Role = LedgerRole.Admin };
        members = new([actor, member, replacement]);
        using var current = new ParticipantsManagementViewModel(fixture.Context);
        model = current;
        ShowParticipants(model, members, choice);
        await model.EditCommand.ExecuteAsync(member);
        model.Role = "Admin";
        model.SelectedPerson = model.PersonChoices[1];
        Assert.False(await model.SaveEditorAsync());
        if (reload)
            await model.ReloadConflictCommand.ExecuteAsync(null);
        else if (retry)
        {
            Assert.True(model.CanRetryEditorRead);
            await model.RetryEditorReadAsync();
        }

        Assert.True(model.IsExcluding);
        Assert.Equal(reopenSame ? member : replacement, model.Editing!);
        Assert.Equal(reopenSame, model.IsConflicted);
        Assert.Null(model.EditorError);
        Assert.Null(model.PersonError);
        Assert.False(model.CanRetryEditorRead);
        Assert.Equal(!reopenSame, model.CanSave);
        Assert.Single(fixture.Requests.Where(row => row.Method == HttpMethod.Patch));
        Assert.Equal(retry ? 2 : 1, reads);
    }

    [Fact]
    public async Task CancelledReadCannotStartAuthenticationOrApplyDataAndDisposeIsIdempotent()
    {
        using var fixture = new ManagementTestContext(_ => throw new InvalidOperationException());
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var reported = false;
        await fixture.Context.ReadAsync(() => throw new AuthenticationRejectedException(),
            cancelled.Token, _ => reported = true);
        Assert.False(reported);
        await Assert.ThrowsAsync<AuthenticationRejectedException>(() =>
            fixture.Context.ReadAsync(() => throw new AuthenticationRejectedException(), default, _ => reported = true));
        fixture.Context.Dispose();
        fixture.Context.Dispose();
        Assert.True(fixture.Context.IsDisposed);
        Assert.True(fixture.Context.Token.IsCancellationRequested);
        Assert.False(fixture.Context.CanOperate);
    }

    private static HttpResponseMessage InvitationStateProblem(string code) => new(HttpStatusCode.Conflict)
    {
        Content = JsonContent.Create(new
        {
            type = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#" + code,
            title = "競合", detail = "状態が変わりました。", status = 409, extension = new { extra = 1 }
        }, mediaType: new("application/problem+json"))
    };

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "not_found")]
    [InlineData(HttpStatusCode.Conflict, "invitation_expired")]
    [InlineData(HttpStatusCode.Conflict, "invitation_revoked")]
    [InlineData(HttpStatusCode.Conflict, "invitation_used")]
    public async Task InvitationReplayEndsAndRefreshesOnceWhenResultIsUnavailable(HttpStatusCode status, string code)
    {
        var writes = 0;
        using var fixture = new ManagementTestContext(request => request.Method == HttpMethod.Get
            ? Json(new LedgerInvitationsInfo([]))
            : ++writes == 1 ? new(HttpStatusCode.ServiceUnavailable)
            : status == HttpStatusCode.Conflict ? InvitationStateProblem(code) : IndividualFailure(HttpStatusCode.NotFound));
        using var model = new ParticipantsManagementViewModel(fixture.Context);

        await model.IssueCommand.ExecuteAsync(null);
        Assert.True(model.HasInvitationDraft);
        await model.IssueCommand.ExecuteAsync(null);

        Assert.Null(model.InvitationDraft);
        Assert.False(model.HasInvitationDraft);
        Assert.Contains("未確認", model.InvitationNotice);
        if (status == HttpStatusCode.Conflict)
            Assert.Contains(code switch { "invitation_expired" => "期限切れ", "invitation_revoked" => "取消済み", _ => "使用済み" }, model.InvitationNotice);
        Assert.Equal(status == HttpStatusCode.NotFound ? 1 : 0, fixture.PermissionReads);
        Assert.Equal(3, fixture.Requests.Count);
        Assert.Equal(fixture.Requests[0].Body, fixture.Requests[1].Body);
        Assert.Equal(fixture.Requests[0].Key, fixture.Requests[1].Key);
        Assert.Equal(HttpMethod.Get, fixture.Requests[2].Method);
    }

    [Fact]
    public async Task MisplacedAndOldInvitationStateProblemsKeepSameRequestUntilValidReplay()
    {
        var writes = 0;
        using var fixture = new ManagementTestContext(request => request.Method == HttpMethod.Get
            ? Json(new LedgerInvitationsInfo([]))
            : ++writes == 2 ? Json(new { code = "invitation_used" }, HttpStatusCode.Conflict)
            : InvitationStateProblem("invitation_used"));
        using var model = new ParticipantsManagementViewModel(fixture.Context);

        await model.IssueCommand.ExecuteAsync(null);
        var draft = model.InvitationDraft;
        Assert.NotNull(draft);
        await model.IssueCommand.ExecuteAsync(null);
        Assert.Same(draft, model.InvitationDraft);
        Assert.Equal(2, fixture.Requests.Count);
        await model.IssueCommand.ExecuteAsync(null);
        Assert.Null(model.InvitationDraft);
        Assert.Contains("使用済み", model.InvitationNotice);
        Assert.Contains("未確認", model.InvitationNotice);
        Assert.Equal(4, fixture.Requests.Count);
        Assert.All(fixture.Requests.Take(3), request => Assert.Equal($"\"{draft.RequestId:D}\"", request.Key));
        Assert.Equal(HttpMethod.Get, fixture.Requests[3].Method);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "valid")]
    [InlineData(HttpStatusCode.NotFound, "valid")]
    [InlineData(HttpStatusCode.TooManyRequests, "valid")]
    [InlineData(HttpStatusCode.Forbidden, "old")]
    [InlineData(HttpStatusCode.NotFound, "old")]
    [InlineData(HttpStatusCode.TooManyRequests, "old")]
    [InlineData(HttpStatusCode.Forbidden, "null")]
    [InlineData(HttpStatusCode.NotFound, "null")]
    [InlineData(HttpStatusCode.TooManyRequests, "null")]
    [InlineData(HttpStatusCode.Forbidden, "number")]
    [InlineData(HttpStatusCode.NotFound, "number")]
    [InlineData(HttpStatusCode.TooManyRequests, "number")]
    [InlineData(HttpStatusCode.NotFound, "empty")]
    [InlineData(HttpStatusCode.NotFound, "whitespace")]
    public async Task MisplacedInvitationInvalidKeepsSameRequestUntilValidReplay(HttpStatusCode status, string variant)
    {
        var writes = 0;
        using var fixture = new ManagementTestContext(request => request.Method == HttpMethod.Get
            ? Json(new LedgerInvitationsInfo([]))
            : ++writes <= 2 ? (variant == "old"
                ? Json(new { code = "invitation_invalid" }, status)
                : new(status)
                {
                    Content = JsonContent.Create(new
                    {
                        type = variant switch
                        {
                            "null" => (object?)null,
                            "number" => 7,
                            "empty" => "",
                            "whitespace" => " ",
                            _ => "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#invitation_invalid"
                        },
                        code = "invitation_invalid",
                        title = "招待不明", detail = "招待を確認できません。", status = 404
                    }, mediaType: new("application/problem+json"))
                })
            : InvitationStateProblem("invitation_used"));
        using var model = new ParticipantsManagementViewModel(fixture.Context);

        await model.IssueCommand.ExecuteAsync(null);
        var draft = model.InvitationDraft;
        Assert.NotNull(draft);
        await model.IssueCommand.ExecuteAsync(null);
        Assert.Same(draft, model.InvitationDraft);
        Assert.Equal(2, fixture.Requests.Count);
        await model.IssueCommand.ExecuteAsync(null);
        Assert.Null(model.InvitationDraft);
        Assert.Contains("使用済み", model.InvitationNotice);
        Assert.Contains("未確認", model.InvitationNotice);
        Assert.Equal(4, fixture.Requests.Count);
        Assert.All(fixture.Requests.Take(3), request => Assert.Equal($"\"{draft.RequestId:D}\"", request.Key));
        Assert.All(fixture.Requests.Take(3), request => Assert.Equal(fixture.Requests[0].Body, request.Body));
        Assert.Equal(HttpMethod.Get, fixture.Requests[3].Method);
    }

    [Theory]
    [InlineData("old")]
    [InlineData("status")]
    [InlineData("permissions")]
    [InlineData("empty")]
    public async Task InvalidInvitationNotFoundKeepsOriginalRequestUntilNormalReplay(string variant)
    {
        var writes = 0;
        using var fixture = new ManagementTestContext(request =>
        {
            if (request.Method == HttpMethod.Get)
                return Json(new LedgerInvitationsInfo([]));
            if (++writes > 2)
                return IndividualFailure(HttpStatusCode.NotFound);
            return variant switch
            {
                "old" => Json(new { code = "not_found", permissions = new { currentRole = (string?)null, myPersonId = (Guid?)null } }, HttpStatusCode.NotFound),
                "status" => new(HttpStatusCode.NotFound)
                {
                    Content = new StringContent("""{"type":"https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#not_found","title":"不存在","status":409,"detail":"確認できません。"}""", System.Text.Encoding.UTF8, "application/problem+json")
                },
                "permissions" => new(HttpStatusCode.NotFound)
                {
                    Content = new StringContent("""{"type":"https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#not_found","title":"不存在","status":404,"detail":"確認できません。","permissions":{"currentRole":null,"myPersonId":null}}""", System.Text.Encoding.UTF8, "application/problem+json")
                },
                _ => new(HttpStatusCode.NotFound)
            };
        });
        using var model = new ParticipantsManagementViewModel(fixture.Context);

        await model.IssueCommand.ExecuteAsync(null);
        var draft = model.InvitationDraft;
        Assert.NotNull(draft);
        Assert.True(model.IssueCommand.CanExecute(null));

        await model.IssueCommand.ExecuteAsync(null);
        Assert.Same(draft, model.InvitationDraft);
        Assert.Equal(0, fixture.PermissionReads);
        Assert.Equal(2, fixture.Requests.Count);
        Assert.True(model.IssueCommand.CanExecute(null));

        await model.IssueCommand.ExecuteAsync(null);
        Assert.Null(model.InvitationDraft);
        Assert.Equal(1, fixture.PermissionReads);
        Assert.Equal(4, fixture.Requests.Count);
        Assert.All(fixture.Requests.Take(3), request => Assert.Equal($"\"{draft.RequestId:D}\"", request.Key));
        Assert.All(fixture.Requests.Take(3), request => Assert.Equal(fixture.Requests[0].Body, request.Body));
        Assert.Equal(HttpMethod.Get, fixture.Requests[3].Method);
    }

    [Fact]
    public async Task InvitationRecoveryReadCannotApplyAfterLeaving()
    {
        ParticipantsManagementViewModel? model = null;
        var reads = 0;
        var writes = 0;
        using var fixture = new ManagementTestContext(request =>
        {
            if (request.Method != HttpMethod.Get)
                return ++writes == 1 ? new(HttpStatusCode.ServiceUnavailable) : InvitationStateProblem("invitation_revoked");
            if (++reads == 2)
                model!.Leave();
            return Json(new LedgerInvitationsInfo([]));
        });
        using var view = new ParticipantsManagementViewModel(fixture.Context);
        model = view;
        await view.OpenInvitationsCommand.ExecuteAsync(null);
        await view.IssueCommand.ExecuteAsync(null);
        await view.IssueCommand.ExecuteAsync(null);

        Assert.False(view.IsInvitations);
        Assert.Null(view.InvitationNotice);
        Assert.Null(view.InvitationDraft);
        Assert.Equal(2, writes);
        Assert.Equal(2, reads);
    }

    [Theory]
    [InlineData("Admin", false)]
    [InlineData("Admin", true)]
    [InlineData("Viewer", false)]
    [InlineData(null, false)]
    public async Task InvitationReplayNotFoundWaitsForPermissionRetryBeforeEnding(string? confirmedRole, bool failRefresh)
    {
        var now = DateTimeOffset.UtcNow;
        var invitation = new LedgerInvitationInfo(Guid.NewGuid(), now, now.AddDays(1));
        var reads = 0;
        var writes = 0;
        using var fixture = new ManagementTestContext(request => request.Method == HttpMethod.Get
            ? ++reads == 2 && failRefresh ? new(HttpStatusCode.ServiceUnavailable) : Json(new LedgerInvitationsInfo([invitation]))
            : ++writes == 1 ? new(HttpStatusCode.ServiceUnavailable) : IndividualFailure(HttpStatusCode.NotFound));
        using var model = new ParticipantsManagementViewModel(fixture.Context);
        fixture.Context.Api.MastersChanged += (_, _, _) => fixture.Context.RefreshPermissions();
        await model.OpenInvitationsCommand.ExecuteAsync(null);
        await model.IssueCommand.ExecuteAsync(null);
        var draft = model.InvitationDraft;
        Assert.NotNull(draft);
        fixture.FailPermissionCheck = true;

        await model.IssueCommand.ExecuteAsync(null);

        Assert.Same(draft, model.InvitationDraft);
        Assert.False(model.IssueCommand.CanExecute(null));
        Assert.StartsWith("招待の発行結果を確認できませんでした。", model.InvitationNotice);
        Assert.Contains(ManagementContext.PermissionCheckFailure, model.InvitationNotice);
        Assert.Equal(1, reads);
        Assert.Equal(2, writes);
        Assert.Equal("{}", fixture.Requests[1].Body);
        Assert.Equal(fixture.Requests[1].Body, fixture.Requests[2].Body);
        Assert.Equal($"\"{draft.RequestId:D}\"", fixture.Requests[1].Key);
        Assert.Equal(fixture.Requests[1].Key, fixture.Requests[2].Key);
        Assert.True(model.RetryInvitationsCommand.CanExecute(null));

        await model.RetryInvitationsCommand.ExecuteAsync(null);
        Assert.Same(draft, model.InvitationDraft);
        Assert.Equal(1, reads);
        Assert.Equal(2, writes);

        Assert.Equal(2, fixture.PermissionReads);
        fixture.FailPermissionCheck = false;
        fixture.ConfirmedPermissions = new(confirmedRole is { } confirmedRoleName ? Enum.Parse<LedgerRole>(confirmedRoleName) : null, null);
        if (confirmedRole is null)
            await Assert.ThrowsAsync<LedgerRequestException>(() => model.RetryInvitationsCommand.ExecuteAsync(null));
        else
            await model.RetryInvitationsCommand.ExecuteAsync(null);

        Assert.Equal(3, fixture.PermissionReads);
        Assert.Null(model.InvitationDraft);
        Assert.Equal(2, writes);
        Assert.Equal(confirmedRole == "Admin" ? 2 : 1, reads);
        if (confirmedRole != "Admin")
        {
            Assert.False(model.IssueCommand.CanExecute(null));
            Assert.Empty(model.InvitationRows);
            Assert.Contains("確認できませんでした", model.InvitationNotice);
            fixture.SetPermissions("Admin", null);
            Assert.Null(model.InvitationDraft);
            return;
        }

        Assert.Contains("元の発行結果は未確認", model.InvitationNotice);
        Assert.Equal(invitation, Assert.Single(model.InvitationRows).Invitation);
        Assert.Equal(failRefresh, model.InvitationsRefreshFailed);
        Assert.Equal(!failRefresh, model.IssueCommand.CanExecute(null));
        if (failRefresh)
        {
            await model.RetryInvitationsCommand.ExecuteAsync(null);
            Assert.Equal(3, reads);
        }

        Assert.True(model.IssueCommand.CanExecute(null));
        await model.IssueCommand.ExecuteAsync(null);
        Assert.Equal(3, writes);
        Assert.Equal("{}", fixture.Requests[2].Body);
        Assert.Equal("{}", fixture.Requests[^1].Body);
        Assert.NotNull(fixture.Requests[^1].Key);
        Assert.NotEqual(fixture.Requests[2].Key, fixture.Requests[^1].Key);
    }

    [Fact]
    public async Task InvitationReplayNotFoundSurvivesAuthenticationLossDuringPermissionCheck()
    {
        var writes = 0;
        using var fixture = new ManagementTestContext(request => request.Method == HttpMethod.Get
            ? Json(new LedgerInvitationsInfo([]))
            : ++writes == 1 ? new(HttpStatusCode.ServiceUnavailable) : IndividualFailure(HttpStatusCode.NotFound));
        using var model = new ParticipantsManagementViewModel(fixture.Context);
        await model.OpenInvitationsCommand.ExecuteAsync(null);
        await model.IssueCommand.ExecuteAsync(null);
        var draft = model.InvitationDraft;
        Assert.NotNull(draft);
        fixture.RejectPermissionAuthentication = true;

        await Assert.ThrowsAsync<AuthenticationContextChangedException>(() => model.IssueCommand.ExecuteAsync(null));

        Assert.Same(draft, model.InvitationDraft);
        Assert.True(model.CanRestoreAuthentication);
        Assert.True(model.InvitationReplayNotFound);
        Assert.False(model.IssueCommand.CanExecute(null));
        Assert.Equal(2, writes);

        fixture.RejectPermissionAuthentication = false;
        fixture.RestoreAuthentication();
        await fixture.Context.Api.GetLedgerAsync(fixture.Context.LedgerId);
        await model.ResumeAsync(default);

        Assert.Null(model.InvitationDraft);
        Assert.False(model.InvitationReplayNotFound);
        Assert.Contains("元の発行結果は未確認", model.InvitationNotice);
        Assert.Equal(2, writes);
        Assert.Equal(HttpMethod.Get, fixture.Requests[^1].Method);
    }

    [Fact]
    public async Task FailedInvitationRefreshKeepsTheListAndDisablesWrites()
    {
        var now = DateTimeOffset.UtcNow;
        var invitation = new LedgerInvitationInfo(Guid.NewGuid(), now, now.AddDays(1));
        var reads = 0;
        var writes = 0;
        using var fixture = new ManagementTestContext(request => request.Method == HttpMethod.Get
            ? ++reads == 2 ? new(HttpStatusCode.ServiceUnavailable) : Json(new LedgerInvitationsInfo([invitation]))
            : ++writes == 1 ? new(HttpStatusCode.ServiceUnavailable)
            : InvitationStateProblem("invitation_expired"));
        using var model = new ParticipantsManagementViewModel(fixture.Context);
        await model.OpenInvitationsCommand.ExecuteAsync(null);
        await model.IssueCommand.ExecuteAsync(null);
        await model.IssueCommand.ExecuteAsync(null);

        Assert.Equal(invitation, Assert.Single(model.InvitationRows).Invitation);
        Assert.Null(model.InvitationDraft);
        Assert.False(model.IssueCommand.CanExecute(null));
        Assert.False(model.CancelCommand.CanExecute(model.InvitationRows[0].Invitation));
        Assert.Equal(2, reads);
        Assert.Equal(2, writes);
        Assert.True(model.InvitationsRefreshFailed);
        Assert.True(model.RetryInvitationsCommand.CanExecute(null));
        Assert.Contains("期限切れ", model.InvitationNotice);
        Assert.Contains("未確認", model.InvitationNotice);

        await model.RetryInvitationsCommand.ExecuteAsync(null);
        Assert.Contains("期限切れ", model.InvitationNotice);
        Assert.Contains("未確認", model.InvitationNotice);

        Assert.False(model.InvitationsRefreshFailed);
        Assert.False(model.RetryInvitationsCommand.CanExecute(null));
        Assert.True(model.IssueCommand.CanExecute(null));
        Assert.True(model.CancelCommand.CanExecute(model.InvitationRows[0].Invitation));
        Assert.Equal(3, reads);
        Assert.Equal(2, writes);
        Assert.Equal(HttpMethod.Get, fixture.Requests[^1].Method);
    }

    [Theory]
    [InlineData("person", 503, null)] [InlineData("person", 409, null)]
    [InlineData("person", 429, 403)] [InlineData("person", 429, 404)] [InlineData("person", 429, 429)]
    [InlineData("category", 503, null)] [InlineData("category", 409, null)]
    [InlineData("category", 429, 403)] [InlineData("category", 429, 404)] [InlineData("category", 429, 429)]
    [InlineData("payment", 503, null)] [InlineData("payment", 409, null)]
    [InlineData("payment", 429, 403)] [InlineData("payment", 429, 404)] [InlineData("payment", 429, 429)]
    [InlineData("person", 400, 429)] [InlineData("category", 400, 403)] [InlineData("payment", 400, 404)]
    [InlineData("person", 409, 409)] [InlineData("category", 409, 409)] [InlineData("payment", 409, 409)]
    public async Task CreationSeparatesDefiniteRejectionFromUnknownAndEndedReplay(string kind, int definiteStatus, int? wrongStatus)
    {
        var owner = Guid.NewGuid();
        var people = new PeopleInfo([new(owner, "本人", null, null, Guid.NewGuid())], Guid.NewGuid());
        var payments = new PaymentMethodsInfo([], [new(owner, Guid.NewGuid())]);
        var writes = 0;
        using var fixture = new ManagementTestContext(request =>
        {
            if (request.Method == HttpMethod.Get)
                return request.RequestUri!.AbsolutePath.EndsWith("/people", StringComparison.Ordinal) ? Json(people) : Json(payments);
            writes++;
            if (writes is 1 or 3)
                return definiteStatus switch
                {
                    400 => InputProblem(HttpStatusCode.BadRequest),
                    409 => DuplicateName(HttpStatusCode.Conflict),
                    429 => new(HttpStatusCode.TooManyRequests),
                    _ => ManagementTestContext.StoreUnavailable()
                };
            if (writes == 2)
            {
                // 行版競合はPATCH/DELETE専用。初回POSTなら同じ要求ID・本文でのみ再送する。
                if (wrongStatus == 409)
                    return RevisionProblem();
                if (wrongStatus is { } status)
                    return definiteStatus == 400 ? InputProblem((HttpStatusCode)status) : DuplicateName((HttpStatusCode)status);
                throw new HttpRequestException("応答を取得できません");
            }
            return new HttpResponseMessage(HttpStatusCode.Conflict)
            {
                Content = new StringContent("""{"type":"https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#created_result_deleted","title":"作成結果の削除","status":409,"detail":"作成済みのデータは削除されています。"}""", System.Text.Encoding.UTF8, "application/problem+json")
            };
        }, person: owner);
        const string input = "保持する入力";
        if (kind == "person")
        {
            using var model = new PeopleManagementViewModel(fixture.Context);
            model.Apply(people);
            await model.AddCommand.ExecuteAsync(null);
            model.Name = input;
            await VerifyAsync(() => model.SaveEditorAsync(null, null), () => (model.PrimaryText, model.CloseText, model.Name, model.RecoveryReadOnly), () => model.SaveError);
        }
        else if (kind == "category")
        {
            using var model = new CategoriesManagementViewModel(fixture.Context);
            model.Apply(Categories);
            await model.AddCommand.ExecuteAsync(null);
            model.Name = input;
            await VerifyAsync(() => model.SaveEditorAsync(null, null), () => (model.PrimaryText, model.CloseText, model.Name, model.RecoveryReadOnly), () => model.SaveError);
        }
        else
        {
            using var model = new PaymentMethodsManagementViewModel(fixture.Context);
            await model.LoadAsync(default);
            await model.AddCommand.ExecuteAsync(null);
            model.SelectedOwner = model.Owners.Single();
            model.Name = input;
            await VerifyAsync(() => model.SaveEditorAsync(null, null), () => (model.PrimaryText, model.CloseText, model.Name, model.RecoveryReadOnly), () => model.SaveError);
        }

        static HttpResponseMessage InputProblem(HttpStatusCode status) => new(status)
        {
            Content = new StringContent("""{"type":"https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#invalid_input","title":"入力不正","status":400,"detail":"名前を確認してください。","errors":{"name":["入力不正"]}}""",
                System.Text.Encoding.UTF8, "application/problem+json")
        };

        static HttpResponseMessage DuplicateName(HttpStatusCode status) => new(status)
        {
            Content = new StringContent("""{"type":"https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#duplicate_name","title":"同名","status":409,"detail":"名前を確認してください。","field":"name"}""",
                System.Text.Encoding.UTF8, "application/problem+json")
        };

        async Task VerifyAsync(Func<Task<bool>> save, Func<(string, string, string, bool)> buttonsAndInput, Func<string?> notice)
        {
            var permissionReads = fixture.PermissionReads;
            Assert.False(await save());
            Assert.Equal(("登録", "キャンセル", input, false), buttonsAndInput());
            Assert.Equal(1, writes);

            Assert.False(await save());
            Assert.Equal(("再試行", "結果未確認のまま閉じる", input, true), buttonsAndInput());
            Assert.False(await save());
            Assert.Equal(("再試行", "結果未確認のまま閉じる", input, true), buttonsAndInput());
            Assert.Equal(3, writes);
            Assert.StartsWith("保存結果を確認できませんでした。", notice());
            if (definiteStatus is 400 or 409)
                Assert.Equal("保存結果を確認できませんでした。", notice()); // 欄固有の理由は欄だけに示す。
            else
                Assert.Contains(definiteStatus == 503 ? "一時的に利用できません" : "回数", notice());

            Assert.False(await save());
            Assert.Equal(("", "閉じる", input, true), buttonsAndInput());
            Assert.DoesNotContain("保存結果を確認できませんでした", notice());
            Assert.Contains("削除", notice());
            var posts = fixture.Requests.Where(r => r.Method == HttpMethod.Post).ToArray();
            Assert.Equal(4, posts.Length);
            Assert.Equal(permissionReads, fixture.PermissionReads);
            Assert.NotNull(posts[0].Key);
            Assert.NotNull(posts[1].Key);
            Assert.NotEqual(posts[0].Key, posts[1].Key);
            Assert.Equal(posts[1], posts[2]);
            Assert.Equal(posts[1], posts[3]);
        }
    }

    private static HttpResponseMessage ForbiddenProblem() => new(HttpStatusCode.Forbidden)
    {
        Content = JsonContent.Create(new
        {
            type = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#forbidden",
            title = "権限不足", detail = "操作できません。", status = 403
        }, mediaType: new("application/problem+json"))
    };

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, "duplicate", "application/json")]
    [InlineData(HttpStatusCode.Forbidden, "old", "application/json")]
    [InlineData(HttpStatusCode.Forbidden, "status", "application/problem+json")]
    [InlineData(HttpStatusCode.Forbidden, "permissions", "application/problem+json")]
    [InlineData(HttpStatusCode.Forbidden, "empty", "application/problem+json")]
    [InlineData(HttpStatusCode.Forbidden, "empty", "application/json")]
    [InlineData(HttpStatusCode.Forbidden, "empty", "application/vnd.monetail+json")]
    public async Task MalformedBoundaryJsonKeepsTheInitialCreationRequestAcrossExplicitRetries(HttpStatusCode status, string variant, string mediaType)
    {
        using var fixture = new ManagementTestContext(_ => new(status)
        {
            Content = new StringContent(variant switch
            {
                "empty" => "",
                "duplicate" => """{"code":"invalid_input","code":"invalid_input"}""",
                "old" => """{"code":"forbidden"}""",
                "status" => """{"type":"https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#forbidden","title":"拒否","status":409,"detail":"確認してください。"}""",
                _ => """{"type":"https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#forbidden","title":"拒否","status":403,"detail":"確認してください。","permissions":null}"""
            }, System.Text.Encoding.UTF8, mediaType)
        });
        using var model = new CategoriesManagementViewModel(fixture.Context);
        model.Apply(Categories);
        await model.AddCommand.ExecuteAsync(null);
        model.Name = "保持する入力";

        for (var attempt = 1; attempt <= 3; attempt++)
        {
            Assert.False(await model.SaveEditorAsync(null, null));
            Assert.Equal(("再試行", "結果未確認のまま閉じる", "保持する入力", true),
                (model.PrimaryText, model.CloseText, model.Name, model.RecoveryReadOnly));
            Assert.Equal(attempt, fixture.Requests.Count);
            var first = fixture.Requests[0];
            Assert.Equal(HttpMethod.Post, first.Method);
            Assert.NotNull(first.Key);
            Assert.NotNull(first.Body);
            Assert.Equal(first, fixture.Requests[^1]);
        }
        Assert.Equal(0, fixture.PermissionReads);
    }

    [Theory]
    [InlineData("person", "initial")]
    [InlineData("person", "replay")]
    [InlineData("person", "demotion")]
    [InlineData("category", "initial")]
    [InlineData("category", "replay")]
    [InlineData("category", "demotion")]
    [InlineData("payment", "initial")]
    [InlineData("payment", "replay")]
    [InlineData("payment", "demotion")]
    public async Task CreationStopsWithItsReasonUntilAnExplicitNewOperation(string kind, string reason)
    {
        var unknown = reason == "replay";
        var expectedWrites = reason == "demotion" ? 0 : unknown ? 2 : 1;
        var owner = Guid.NewGuid();
        var people = new PeopleInfo([new(owner, "本人", null, null, Guid.NewGuid())], Guid.NewGuid());
        var payments = new PaymentMethodsInfo([], [new(owner, Guid.NewGuid())]);
        var writes = 0;
        using var fixture = new ManagementTestContext(request =>
        {
            if (request.Method == HttpMethod.Get)
            {
                var path = request.RequestUri!.AbsolutePath;
                return path.EndsWith("/people", StringComparison.Ordinal) ? Json(people)
                    : path.EndsWith("/categories", StringComparison.Ordinal) ? Json(Categories)
                    : Json(payments);
            }
            writes++;
            if (unknown && writes == 1)
                throw new HttpRequestException("応答を取得できません");
            if (writes > expectedWrites)
                return new HttpResponseMessage(HttpStatusCode.BadRequest)
                {
                    Content = new StringContent("""{"type":"https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#invalid_input","title":"入力不正","status":400,"detail":"確認してください。"}""", System.Text.Encoding.UTF8, "application/problem+json")
                };
            return new(HttpStatusCode.UnprocessableEntity)
            {
                Content = new StringContent("""{"type":"https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#request_conflict","title":"要求の競合","status":422,"detail":"要求を確認してください。"}""",
                    System.Text.Encoding.UTF8, "application/problem+json")
            };
        }, person: owner);
        const string input = "保持する入力";
        if (kind == "person")
        {
            using var model = new PeopleManagementViewModel(fixture.Context);
            model.Apply(people);
            await VerifyAsync(() => model.AddCommand.ExecuteAsync(null), model.CloseEditor,
                () => model.SaveEditorAsync(null, null), () => model.ResumeAsync(default),
                () => (model.PrimaryText, model.CloseText, model.Name, model.SaveError, model.CanSave),
                () => model.Name = input);
        }
        else if (kind == "category")
        {
            using var model = new CategoriesManagementViewModel(fixture.Context);
            model.Apply(Categories);
            await VerifyAsync(() => model.AddCommand.ExecuteAsync(null), model.CloseEditor,
                () => model.SaveEditorAsync(null, null), () => model.ResumeAsync(default),
                () => (model.PrimaryText, model.CloseText, model.Name, model.SaveError, model.CanSave),
                () => model.Name = input);
        }
        else
        {
            using var model = new PaymentMethodsManagementViewModel(fixture.Context);
            await model.LoadAsync(default);
            await VerifyAsync(() => model.AddCommand.ExecuteAsync(null), model.CloseEditor,
                () => model.SaveEditorAsync(null, null), () => model.ResumeAsync(default),
                () => (model.PrimaryText, model.CloseText, model.Name, model.SaveError, model.CanSave),
                () =>
                {
                    model.SelectedOwner = model.Owners.Single();
                    model.Name = input;
                });
        }

        async Task VerifyAsync(Func<Task> add, Action close, Func<Task<bool>> save, Func<Task> resume,
            Func<(string Primary, string Close, string Name, string? Error, bool CanSave)> state, Action enter)
        {
            await add();
            enter();
            if (reason == "demotion")
            {
                // 復帰先APIの権限通知が一覧の再取得より先になる経路。
                fixture.RestoreAuthentication();
                fixture.SetPermissions("Viewer", owner);
            }
            else
            {
                if (unknown)
                {
                    Assert.False(await save());
                    Assert.Equal("再試行", state().Primary);
                }
                Assert.False(await save());
            }
            var rejected = fixture.Requests.Where(request => request.Method == HttpMethod.Post).ToArray();
            Assert.Equal(expectedWrites, rejected.Length);
            Assert.All(rejected, request => Assert.NotNull(request.Key));
            Assert.All(rejected, request => Assert.Equal(rejected[0].Key, request.Key));
            Assert.Equal(("", "閉じる", input, false), (state().Primary, state().Close, state().Name, state().CanSave));
            var message = state().Error;
            Assert.Contains(reason switch
            {
                "demotion" => "現在の権限ではこの編集を保存できません。",
                "replay" => "保存結果を確認できませんでした",
                _ => "保存要求の内容が一致しません"
            }, message);
            Assert.False(await save());
            if (reason != "demotion")
            {
                fixture.RestoreAuthentication();
                fixture.SetPermissions("Viewer", owner);
            }
            await resume();
            Assert.Equal(message, state().Error);
            fixture.SetPermissions("Admin", owner);
            await resume();
            Assert.Equal(("", "閉じる", input, false), (state().Primary, state().Close, state().Name, state().CanSave));
            Assert.Equal(message, state().Error);
            Assert.False(await save());
            Assert.Equal(expectedWrites, writes);
            close();
            await add();
            enter();
            Assert.False(await save());
            Assert.Equal(expectedWrites + 1, writes);
            Assert.NotNull(fixture.Requests[^1].Key);
            Assert.All(rejected, request => Assert.NotEqual(request.Key, fixture.Requests[^1].Key));
            Assert.Equal(input, state().Name);
            Assert.True(state().CanSave); // 別の追加操作の通常400では入力修正・再送信が可能。
        }
    }

    [Fact]
    public async Task ConfirmedInvitationLeaveDiscardsDraftAndNewIssueGetsNewId()
    {
        using var fixture = new ManagementTestContext(_ => new(HttpStatusCode.ServiceUnavailable));
        using var model = new ParticipantsManagementViewModel(fixture.Context);
        await model.IssueCommand.ExecuteAsync(null);
        Assert.NotNull(model.InvitationDraft);
        Assert.Single(fixture.Requests);

        model.Leave();

        Assert.Null(model.InvitationDraft);
        Assert.Single(fixture.Requests);
        await model.IssueCommand.ExecuteAsync(null);
        Assert.All(fixture.Requests, request => Assert.Equal("{}", request.Body));
        Assert.All(fixture.Requests, request => Assert.NotNull(request.Key));
        Assert.NotEqual(fixture.Requests[0].Key, fixture.Requests[1].Key);
    }
}
