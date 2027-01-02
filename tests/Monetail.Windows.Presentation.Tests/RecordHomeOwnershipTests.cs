using Monetail.Domain.Ledgers;
using Monetail.Windows.Authentication;
using System.Net;
using System.Net.Http.Json;
using Monetail.Windows.Client;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Lists;
using Monetail.Windows.Presentation.Inspections;
using Monetail.Windows.Presentation.Workspace;
using Xunit;

namespace Monetail.Windows.Presentation.Tests;

public sealed class RecordHomeOwnershipTests
{
    [Fact]
    public async Task ListsShareMastersAndCancellingOneWaitDoesNotCancelTheOther()
    {
        using var fixture = new Fixture();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken shared = default;
        fixture.BeforePeople = async token =>
        {
            shared = token;
            await gate.Task.WaitAsync(token);
        };
        using var home = fixture.Create();
        var read = home.StartAsync();
        home.Receipts.Suspend();
        Assert.False(shared.IsCancellationRequested);
        gate.SetResult();
        await read;
        Assert.False(home.Receipts.HasLoaded);
        Assert.Single(home.Transfers.Rows);
        await home.ResumeAsync();
        Assert.Single(home.Receipts.Rows);
        Assert.Equal(1, fixture.Count("people"));
        Assert.Equal(1, fixture.Count("payment-methods"));
        Assert.Equal(1, fixture.Count("receipts"));
        Assert.Equal(1, fixture.Count("transfers"));
        Assert.Equal(1, fixture.Count("balances"));
    }

    [Fact]
    public async Task HomeSuspensionKeepsSharedReadAndResumeDoesNotDuplicateIt()
    {
        using var fixture = new Fixture();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken shared = default;
        fixture.BeforePeople = async token =>
        {
            shared = token;
            await gate.Task.WaitAsync(token);
        };
        using var home = fixture.Create();
        var read = home.StartAsync();
        home.Suspend();
        await read;
        Assert.False(shared.IsCancellationRequested);
        var resumed = home.ResumeAsync();
        Assert.Equal(1, fixture.Count("people"));
        gate.SetResult();
        await resumed;
        Assert.Single(home.Receipts.Rows);
        Assert.Single(home.Transfers.Rows);
        Assert.Equal(1, fixture.Count("payment-methods"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DisposalOrWindowCancellationEndsHomeWaitWithoutCancellingSharedRead(bool windowClosed)
    {
        using var fixture = new Fixture();
        using var window = new CancellationTokenSource();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken shared = default;
        fixture.BeforePeople = async token =>
        {
            shared = token;
            await gate.Task.WaitAsync(token);
        };
        var categories = new CategoriesInfo([], Guid.NewGuid());
        fixture.Cache.UpdateCategories(fixture.Cache.Capture(), fixture.Ledger, categories);
        using var home = fixture.Create(window.Token);
        var read = home.StartAsync();
        if (windowClosed)
            window.Cancel();
        else
            home.Dispose();
        await read;
        Assert.False(shared.IsCancellationRequested);
        Assert.Equal(0, fixture.Count("payment-methods"));

        var other = fixture.Api.LoadTransferMastersAsync(fixture.Ledger, default);
        gate.SetResult();
        await other;
        home.Dispose();
        home.Dispose();
        await home.ResumeAsync();
        Assert.Empty(home.Receipts.Rows);
        Assert.Empty(home.Transfers.Rows);
        Assert.Equal(1, fixture.Count("people"));
        Assert.Equal(1, fixture.Count("payment-methods"));
        Assert.Equal(0, fixture.Count("receipts"));
        Assert.Equal(0, fixture.Count("transfers"));
        Assert.Equal(0, fixture.Count("balances"));
        Assert.Same(categories, fixture.Cache.Categories(fixture.Ledger));
    }

    [Fact]
    public async Task LateMasterResponseCannotUpdateDisposedHomeOrRecreatedContext()
    {
        using var fixture = new Fixture();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.BeforePeople = _ => gate.Task;
        var old = fixture.Create();
        var read = old.StartAsync();
        old.Dispose();
        fixture.Cache.Clear();
        fixture.Cache.ConfirmPermissions(fixture.Cache.Capture(), fixture.Ledger, new(LedgerRole.Admin, null), default);
        fixture.BeforePeople = null;
        using var current = fixture.Create();
        var reload = current.StartAsync();
        gate.SetResult();
        await Task.WhenAll(read, reload);
        Assert.Empty(old.Receipts.Rows);
        Assert.Empty(old.Transfers.Rows);
        Assert.NotNull(fixture.Cache.People(fixture.Ledger));
        Assert.Equal(2, fixture.Count("people"));
        Assert.Single(current.Receipts.Rows);
        Assert.Single(current.Transfers.Rows);
    }

    [Fact]
    public async Task MasterNotificationRefreshesBothListsAndFiltersWithoutChangingSearchSelectionOrPosition()
    {
        using var fixture = new Fixture();
        using var home = fixture.Create();
        void Notify(Guid ledger, long version)
        {
            if (fixture.Api.IsMasterChangeCurrent(version))
                home.MastersChanged(ledger);
        }

        fixture.Cache.Changed += Notify;
        try
        {
            await home.StartAsync();
            Assert.Null(home.Receipts.Failure);
            Assert.Null(home.Transfers.Failure);
            home.Keyword = "未確定キーワード";
            home.MonthText = "2027-";
            home.Search.Receipts.OwnerPersonId = fixture.Person;
            home.Search.Receipts.PaymentMethodId = home.Payments[1].Id;
            home.Receipts.SelectedItem = home.Receipts.Rows[0];
            home.Transfers.SelectedItem = home.Transfers.Rows[0];
            home.Receipts.ViewPosition = new(12, 34);
            home.Transfers.ViewPosition = new(56, 78);
            var receipt = home.Receipts.SelectedItem;
            var transfer = home.Transfers.SelectedItem;
            var changes = 0;
            home.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(home.Owners)) changes++; };
            fixture.Cache.UpdatePeople(fixture.Cache.Capture(), fixture.Ledger, fixture.People with
            {
                People = [fixture.People.People[0] with { Name = "変更後" }]
            });
            Assert.Equal(1, changes);
            Assert.Equal("（変更後）現金", receipt.PaymentName);
            Assert.Equal("（変更後）現金", transfer.FromName);
            Assert.Equal("変更後", home.Owners[1].Name);
            Assert.Equal("（変更後）現金", home.Payments[1].Name);
            fixture.Cache.ConfirmPermissions(fixture.Cache.Capture(), fixture.Ledger, new(LedgerRole.Admin, fixture.Person), default);
            Assert.Equal("現金", receipt.PaymentName);
            Assert.Equal("現金", transfer.FromName);
            Assert.Equal("現金", home.Payments[1].Name);
            fixture.Cache.UpdatePeople(fixture.Cache.Capture(), Guid.NewGuid(), fixture.People);
            Assert.Equal(2, changes);
            Assert.Same(receipt, home.Receipts.SelectedItem);
            Assert.Same(transfer, home.Transfers.SelectedItem);
            Assert.Equal(new ListViewportPosition(12, 34), home.Receipts.ViewPosition);
            Assert.Equal(new ListViewportPosition(56, 78), home.Transfers.ViewPosition);
            Assert.Equal("未確定キーワード", home.Keyword);
            Assert.Equal("2027-", home.MonthText);
            Assert.Equal(fixture.Person, home.Owner?.Id);
            Assert.Equal(home.Receipts.Rows[0].Receipt.PaymentMethodId, home.Payment?.Id);
            Assert.Equal(5, fixture.Paths.Count);
            home.Dispose();
            fixture.Cache.ConfirmPermissions(fixture.Cache.Capture(), fixture.Ledger, new(LedgerRole.Admin, null), default);
            Assert.Equal(2, changes);
        }
        finally { fixture.Cache.Changed -= Notify; }
    }

    [Fact]
    public async Task RebindUsesNewApiAndSessionButKeepsSearchRowsSelectionAndViewport()
    {
        using var old = new Fixture("old-access");
        using var current = new Fixture("new-access");
        using var home = old.Create();
        await home.StartAsync();
        Assert.Null(home.Receipts.Failure);
        Assert.Null(home.Transfers.Failure);
        var receipt = home.Receipts.Rows[0];
        home.Receipts.SelectedItem = receipt;
        home.Receipts.ViewPosition = new(11, 22);
        home.MonthText = "未確定";
        var search = home.Search;
        // 接続先再読込を伴う同一本人の401復帰。Shellの照合後に通信だけを差し替える。
        old.Cache.Clear();
        home.Suspend();
        home.Rebind(current.Api, CancellationToken.None);
        Assert.Same(search, home.Search);
        Assert.Same(receipt, home.Receipts.SelectedItem);
        Assert.Equal(new ListViewportPosition(11, 22), home.Receipts.ViewPosition);
        Assert.Equal("未確定", home.MonthText);
        Assert.Empty(current.Paths);
        await home.ReloadAsync();
        Assert.Equal(5, old.Paths.Count);
        Assert.Equal(5, current.Paths.Count);
        Assert.All(current.AccessTokens, access => Assert.Equal("new-access", access));
        Assert.Null(old.Cache.People(old.Ledger));
        Assert.NotNull(current.Cache.People(current.Ledger));
        Assert.Null(home.Receipts.Failure);
        Assert.Null(home.Transfers.Failure);
    }

    [Fact]
    public async Task RebindEndsOldWaitAndCacheInvalidationCancelsItsSharedRead()
    {
        using var old = new Fixture();
        using var current = new Fixture("new-access");
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken shared = default;
        old.BeforePeople = async token =>
        {
            shared = token;
            using var registration = token.Register(() => canceled.TrySetResult());
            await gate.Task;
        };
        using var home = old.Create();
        var read = home.StartAsync();
        old.Cache.Clear();
        home.Rebind(current.Api, CancellationToken.None);
        await canceled.Task.WaitAsync(TestContext.Current.CancellationToken);
        Assert.True(shared.IsCancellationRequested);
        await home.StartAsync();
        Assert.Null(home.Receipts.Failure);
        Assert.Null(home.Transfers.Failure);
        var people = old.Cache.People(old.Ledger);
        gate.SetResult();
        await read;
        Assert.Same(people, old.Cache.People(old.Ledger));
        Assert.Single(home.Receipts.Rows);
        Assert.Single(home.Transfers.Rows);
        Assert.Single(old.Paths);
        Assert.Equal(5, current.Paths.Count);
    }

    [Fact]
    public async Task RebindDropsPendingBalanceRowsFromTheOldClient()
    {
        var oldReply = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var old = new Fixture { BalanceResponse = () => oldReply.Task };
        using var current = new Fixture("new-access") { BalanceResponse = () => Task.FromResult(Page("2026-11-02")) };
        using var home = old.Create();
        var first = home.StartAsync();
        Assert.True(home.Balances.IsInitialLoading);
        Assert.Equal(1, old.Count("balances"));
        home.Rebind(current.Api, default);
        await home.ResumeAsync();
        oldReply.SetResult(Page("2026-11-01"));
        await first;
        Assert.Equal(new DateOnly(2026, 11, 2), Assert.Single(home.Balances.Rows).Date);
        Assert.Equal(1, current.Count("balances"));
        Assert.Equal(0, current.Count("receipts"));
        Assert.Equal(0, current.Count("transfers"));

        static HttpResponseMessage Page(string date) => new(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new
            {
                balances = new[] { new { balanceId = Guid.NewGuid(), date, paymentMethodId = Guid.NewGuid(),
                    balance = "0", valuationAmount = (string?)null, memo = (string?)null, revision = Guid.NewGuid() } },
                nextCursor = (string?)null
            })
        };
    }

    [Fact]
    public async Task RebindAloneLeavesOldClientReadAvailableWithoutUpdatingTheNewHome()
    {
        using var old = new Fixture();
        using var current = new Fixture("new-access");
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken shared = default;
        old.BeforePeople = async token =>
        {
            shared = token;
            await gate.Task.WaitAsync(token);
        };
        using var home = old.Create();
        var read = home.StartAsync();
        home.Rebind(current.Api, CancellationToken.None);
        await read;
        Assert.False(shared.IsCancellationRequested);

        await home.StartAsync();
        var other = old.Api.LoadTransferMastersAsync(old.Ledger, default);
        gate.SetResult();
        await other;

        Assert.Equal(1, old.Count("people"));
        Assert.Equal(0, old.Count("receipts"));
        Assert.Equal(0, old.Count("transfers"));
        Assert.Equal(0, old.Count("balances"));
        Assert.Single(home.Receipts.Rows);
        Assert.Single(home.Transfers.Rows);
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task FailedPermissionConfirmationStopsRecordLists(HttpStatusCode status)
    {
        using var fixture = new Fixture { PermissionFailure = status };
        fixture.Cache.ConfirmPermissions(fixture.Cache.Capture(), fixture.Ledger, new(LedgerRole.Viewer, null), default);
        using var home = fixture.Create();

        var readGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.BeforePeople = _ => readGate.Task;
        var read = home.ResumeAsync();
        readGate.SetResult();
        await read;

        Assert.NotNull(home.Receipts.Failure);
        Assert.NotNull(home.Transfers.Failure);
        Assert.NotNull(home.Balances.Failure);
        Assert.DoesNotContain(fixture.Paths, path => path.EndsWith("/receipts") || path.EndsWith("/transfers") || path.EndsWith("/balances"));
        Assert.Single(fixture.Paths, path => path == $"/ledgers/{fixture.Ledger:D}");
        Assert.Equal(status == HttpStatusCode.NotFound ? new PeoplePermissions(null, null) : null,
            fixture.Api.LedgerPermissions(fixture.Ledger));
    }

    [Theory]
    [InlineData("people", HttpStatusCode.OK, false)]
    [InlineData("payment-methods", HttpStatusCode.OK, false)]
    [InlineData("receipts", HttpStatusCode.ServiceUnavailable, false)]
    [InlineData("receipts", HttpStatusCode.OK, true)]
    public async Task ReceiptSearchCanBeNarrowedOnlyWhenItsOwnRowsAreOversized(string endpoint, HttpStatusCode status, bool canNarrow)
    {
        using var fixture = new Fixture { OversizedEndpoint = endpoint, OversizedStatus = status };
        using var home = fixture.Create();
        await home.StartAsync();

        Assert.True(home.Receipts.IsInitialFailure);
        Assert.Empty(home.Receipts.Rows);
        Assert.Equal(canNarrow ? "取得データ量が上限を超えています。検索条件を絞り込んでください。" : "取得データ量が上限を超えています。",
            home.Receipts.ErrorText);
        Assert.Equal(endpoint == "receipts" ? 1 : 0, fixture.Count("receipts"));
    }

    [Fact]
    public async Task AppliedMonthBoundsAndAllPeriodsFilterEachMasterIndependently()
    {
        using var fixture = new Fixture();
        var mine = fixture.People.People[0] with { ValidTo = new(2026, 11, 1) };
        var other = mine with { PersonId = Guid.NewGuid(), Name = "別人", ValidFrom = new(2026, 11, 30), ValidTo = null };
        var former = other with { PersonId = Guid.NewGuid(), Name = "期間外", ValidTo = new(2026, 10, 31), ValidFrom = null };
        var method = new PaymentMethodInfo(Guid.NewGuid(), former.PersonId, "有効な方法", new(2026, 11, 30), new(2026, 11, 30), Guid.NewGuid());
        var future = method with { PaymentMethodId = Guid.NewGuid(), OwnerPersonId = mine.PersonId, Name = "翌月", ValidFrom = new(2026, 12, 1), ValidTo = null };
        var cache = fixture.Cache;
        cache.ConfirmPermissions(cache.Capture(), fixture.Ledger, new(LedgerRole.Admin, mine.PersonId), default);
        cache.UpdatePeople(cache.Capture(), fixture.Ledger, new([other, former, mine], Guid.NewGuid()));
        cache.UpdatePayments(cache.Capture(), fixture.Ledger, new([future, method], []));
        using var home = fixture.Create();
        await home.StartAsync();
        Assert.Equal(new Guid?[] { null, mine.PersonId, other.PersonId }, home.Owners.Select(p => p.Id));
        Assert.Equal(new Guid?[] { null, method.PaymentMethodId }, home.Payments.Select(p => p.Id));
        await home.SetOwnerCommand.ExecuteAsync(home.Owners[2]);
        await home.SetPaymentCommand.ExecuteAsync(home.Payments[1]);
        home.MonthText = "2026-12";
        home.Keyword = "未確定";
        var reads = fixture.Paths.Count;
        await home.ApplyMonthCommand.ExecuteAsync(null);
        Assert.Equal(reads + 3, fixture.Paths.Count);
        Assert.Equal(other.PersonId, home.Owner?.Id);
        Assert.Null(home.Payment?.Id);
        Assert.Equal("未確定", home.Keyword);
        Assert.Equal(new Guid?[] { null, future.PaymentMethodId }, home.Payments.Select(p => p.Id));
        await home.SetPeriodCommand.ExecuteAsync(true);
        Assert.Equal(new Guid?[] { null, mine.PersonId, other.PersonId, former.PersonId }, home.Owners.Select(p => p.Id));
        Assert.Equal(new Guid?[] { null, future.PaymentMethodId, method.PaymentMethodId }, home.Payments.Select(p => p.Id));
        await home.SetPaymentCommand.ExecuteAsync(home.Payments[2]);
        home.MonthText = "不正な下書き";
        await home.ApplyKeywordCommand.ExecuteAsync(null);
        Assert.Equal(method.PaymentMethodId, home.Payment?.Id);
        Assert.Equal("2026-12", home.Search.Receipts.AppliedMonth);
        Assert.Equal("不正な下書き", home.MonthText);
        Assert.Equal("未確定", home.Search.AppliedTransferName);
        Assert.Null(home.MonthError);
        Assert.Equal(0, fixture.Count("people"));
        Assert.Equal(0, fixture.Count("payment-methods"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReportOwnerIsNotClearedByHiddenRecordMonthAndIsRecheckedOnReturn(bool all)
    {
        using var fixture = new Fixture();
        using var home = fixture.Create();
        await home.StartAsync();
        await home.SetPeriodCommand.ExecuteAsync(all);
        var januaryOnly = fixture.People.People[0] with { ValidTo = new(2026, 1, 31) };
        home.SetReportActive(true);
        fixture.Cache.UpdatePeople(fixture.Cache.Capture(), fixture.Ledger, new([januaryOnly], Guid.NewGuid()));
        home.Search.Receipts.OwnerPersonId = januaryOnly.PersonId;
        var reads = fixture.Paths.Count;
        Assert.False(home.MastersChanged(fixture.Ledger));
        await home.ResumeAsync();
        Assert.Equal(januaryOnly.PersonId, home.Search.Receipts.OwnerPersonId);
        Assert.Equal(reads, fixture.Paths.Count);
        home.SetReportActive(false);
        Assert.Equal(all ? januaryOnly.PersonId : (Guid?)null, home.Search.Receipts.OwnerPersonId);
        Assert.Equal(reads, fixture.Paths.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReturningFromReauthenticatedReportRestoresMissingPaymentsWithoutReloadingUnchangedLists(bool interrupted)
    {
        using var fixture = new Fixture();
        using var home = fixture.Create();
        await home.StartAsync();
        home.MastersChanged(fixture.Ledger);
        var payment = home.Payments[1];
        await home.SetPaymentCommand.ExecuteAsync(payment);
        var selected = home.Receipts.SelectedItem = Assert.Single(home.Receipts.Rows);
        home.SetReportActive(true);
        home.SuspendForReportAuthentication();
        fixture.Cache.Clear();
        fixture.Cache.ConfirmPermissions(fixture.Cache.Capture(), fixture.Ledger, new(LedgerRole.Viewer, null), default);
        home.Rebind(fixture.Api, default);
        await fixture.Api.GetReportPeopleAsync(fixture.Ledger, default);
        var reads = fixture.Paths.Count;
        home.SetReportActive(false);
        if (interrupted)
        {
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            fixture.BeforePayments = gate.Task;
            using var page = new CancellationTokenSource();
            var first = home.ResumeAsync(page.Token);
            Assert.Equal(reads + 1, fixture.Paths.Count);
            home.Suspend();
            page.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
            var resumed = home.ResumeAsync();
            gate.SetResult();
            await resumed;
        }
        else
            await home.ResumeAsync();
        Assert.Equal(payment, home.Payment);
        Assert.Same(selected, home.Receipts.SelectedItem);
        Assert.EndsWith("/payment-methods", Assert.Single(fixture.Paths.Skip(reads)));
        await home.ResumeAsync();
        Assert.Equal(reads + 1, fixture.Paths.Count);
    }

    [Theory]
    [InlineData("people")]
    [InlineData("payment-methods")]
    public async Task ReturningToFailedListsDoesNotRetryMasters(string endpoint)
    {
        using var fixture = new Fixture { OversizedEndpoint = endpoint, OversizedStatus = HttpStatusCode.OK };
        using var home = fixture.Create();
        await home.StartAsync();
        Assert.True(home.Receipts.IsInitialFailure && home.Transfers.IsInitialFailure && home.Balances.IsInitialFailure);
        var reads = fixture.Paths.Count;
        home.SetReportActive(true);
        home.Rebind(fixture.Api, default);
        home.SetReportActive(false);
        await home.ResumeAsync();
        Assert.Equal(reads, fixture.Paths.Count);
    }

    [Fact]
    public async Task PaymentRestoreFailureDoesNotBlockExistingReceiptRetry()
    {
        using var fixture = new Fixture();
        using var home = fixture.Create();
        fixture.Observe = uri =>
        {
            if (uri.AbsolutePath.EndsWith("/receipts", StringComparison.Ordinal))
                throw new HttpRequestException();
        };
        await home.StartAsync();
        Assert.True(home.Receipts.IsInitialFailure);
        home.SetReportActive(true);
        home.SuspendForReportAuthentication();
        fixture.Cache.Clear();
        fixture.Cache.ConfirmPermissions(fixture.Cache.Capture(), fixture.Ledger, new(LedgerRole.Viewer, null), default);
        home.Rebind(fixture.Api, default);
        await fixture.Api.GetReportPeopleAsync(fixture.Ledger, default);
        home.SetReportActive(false);
        fixture.Observe = _ => throw new HttpRequestException();
        var error = await Assert.ThrowsAsync<ApiConnectionException>(() => home.ResumeAsync());
        Assert.Equal("サーバーと通信できませんでした。", RecordHomeViewModel.ResumeError(error));
        Assert.Equal(1, fixture.Count("receipts"));

        var reads = fixture.Paths.Count;
        home.Suspend();
        await home.ResumeAsync();
        Assert.Equal(reads, fixture.Paths.Count);

        fixture.Observe = null;
        await home.Receipts.RetryAsync();
        Assert.Equal(2, fixture.Count("receipts"));
        Assert.Single(home.Receipts.Rows);
    }

    [Fact]
    public async Task ClearedCacheIsNotDeletionAndAHiddenMasterChangeWaitsForResume()
    {
        using var fixture = new Fixture();
        using var home = fixture.Create();
        await home.StartAsync();
        home.MastersChanged(fixture.Ledger);
        await home.SetOwnerCommand.ExecuteAsync(home.Owners[1]);
        await home.SetPaymentCommand.ExecuteAsync(home.Payments[1]);
        var method = home.Payment!.Id;
        home.Suspend();
        var reads = fixture.Paths.Count;
        fixture.Cache.Clear();
        Assert.False(home.MastersChanged(fixture.Ledger));
        Assert.Equal(fixture.Person, home.Search.Receipts.OwnerPersonId);
        Assert.Equal(method, home.Search.Receipts.PaymentMethodId);
        fixture.Cache.ConfirmPermissions(fixture.Cache.Capture(), fixture.Ledger, new(LedgerRole.Admin, null), default);
        fixture.Cache.UpdatePeople(fixture.Cache.Capture(), fixture.Ledger, new([], Guid.NewGuid()));
        Assert.False(home.MastersChanged(fixture.Ledger));
        fixture.Cache.UpdatePayments(fixture.Cache.Capture(), fixture.Ledger, new([new(method!.Value, Guid.NewGuid(), "残る方法", null, null, Guid.NewGuid())], []));
        Assert.True(home.MastersChanged(fixture.Ledger));
        Assert.Null(home.Search.Receipts.OwnerPersonId);
        Assert.Equal(method, home.Search.Receipts.PaymentMethodId);
        Assert.Equal(reads, fixture.Paths.Count);
        await home.ResumeAsync();
        Assert.Equal(reads + 3, fixture.Paths.Count);
        await home.ResumeAsync();
        Assert.Equal(reads + 3, fixture.Paths.Count);
    }

    [Fact]
    public async Task NewlyLoadedMastersClearMissingIdsBeforeEitherListIsRequested()
    {
        using var fixture = new Fixture();
        using var home = fixture.Create();
        home.Search.Receipts.OwnerPersonId = Guid.NewGuid();
        home.Search.Receipts.PaymentMethodId = Guid.NewGuid();
        var queries = new List<Uri>();
        fixture.Observe = queries.Add;
        await home.StartAsync();
        Assert.Null(home.Search.Receipts.OwnerPersonId);
        Assert.Null(home.Search.Receipts.PaymentMethodId);
        Assert.Single(home.Receipts.Rows);
        Assert.Single(home.Transfers.Rows);
        Assert.Equal(5, queries.Count);
        Assert.All(queries, uri =>
        {
            Assert.DoesNotContain("ownerPersonId", uri.Query);
            Assert.DoesNotContain("paymentMethodId", uri.Query);
        });
    }

    [Fact]
    public async Task BalanceSaveClearsOnlyTheFilterThatIsUnavailableInTheSavedMonth()
    {
        using var fixture = new Fixture();
        using var home = fixture.Create();
        await home.SetPeriodCommand.ExecuteAsync(true);
        home.MastersChanged(fixture.Ledger); // Shellのマスタ取得通知と同じ入口。
        var owner = fixture.Person;
        var method = Assert.Single(home.Payments, choice => choice.Id is not null).Id;
        var original = fixture.People;
        fixture.Cache.UpdatePeople(fixture.Cache.Capture(), fixture.Ledger,
            original with { People = [original.People[0] with { ValidTo = new DateOnly(2026, 11, 30) }] });
        await home.SetOwnerCommand.ExecuteAsync(new RecordFilterChoice(owner, "本人"));
        await home.SetPaymentCommand.ExecuteAsync(new RecordFilterChoice(method, "現金"));
        var queries = new List<Uri>();
        fixture.Observe = queries.Add;
        await home.ShowSavedBalanceAsync(new(2026, 12, 1));
        Assert.Null(home.Search.Receipts.OwnerPersonId);
        Assert.Equal(method, home.Search.Receipts.PaymentMethodId);
        var query = Assert.Single(queries, uri => uri.AbsolutePath.EndsWith("/balances", StringComparison.Ordinal)).Query;
        Assert.Contains("month=2026-12", query);
        Assert.Contains($"paymentMethodId={method:D}", query);
        Assert.DoesNotContain("ownerPersonId", query);
        Assert.Null(home.Balances.SelectedDate);
    }

    [Theory]
    [InlineData(InspectionKind.Receipts)]
    [InlineData(InspectionKind.Balances)]
    public async Task InspectionWriteReloadsOnlyAffectedHomeListWhenItBecomesVisible(InspectionKind kind)
    {
        using var fixture = new Fixture();
        using var home = fixture.Create();
        await home.StartAsync();
        home.Receipts.SelectedItem = Assert.Single(home.Receipts.Rows);
        var selected = home.Receipts.SelectedReceiptId;
        var period = home.AppliedMonth;
        var before = fixture.Paths.Count;
        home.Suspend();
        home.InvalidateAfterInspection(kind);
        Assert.Equal(before, fixture.Paths.Count);
        await home.ResumeAsync();
        Assert.Equal(before + 1, fixture.Paths.Count);
        Assert.EndsWith(kind == InspectionKind.Receipts ? "/receipts" : "/balances", fixture.Paths[^1]);
        Assert.Equal(selected, home.Receipts.SelectedReceiptId);
        Assert.Equal(period, home.AppliedMonth);
        await home.ResumeAsync();
        Assert.Equal(before + 1, fixture.Paths.Count);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly HttpClient http;
        public Guid Ledger { get; } = Guid.Parse("10000000-0000-4000-8000-000000000001");
        public Guid Person { get; } = Guid.NewGuid();
        private readonly Guid payment = Guid.Parse("10000000-0000-0000-0000-000000000000");
        public MasterCache Cache => Api.Masters;
        public MonetailApiClient Api
        {
            get;
        }
        public PeopleInfo People => new([new(Person, "本人", null, null, Guid.NewGuid())], Guid.NewGuid());
        public Func<CancellationToken, Task>? BeforePeople
        {
            get; set;
        }
        public Task? BeforePayments { get; set; }
        public Func<Task<HttpResponseMessage>>? BalanceResponse { get; init; }
        public string? OversizedEndpoint { get; init; }
        public HttpStatusCode OversizedStatus { get; init; }
        public HttpStatusCode? PermissionFailure { get; init; }
        public Action<Uri>? Observe { get; set; }
        public List<string> Paths { get; } = [];
        public List<string?> AccessTokens { get; } = [];
        public int Count(string suffix) => Paths.Count(path => path.EndsWith('/' + suffix, StringComparison.Ordinal));
        public Fixture(string access = "old-access")
        {
            var endpoint = ApiEndpoint.Parse("https://synthetic-api.example");
            http = new(new Handler(async (request, token) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                Paths.Add(path);
                Observe?.Invoke(request.RequestUri!);
                if (OversizedEndpoint is { } segment && path.EndsWith('/' + segment, StringComparison.Ordinal))
                {
                    var body = new ByteArrayContent([]);
                    body.Headers.ContentType = new(OversizedStatus == HttpStatusCode.OK ? "application/json" : "application/problem+json");
                    body.Headers.ContentLength = 16 * 1024 * 1024 + 1;
                    return new HttpResponseMessage(OversizedStatus) { Content = body };
                }
                if (path == $"/ledgers/{Ledger:D}" && PermissionFailure is { } status)
                    return ManagementTestContext.IndividualFailure(status);
                AccessTokens.Add(request.Headers.Authorization?.Parameter);
                if (path.EndsWith("/people", StringComparison.Ordinal))
                {
                    if (BeforePeople is { } before)
                        await before(token);
                    return PermissionFailure is not null ? ManagementTestContext.IndividualFailure(HttpStatusCode.NotFound) : Json(People);
                }
                if (path.EndsWith("/payment-methods", StringComparison.Ordinal))
                {
                    if (BeforePayments is { } pending)
                        await pending.WaitAsync(token);
                    return Json(new PaymentMethodsInfo([new(payment, Person, "現金", null, null, Guid.NewGuid())],
                        [new(Person, Guid.NewGuid())]));
                }
                if (path.EndsWith("/receipts", StringComparison.Ordinal))
                    return Json(new ReceiptListInfo(ReceiptListViewModelTests.Rows(0, 1), null));
                if (path.EndsWith("/transfers", StringComparison.Ordinal))
                    return Json(new TransferListInfo([new(Guid.NewGuid(), new(2026, 11, 10), "振替", payment, Guid.NewGuid(), 100, null)], null));
                if (path.EndsWith("/balances", StringComparison.Ordinal))
                    return BalanceResponse is { } balance ? await balance() : Json(new { balances = Array.Empty<object>(), nextCursor = (string?)null });
                throw new InvalidOperationException(path);
            }));
            var session = new ClientSession(new AuthenticationApiClient(endpoint, http, "monetail-windows"), endpoint, new Store(access));
            Api = new(session, http);
            Cache.ConfirmPermissions(Cache.Capture(), Ledger, new(LedgerRole.Admin, null), default);
        }
        public RecordHomeViewModel Create(CancellationToken token = default) => new(Ledger, new(2026, 11, 10), Api, token);
        public void Dispose() { Api.Dispose(); http.Dispose(); }
        private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value, options: ManagementTestContext.BusinessJson) };
        private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => respond(request, token);
        }
        private sealed class Store(string access) : ITokenStore
        {
            private readonly TokenSet tokens = new(access, "refresh", DateTimeOffset.UtcNow.AddMinutes(10));
            public TokenSet? Load(ApiEndpoint endpoint) => tokens;
            public void Save(ApiEndpoint endpoint, TokenSet tokens) => throw new InvalidOperationException();
            public void Clear() => throw new InvalidOperationException();
        }
    }
}
