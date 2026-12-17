using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;
using Xunit;

namespace Monetail.Windows.Client.Tests;

public sealed class MasterCacheTests
{
    private static readonly Guid Ledger = Guid.NewGuid(), Mine = Guid.NewGuid(), Other = Guid.NewGuid(), Cash = Guid.NewGuid(), OtherCash = Guid.NewGuid();
    private static PeopleInfo People(string name = "花子") => new([new(Mine, "本人", null, null, 1, Guid.NewGuid()), new(Other, name, new(2000, 1, 1), new(2000, 1, 2), 0, Guid.NewGuid())], Mine, "Admin", Guid.NewGuid());
    private static PaymentMethodsInfo Payments() => new([new(Cash, Mine, "現金", 0, null, null, Guid.NewGuid()), new(OtherCash, Other, "現金", 0, new(2000, 1, 1), new(2000, 1, 2), Guid.NewGuid())], [new(Mine, Guid.NewGuid()), new(Other, Guid.NewGuid())], Mine, "Admin");
    private static void Confirm(MasterCache cache, Guid? person) =>
        cache.ConfirmPermissions(cache.Capture(), Ledger, new("Admin", person), default);

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task CancellingWaitersDoesNotCancelStartedRead(bool cancelFirst, bool cancelSecond)
    {
        var cache = new MasterCache();
        using var firstCancellation = new CancellationTokenSource();
        using var secondCancellation = new CancellationTokenSource();
        var response = new TaskCompletionSource<PeopleInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken shared = default;
        var first = cache.GetPeopleAsync(Ledger, (_, token) =>
        {
            shared = token;
            return response.Task;
        }, firstCancellation.Token);
        var second = cache.GetPeopleAsync(Ledger, (_, _) => throw new InvalidOperationException(), secondCancellation.Token);
        if (cancelFirst)
        {
            firstCancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        }
        if (cancelSecond)
        {
            secondCancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);
        }

        Assert.True(shared.CanBeCanceled);
        Assert.False(shared.IsCancellationRequested);
        var late = cache.GetPeopleAsync(Ledger, (_, _) => throw new InvalidOperationException());
        var people = People();
        response.SetResult(people);
        if (!cancelFirst)
            Assert.Same(people, await first);
        if (!cancelSecond)
            Assert.Same(people, await second);
        Assert.Same(people, await late);
        Assert.Same(people, cache.People(Ledger));
    }

    [Fact]
    public async Task CacheKeepsAllMastersAndReusesFirstLoadWithoutFilteringOrMutatingNames()
    {
        var cache = new MasterCache(); var reads = 0; var people = People(); var payments = Payments(); var categories = new CategoriesInfo([new(Guid.NewGuid(), "科目", "Expense", "Standard", null, new(2000, 1, 1), 0, Guid.NewGuid())], Guid.NewGuid(), "Admin");
        Confirm(cache, people.MyPersonId);
        await cache.GetPeopleAsync(Ledger, (_, _) => { reads++; return Task.FromResult(people); });
        await cache.GetPaymentsAsync(Ledger, (_, _) => { reads++; return Task.FromResult(payments); });
        await cache.GetCategoriesAsync(Ledger, (_, _) => { reads++; return Task.FromResult(categories); });
        await cache.GetPeopleAsync(Ledger, (_, _) => throw new Exception()); await cache.GetPaymentsAsync(Ledger, (_, _) => throw new Exception()); await cache.GetCategoriesAsync(Ledger, (_, _) => throw new Exception());
        Assert.Equal(3, reads); Assert.Same(people, cache.People(Ledger)); Assert.Same(payments, cache.Payments(Ledger)); Assert.Same(categories, cache.Categories(Ledger));
        Assert.Equal("現金", cache.PaymentName(Ledger, Cash)); Assert.Equal("（花子）現金", cache.PaymentName(Ledger, OtherCash));
        Confirm(cache, null); Assert.Equal("（本人）現金", cache.PaymentName(Ledger, Cash)); Assert.Equal("現金", payments.PaymentMethods[0].Name);
        Confirm(cache, Other); Assert.Equal("現金", cache.PaymentName(Ledger, OtherCash)); Assert.Equal("（本人）現金", cache.PaymentName(Ledger, Cash));
    }
    [Fact]
    public async Task PendingLoadsAreSharedAndManagementUpdateWinsOverOlderRead()
    {
        var cache = new MasterCache(); var pending = new TaskCompletionSource<PeopleInfo>(); var reads = 0;
        var first = cache.GetPeopleAsync(Ledger, (_, _) => { reads++; return pending.Task; });
        var second = cache.GetPeopleAsync(Ledger, (_, _) => throw new Exception());
        var updated = People("新しい名前"); cache.UpdatePeople(cache.Capture(), Ledger, updated); pending.SetResult(People("古い名前"));
        Assert.Same(updated, await first); Assert.Same(updated, await second); Assert.Equal(1, reads); Assert.Same(updated, cache.People(Ledger));
    }
    [Fact]
    public async Task ContextClearDiscardsAllMastersAndIgnoredCancellationCannotRestoreThem()
    {
        var cache = new MasterCache(); var pending = new TaskCompletionSource<PeopleInfo>();
        var read = cache.GetPeopleAsync(Ledger, (_, _) => pending.Task); cache.UpdatePayments(cache.Capture(), Ledger, Payments()); cache.UpdateCategories(cache.Capture(), Ledger, new([], Guid.NewGuid(), "Admin"));
        cache.Clear(); pending.SetResult(People());
        await Assert.ThrowsAsync<AuthenticationContextChangedException>(() => read);
        Assert.Null(cache.People(Ledger)); Assert.Null(cache.Payments(Ledger)); Assert.Null(cache.Categories(Ledger)); Assert.Null(cache.Permissions(Ledger)?.MyPersonId);
        var newLedger = Guid.NewGuid(); cache.UpdatePeople(cache.Capture(), newLedger, People()); Assert.Null(cache.People(Ledger)); Assert.NotNull(cache.People(newLedger));
    }
    [Fact]
    public async Task ExplicitPersonMappingChangeIsNotUndoneByPendingPaymentRead()
    {
        var cache = new MasterCache(); cache.UpdatePeople(cache.Capture(), Ledger, People()); var pending = new TaskCompletionSource<PaymentMethodsInfo>();
        var read = cache.GetPaymentsAsync(Ledger, (_, _) => pending.Task); Confirm(cache, Other);
        pending.SetResult(Payments()); await read; Assert.Equal(Other, cache.Permissions(Ledger)?.MyPersonId); Assert.Equal("現金", cache.PaymentName(Ledger, OtherCash));
    }
    [Fact]
    public async Task FailedInitialLoadCanBeRetriedAndUpdatedNamesAreVisibleWithoutAnotherRead()
    {
        var cache = new MasterCache(); await Assert.ThrowsAsync<HttpRequestException>(() => cache.GetPeopleAsync(Ledger, (_, _) => Task.FromException<PeopleInfo>(new HttpRequestException())));
        await cache.GetPeopleAsync(Ledger, (_, _) => Task.FromResult(People())); cache.UpdatePayments(cache.Capture(), Ledger, Payments());
        cache.UpdatePeople(cache.Capture(), Ledger, People("変更後")); Assert.Equal("（変更後）現金", cache.PaymentName(Ledger, OtherCash));
        cache.UpdatePayments(cache.Capture(), Ledger, Payments() with { PaymentMethods = [Payments().PaymentMethods[1] with { Name = "カード" }] }); Assert.Equal("（変更後）カード", cache.PaymentName(Ledger, OtherCash));
    }

    [Fact]
    public void RecoveryKeepsNewerValuesAndIdentityAndDoesNotPublishOverThem()
    {
        var cache = new MasterCache();
        var recovery = cache.Capture();
        var people = People("新しい人物名");
        var payments = Payments();
        var categories = new CategoriesInfo([], Guid.NewGuid(), "Admin");
        cache.UpdatePeople(cache.Capture(), Ledger, people);
        cache.UpdatePayments(cache.Capture(), Ledger, payments);
        cache.UpdateCategories(cache.Capture(), Ledger, categories);
        Confirm(cache, Other);
        var notifications = 0;
        cache.Changed += (_, _) => notifications++;

        var current = cache.UpdateRecovery(recovery, Ledger, People(), Payments(),
            categories with { OrderRevision = Guid.NewGuid() }, CancellationToken.None);

        Assert.Same(people, cache.People(Ledger));
        Assert.Same(payments, cache.Payments(Ledger));
        Assert.Same(categories, cache.Categories(Ledger));
        Assert.Equal(people.People, current.People.People);
        Assert.Equal(payments.PaymentMethods, current.Payments.PaymentMethods);
        Assert.Equal(payments.MyPersonId, current.Payments.MyPersonId);
        Assert.Equal(Other, cache.Permissions(Ledger)?.MyPersonId);
        Assert.Equal(0, notifications);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InvalidationDuringNotificationRejectsBothWaiters(bool authentication)
    {
        var cache = new MasterCache();
        var pending = new TaskCompletionSource<PeopleInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = cache.GetPeopleAsync(Ledger, (_, _) => pending.Task);
        var second = cache.GetPeopleAsync(Ledger, (_, _) => throw new InvalidOperationException());
        long? notified = null;
        cache.Changed += (_, version) =>
        {
            notified = version;
            if (authentication)
                cache.Clear();
            else
                cache.ClearLedger();
        };
        pending.SetResult(People());

        if (authentication)
        {
            await Assert.ThrowsAsync<AuthenticationContextChangedException>(() => first);
            await Assert.ThrowsAsync<AuthenticationContextChangedException>(() => second);
        }
        else
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);
        }

        Assert.NotNull(notified);
        Assert.False(cache.IsCurrent(notified.Value));
        Assert.Null(cache.People(Ledger));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RecoveryCannotReturnMastersInvalidatedByNotification(bool authentication)
    {
        var cache = new MasterCache();
        var recovery = cache.Capture();
        cache.Changed += (_, _) =>
        {
            if (authentication)
                cache.Clear();
            else
                cache.ClearLedger();
        };

        var error = Record.Exception(() =>
        {
            cache.UpdateRecovery(recovery, Ledger, People(), Payments(), null, CancellationToken.None);
        });

        if (authentication)
            Assert.IsType<AuthenticationContextChangedException>(error);
        else
            Assert.IsType<OperationCanceledException>(error);
        Assert.Null(cache.People(Ledger));
        Assert.Null(cache.Payments(Ledger));
    }
}
