using Monetail.Domain.Ledgers;
using Monetail.Windows.Authentication;
using System.Net;
using System.Net.Http.Json;
using Monetail.Windows.Client;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Management;
using Xunit;

namespace Monetail.Windows.Presentation.Tests;

public sealed class PeopleManagementViewModelTests
{
    private static readonly PersonInfo Person = new(Guid.NewGuid(), "本人", null, null, Guid.NewGuid());
    private static readonly PersonInfo Other = new(Guid.NewGuid(), "別の人物", null, null, Guid.NewGuid());
    private static readonly PeopleInfo People = new([Person, Other], Guid.NewGuid());

    [Fact]
    public void DisplayPromotesOnlyTheCurrentPersonAndOrderEditingKeepsTheFullArray()
    {
        var a = new PersonInfo(Guid.Parse("00000000-0000-4000-8000-000000000001"), "A", null, null, Guid.NewGuid());
        var b = a with { PersonId = Guid.Parse("00000000-0000-4000-8000-000000000002"), Name = "B" };
        var c = a with { PersonId = Guid.Parse("00000000-0000-4000-8000-000000000003"), Name = "C" };
        var expired = a with { PersonId = Guid.NewGuid(), Name = "期限外", ValidTo = DateOnly.MinValue };
        using var fixture = new ManagementTestContext(_ => throw new InvalidOperationException(), person: b.PersonId);
        using var model = new PeopleManagementViewModel(fixture.Context);
        model.Apply(new([c, expired, a, b], Guid.NewGuid()));

        Assert.Equal(new[] { b, c, a }, model.Rows.Select(row => row.Person));
        model.IncludeInactive = true;
        Assert.Equal(new[] { b, c, expired, a }, model.Rows.Select(row => row.Person));
        model.IncludeInactive = false;
        model.OrderCommand.Execute(null);
        Assert.Equal(new[] { c, expired, a, b }, model.OrderRows.Select(row => row.Person));
        Assert.Empty(fixture.Requests);
    }

    [Fact]
    public async Task SelectionCommandsAndClientValidationKeepRawInput()
    {
        using var fixture = new Fixture(_ => throw new InvalidOperationException("検証失敗時は通信しない"));
        var model = fixture.Model;
        model.Apply(People);
        Assert.False(model.EditCommand.CanExecute(null));
        model.Selected = model.Rows[0];
        Assert.True(model.EditCommand.CanExecute(null));
        await model.EditCommand.ExecuteAsync(null);
        Assert.Same(Person, model.Editing);
        model.Name = "  ";
        model.FromText = "未確定";
        Assert.False(await model.SaveEditorAsync(null, null));
        Assert.Equal("  ", model.Name);
        Assert.Equal("未確定", model.FromText);
        Assert.Equal("人物名を入力してください。", model.NameError);
        Assert.Same(Person, model.Editing);
        fixture.Context.IsBusy = true;
        Assert.False(model.CanSave);
        fixture.Context.IsBusy = false;
        Assert.True(model.CanSave);
    }

    [Fact]
    public async Task CreateRetryRetainsClientDraftAndSameRequestBodyAfterUnknownResult()
    {
        var bodies = new List<string>();
        using var fixture = new Fixture(request =>
        {
            bodies.Add(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
            return bodies.Count == 1 ? new(HttpStatusCode.ServiceUnavailable) : Json(People);
        });
        fixture.Model.Apply(People);
        await fixture.Model.AddCommand.ExecuteAsync(null);
        fixture.Model.Name = "  新しい人  ";
        Assert.False(await fixture.Model.SaveEditorAsync(null, null));
        var draft = fixture.Model.Creation;
        Assert.NotNull(draft);
        Assert.True(await fixture.Model.SaveEditorAsync(null, null));
        Assert.Same(draft, fixture.Model.Creation);
        Assert.Equal(bodies[0], bodies[1]);
        Assert.Equal("  新しい人  ", fixture.Model.Name);
    }

    [Theory]
    [InlineData(413)]
    [InlineData(415)]
    public async Task InitialBoundaryRefusalPreservesTheFormAndOnlyCapacityBlocksEquivalentPayloads(int status)
    {
        var ids = new List<string>();
        using var fixture = new Fixture(request =>
        {
            ids.Add(request.Headers.GetValues("Idempotency-Key").Single());
            return ids.Count == 1 ? new((HttpStatusCode)status) : Json(People);
        });
        var model = fixture.Model;
        model.Apply(People);
        await model.AddCommand.ExecuteAsync(null);
        model.Name = "  ああ  ";
        Assert.False(await model.SaveEditorAsync(null, null));
        Assert.Null(model.Creation);
        Assert.Equal("  ああ  ", model.Name);
        Assert.Contains(status == 413 ? "容量" : "形式", model.SaveError);
        Assert.Single(ids);
        if (status == 413)
        {
            model.Name = "いい"; // 異なる名前でもJSON上のバイト数は同じ。
            Assert.False(model.CanSubmit);
            Assert.False(await model.SaveEditorAsync(null, null));
            Assert.Single(ids);
            model.Name = "aa";
            model.FromText = "  存在しない日  ";
            Assert.False(model.CanSubmit);
            Assert.False(await model.SaveEditorAsync(null, null));
            Assert.Single(ids);
            model.FromText = "";
        }
        Assert.True(model.CanSubmit);
        Assert.True(await model.SaveEditorAsync(null, null));
        Assert.Equal(2, ids.Distinct().Count());
    }

    [Theory]
    [InlineData(413)]
    [InlineData(415)]
    public async Task UnknownCreationKeepsItsFrozenIdentityAfterBoundaryRefusal(int status)
    {
        var bodies = new List<string>();
        using var fixture = new Fixture(request =>
        {
            bodies.Add(request.Headers.GetValues("Idempotency-Key").Single() + "\n" +
                request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
            return new(bodies.Count == 1 ? HttpStatusCode.BadGateway : (HttpStatusCode)status);
        });
        var model = fixture.Model;
        model.Apply(People);
        await model.AddCommand.ExecuteAsync(null);
        model.Name = "作成";
        Assert.False(await model.SaveEditorAsync(null, null));
        var original = model.Creation;
        Assert.NotNull(original);
        Assert.False(await model.SaveEditorAsync(null, null));
        Assert.Same(original, model.Creation);
        Assert.True(model.RecoveryReadOnly);
        Assert.Contains("保存結果を確認できませんでした", model.SaveError);
        Assert.Equal(status != 413, model.CanSubmit);
        if (status == 413)
            Assert.False(await model.SaveEditorAsync(null, null));
        Assert.Equal(2, bodies.Count);
        Assert.Equal(bodies[0], bodies[1]);
    }

    [Theory]
    [InlineData(2, 1)]
    [InlineData(1700, 0)]
    public async Task FullOrderRefusalPreservesOrderAndStopsFurtherSaves(int count, int writes)
    {
        var requests = 0;
        using var fixture = new Fixture(_ =>
        {
            requests++;
            return new(HttpStatusCode.RequestEntityTooLarge);
        });
        var rows = Enumerable.Range(0, count).Select(i => Person with { PersonId = Guid.NewGuid() }).ToArray();
        var model = fixture.Model;
        model.Apply(new(rows, Guid.NewGuid()));
        await model.OrderCommand.ExecuteAsync(null);
        model.SelectedOrder = model.OrderRows[0];
        model.MoveDownCommand.Execute(null);
        await model.SaveOrderCommand.ExecuteAsync(null);
        Assert.Equal(writes, requests);
        Assert.Equal(count, model.OrderRows.Count);
        Assert.Equal(rows[0].PersonId, model.OrderRows[1].Person.PersonId);
        Assert.Contains("対象件数が減った後", model.OrderNotice);
        Assert.False(model.SaveOrderCommand.CanExecute(null));
        await model.SaveOrderCommand.ExecuteAsync(null);
        Assert.Equal(writes, requests);
    }

    [Fact]
    public async Task ConflictKeepsReadOnlyDraftUntilExplicitReloadSucceeds()
    {
        var latest = Person with { Name = "最新", Revision = Guid.NewGuid() };
        var calls = 0;
        using var fixture = new Fixture(request =>
        {
            calls++;
            if (request.Method != HttpMethod.Get)
                return ManagementTestContext.RevisionProblem();
            return calls == 2 ? new(HttpStatusCode.BadGateway) : Json(People with { People = [latest, Other] });
        });
        var model = fixture.Model;
        model.Apply(People);
        model.Selected = model.Rows[0];
        await model.EditCommand.ExecuteAsync(null);
        model.Name = "保存されていない入力";
        Assert.False(await model.SaveEditorAsync(null, null));
        Assert.Equal("保存されていない入力", model.Name);
        Assert.Equal(Person.Revision, model.Editing!.Revision);
        Assert.True(model.HasRowConflict);
        Assert.True(model.RecoveryReadOnly);
        Assert.False(model.CanSave);
        Assert.False(await model.SaveEditorAsync(null, null));
        Assert.Equal(1, calls);
        await model.ReloadConflictCommand.ExecuteAsync(null);
        Assert.True(model.HasRowConflict);
        Assert.False(model.CanSave);
        Assert.Equal("保存されていない入力", model.Name);
        await model.ReloadConflictCommand.ExecuteAsync(null);
        Assert.Equal(latest, model.Editing);
        Assert.Equal("最新", model.Name);
        Assert.True(model.CanSave);
        Assert.Equal(3, calls);
    }

    [Fact]
    public async Task ResumeKeepsOrderIdsRevisionAndSelectionWhileRefreshingNames()
    {
        var changed = People with { People = [Person with { Name = "変更名" }, Other], OrderRevision = Guid.NewGuid() };
        using var fixture = new Fixture(_ => Json(changed));
        var model = fixture.Model;
        model.Apply(People);
        model.OrderCommand.Execute(null);
        model.SelectedOrder = model.OrderRows[0];
        model.MoveDownCommand.Execute(null);
        await model.ResumeAsync(default);
        Assert.Equal(new[] { Other.PersonId, Person.PersonId }, model.OrderRows.Select(row => row.Person.PersonId));
        Assert.Equal(People.OrderRevision, model.OrderRevision);
        Assert.Equal(Person.PersonId, model.SelectedOrder!.Person.PersonId);
        Assert.Equal("変更名", model.SelectedOrder.Person.Name);
        Assert.True(model.Restored);
    }

    [Fact]
    public async Task ResumePermissionLossPreservesEditorAndPreventsSaving()
    {
        using var fixture = new Fixture(_ => Json(People));
        var model = fixture.Model;
        model.Apply(People);
        model.Selected = model.Rows[0];
        await model.EditCommand.ExecuteAsync(null);
        model.Name = "入力を残す";
        fixture.ConfirmedRole = "Viewer";
        fixture.ConfirmedPerson = null;
        await fixture.Context.Api.GetLedgerAsync(fixture.Context.LedgerId);
        await model.ResumeAsync(default);
        Assert.Same(Person, model.Editing);
        Assert.Equal("入力を残す", model.Name);
        Assert.False(model.CanSave);
        Assert.NotNull(model.SaveError);
    }

    [Fact]
    public async Task CommandOwnsItsContinuationInsteadOfRetainingTheViewDialogTask()
    {
        using var fixture = new Fixture(_ => throw new InvalidOperationException());
        var model = fixture.Model;
        model.Apply(People);
        var viewTask = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        model.EditorRequested += () => viewTask.Task;
        var operation = model.AddCommand.ExecuteAsync(null);
        Assert.NotSame(viewTask.Task, model.AddCommand.ExecutionTask);
        Assert.False(operation.IsCompleted);
        viewTask.SetResult();
        await operation;
        Assert.True(model.AddCommand.ExecutionTask!.IsCompletedSuccessfully);
    }

    private static HttpResponseMessage Json(object value, HttpStatusCode status = HttpStatusCode.OK) => new(status) { Content = JsonContent.Create(value, options: ManagementTestContext.BusinessJson) };
    private sealed class Fixture : IDisposable
    {
        private readonly HttpClient http;
        public ManagementContext Context { get; }
        public PeopleManagementViewModel Model { get; }
        public string ConfirmedRole { get; set; } = "Admin";
        public Guid? ConfirmedPerson { get; set; } = Person.PersonId;
        public Fixture(Func<HttpRequestMessage, HttpResponseMessage> respond)
        {
            var endpoint = ApiEndpoint.Parse("https://synthetic-api.example");
            var ledger = Guid.NewGuid();
            http = new(new Handler(request => request.RequestUri!.AbsolutePath == $"/ledgers/{ledger:D}"
                ? Json(new LedgerInfo(ledger, "家計簿", Enum.Parse<LedgerRole>(ConfirmedRole), Guid.NewGuid(), ConfirmedPerson))
                : respond(request)));
            var api = new MonetailApiClient(new(new AuthenticationApiClient(endpoint, http, "monetail-windows"), endpoint, new Store()), http);
            api.Masters.ConfirmPermissions(api.Masters.Capture(), ledger, new(LedgerRole.Admin, Person.PersonId), default);
            Context = new(api, ledger, "家計簿", Guid.NewGuid(), endpoint.Value, ExecuteAsync);
            Model = new(Context);
        }
        private async Task ExecuteAsync(Func<Task> action, Action<string>? failed)
        {
            Context.IsBusy = true;
            try { await action(); }
            catch (ApiConnectionException) { failed?.Invoke("接続できませんでした。"); }
            finally { Context.IsBusy = false; }
        }
        public void Dispose() { Model.Dispose(); Context.Dispose(); http.Dispose(); }
    }
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => Task.FromResult(respond(request));
    }
    private sealed class Store : ITokenStore
    {
        private TokenSet? current = new("access", "refresh", DateTimeOffset.UtcNow.AddMinutes(10));
        public TokenSet? Load(ApiEndpoint endpoint) => current;
        public void Save(ApiEndpoint endpoint, TokenSet tokens) => current = tokens;
        public void Clear() => current = null;
    }
}
