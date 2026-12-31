using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Monetail.Domain.Ledgers;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Balances;
using Monetail.Windows.Presentation.Records;
using Xunit;

namespace Monetail.Windows.Presentation.Tests;

public sealed class BalanceEditorViewModelTests
{
    private static readonly DateOnly Date = new(2026, 12, 1);

    [Fact]
    public async Task NewEditorKeepsZeroAndBothAmountsIndependentWhileEstimateIsPending()
    {
        using var f = new Fixture();
        var wait = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Estimate = _ => wait.Task;
        var vm = await f.Open();
        var read = vm.StartAsync();
        var row = vm.Rows[0];
        Assert.False(vm.IsDirty);
        row.Memo = "メモ";
        Assert.NotNull(row.MemoError);
        row.ValuationText = "0";
        Assert.Null(row.MemoError);
        Assert.True(vm.CanSave);
        Assert.False(row.CanApplyEstimate);
        wait.SetResult(f.Estimates(vm.Date!.Value, "0"));
        await read;
        Assert.True(row.CanApplyEstimate);
        Assert.False(row.HasDifference);
        row.BalanceText = "-1";
        row.FormatAmounts();
        Assert.True(row.HasDifference);
        row.ApplyEstimate();
        Assert.Equal("0", row.BalanceText);
        Assert.Equal("0", row.ValuationText);
        Assert.Equal("メモ", row.Memo);
        Assert.False(row.HasDifference);
        await vm.SaveAsync(false);
        var sent = Assert.Single(f.Writes).Body;
        Assert.Contains("\"balance\":\"0\"", sent);
        Assert.Contains("\"valuationAmount\":\"0\"", sent);
    }

    [Theory]
    [InlineData("9223372036854775808")]
    [InlineData("-9223372036854775809")]
    [InlineData("1,,2")]
    [InlineData("0\0")]
    [InlineData("1.0")]
    public async Task InvalidMoneyStaysVisibleAndBlocksEverySavePath(string invalid)
    {
        using var f = new Fixture();
        var vm = await f.Open();
        await vm.StartAsync();
        var row = vm.Rows[0];
        row.BalanceText = invalid;
        row.FormatAmounts();
        Assert.Equal(invalid, row.BalanceText);
        Assert.NotNull(row.BalanceError);
        Assert.False(vm.CanSave);
        await vm.SaveAsync(false);
        Assert.Empty(f.Writes);
        row.BalanceText = long.MinValue.ToString(System.Globalization.CultureInfo.InvariantCulture);
        row.FormatAmounts();
        Assert.True(vm.CanSave);
        Assert.Equal("-9,223,372,036,854,775,808", row.BalanceText);
        row.BeginAmountEdit(false);
        Assert.DoesNotContain(",", row.BalanceText);
        row.BalanceText = "";
        Assert.False(vm.IsDirty);
    }

    [Fact]
    public async Task ExistingMemberOnlySendsChangedOwnedRowAndCannotMoveOrDeleteOtherOwnersDate()
    {
        using var f = new Fixture();
        f.Role(LedgerRole.Editor, f.Person);
        f.Day = d => Task.FromResult(f.Stored(d, both: true));
        var vm = await f.Open(Date);
        Assert.False(vm.CanChangeDate);
        Assert.False(vm.CanDelete);
        Assert.False(vm.CanSave);
        Assert.False(vm.Rows[1].CanEdit);
        vm.Rows[1].BalanceText = "999";
        vm.Rows[0].Memo = "変更";
        Assert.True(vm.CanSave);
        await vm.SaveAsync(false);
        using var doc = JsonDocument.Parse(Assert.Single(f.Writes).Body);
        var row = Assert.Single(doc.RootElement.GetProperty("balances").EnumerateArray());
        Assert.Equal(f.Method, row.GetProperty("paymentMethodId").GetGuid());
        Assert.Equal(f.Version, row.GetProperty("revision").GetGuid());
        Assert.Equal(f.Id, row.GetProperty("balanceId").GetGuid());
    }

    [Fact]
    public async Task WholeDateDeleteUsesOnlyOriginalIdsAndOriginalDate()
    {
        using var f = new Fixture();
        f.Day = d => Task.FromResult(d == Date ? f.Stored(d, true) : f.Empty());
        var vm = await f.Open(Date);
        vm.DateText = "2026/12/02";
        await vm.CommitDateAsync();
        Assert.Equal(2, vm.ExistingCount);
        Assert.True(vm.IsDirty);
        await vm.SaveAsync(true);
        using var doc = JsonDocument.Parse(Assert.Single(f.Writes).Body);
        var rows = doc.RootElement.GetProperty("balances").EnumerateArray().ToArray();
        Assert.Equal(2, rows.Length);
        Assert.All(rows, row =>
        {
            Assert.Equal("2026-12-01", row.GetProperty("date").GetString());
            Assert.Equal(JsonValueKind.Null, row.GetProperty("balance").ValueKind);
            Assert.Equal(JsonValueKind.Null, row.GetProperty("valuationAmount").ValueKind);
            Assert.Equal(JsonValueKind.Null, row.GetProperty("memo").ValueKind);
        });
    }

    [Theory]
    [InlineData("revision_conflict", "balances[0].revision")]
    [InlineData("duplicate_balance", "balances[0]")]
    public async Task SameDayConflictsKeepInputUntilExplicitSuccessfulReload(string code, string field)
    {
        using var f = new Fixture();
        f.Day = d => Task.FromResult(f.Stored(d));
        var vm = await f.Open(Date);
        vm.Rows[0].BalanceText = "29";
        f.Write = () => Conflict(code, field);
        await vm.SaveAsync(false);
        Assert.True(vm.CanReload);
        Assert.False(vm.CanSave);
        Assert.Single(f.DateReads);
        var row = vm.Rows[0];
        f.Day = _ => Task.FromResult(ManagementTestContext.StoreUnavailable());
        await vm.ReloadAsync();
        Assert.Equal("29", row.BalanceText);
        Assert.True(vm.CanReload);
        f.Day = d => Task.FromResult(f.Stored(d, amount: "17"));
        await vm.ReloadAsync();
        Assert.Equal("17", vm.Rows[0].BalanceText);
        Assert.False(vm.IsDirty);
        Assert.False(vm.CanReload);
        Assert.Equal(3, f.DateReads.Count);
        Assert.Single(f.Writes);
    }

    [Fact]
    public async Task FailedEstimateIsIndependentAndRetryUsesCurrentDateOnly()
    {
        using var f = new Fixture();
        f.Estimate = _ => Task.FromResult(ManagementTestContext.StoreUnavailable());
        var vm = await f.Open();
        await vm.StartAsync();
        vm.Rows[0].BalanceText = "15";
        Assert.True(vm.CanRetryEstimate);
        Assert.True(vm.CanSave);
        f.Estimate = d => Task.FromResult(f.Estimates(d, "19"));
        await vm.RetryEstimateAsync();
        Assert.Empty(f.Writes);
        Assert.Single(f.DateReads);
        Assert.Equal("19", vm.Rows[0].EstimateText);
        Assert.Equal("15", vm.Rows[0].BalanceText);
    }

    [Fact]
    public async Task MissingEstimateAfterMasterRecheckIsAFailureNotNoData()
    {
        using var f = new Fixture();
        f.Estimate = d => Task.FromResult(ManagementTestContext.Json(new { date = d, estimates = Array.Empty<object>() }));
        var vm = await f.Open();
        await vm.StartAsync();
        Assert.True(vm.CanRetryEstimate);
        Assert.All(vm.Rows, r => Assert.Equal("取得失敗", r.EstimateText));
        vm.Rows[0].BalanceText = "0";
        Assert.True(vm.CanSave);
        Assert.Single(f.EstimateReads);
    }

    [Fact]
    public async Task EstimateReferenceRefreshFailureLocksWritingUntilOnlyMissingMastersAreRetried()
    {
        using var f = new Fixture();
        var vm = await f.Open();
        vm.Rows[0].BalanceText = "123";
        // サーバーで支払方法が期間外に。推算では消えているがローカルマスタにはまだ存在。
        f.EndOtherMethod();
        f.Estimate = day => Task.FromResult(ManagementTestContext.Json(new { date = day,
            estimates = new[] { new { paymentMethodId = f.Method, status = "calculated", amount = "71" } } }));
        f.FailMaster = true;
        await vm.StartAsync();
        Assert.True(vm.CanRetryMasters);
        Assert.False(vm.CanRetryEstimate);
        Assert.False(vm.CanSave);
        Assert.False(vm.Rows[0].CanEdit);
        await vm.SaveAsync(false);
        Assert.Empty(f.Writes);
        f.FailMaster = false;
        await vm.RetryMastersAsync();
        Assert.True(vm.CanSave);
        Assert.False(vm.CanRetryMasters);
        Assert.Equal("123", vm.Rows[0].BalanceText);
        Assert.Equal("71", vm.Rows[0].EstimateText);
        Assert.Single(f.EstimateReads);
        Assert.Single(f.DateReads);
        Assert.Empty(f.Writes);
    }

    [Fact]
    public async Task DuplicateDateDisappearingBeforeExplicitOpenReturnsHome()
    {
        using var f = new Fixture();
        f.Day = d => Task.FromResult(f.Stored(d));
        var vm = await f.Open();
        await vm.StartAsync();
        Assert.True(vm.CanOpenExisting);
        f.Day = _ => Task.FromResult(f.Empty());
        var results = new List<(DateOnly, bool)>();
        vm.Completed += (date, deleted) => { results.Add((date, deleted)); return Task.CompletedTask; };
        await vm.OpenExistingAsync();
        Assert.True(vm.MissingOnReload);
        Assert.Equal((vm.Date!.Value, true), Assert.Single(results));
        Assert.False(vm.CanSave);
        Assert.False(vm.CanOpenExisting);
        Assert.Empty(f.Writes);
    }

    [Fact]
    public async Task FailedDateCheckDoesNotPermitPartialSaveOrForceAnEstimateRetry()
    {
        using var f = new Fixture();
        f.Day = _ => Task.FromResult(ManagementTestContext.StoreUnavailable());
        var vm = await f.Open();
        await vm.StartAsync();
        vm.Rows[0].BalanceText = "0";
        Assert.True(vm.CanRetryDay);
        Assert.False(vm.CanSave);
        await vm.SaveAsync(false);
        Assert.Empty(f.Writes);
        Assert.Equal("0", vm.Rows[0].BalanceText);
        f.Day = _ => Task.FromResult(f.Empty());
        await vm.RetryDayAsync();
        Assert.True(vm.CanSave);
        Assert.Single(f.EstimateReads);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AToBToADoesNotAdoptFirstDaysLateDuplicateOrEstimate(bool delayDateRead)
    {
        using var f = new Fixture();
        var began = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstResponse = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<HttpResponseMessage> Delay(DateOnly day)
        {
            began.SetResult();
            return firstResponse.Task;
        }
        var vm = await f.Open();
        var original = vm.Date!.Value;
        if (delayDateRead) f.Day = Delay;
        else f.Estimate = Delay;
        var first = vm.StartAsync();
        await began.Task.WaitAsync(TimeSpan.FromSeconds(5));
        vm.Rows[0].BalanceText = "41";
        f.Day = _ => Task.FromResult(f.Empty());
        f.Estimate = d => Task.FromResult(f.Estimates(d, "14"));
        vm.DateText = original.AddDays(-1).ToString("yyyy/MM/dd");
        var second = vm.CommitDateAsync();
        vm.DateText = original.ToString("yyyy/MM/dd");
        var third = vm.CommitDateAsync();
        firstResponse.SetResult(delayDateRead ? f.Stored(original) : f.Estimates(original, "999"));
        await Task.WhenAll(first, second, third).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(vm.CanSave);
        Assert.False(vm.CanOpenExisting);
        Assert.Equal("14", vm.Rows[0].EstimateText);
        Assert.Equal("41", vm.Rows[0].BalanceText);
    }

    [Fact]
    public async Task UnknownWriteAfterRoleChangeRequiresExplicitIdenticalRetry()
    {
        using var f = new Fixture();
        var vm = await f.Open();
        await vm.StartAsync();
        var row = vm.Rows[0];
        row.BalanceText = "24";
        f.Write = () => throw new HttpRequestException();
        await vm.SaveAsync(false);
        Assert.True(vm.HasUnknownWrite);
        vm.SuspendForAuthentication();
        f.Role(LedgerRole.Editor, null);
        await vm.ResumeAsync(f.Context.Api);
        Assert.True(vm.CanRetryWrite);
        Assert.False(row.CanEdit);
        Assert.Single(f.Writes);
        Assert.Single(f.EstimateReads);
        Assert.Single(f.DateReads);
        f.Write = () => new(HttpStatusCode.NoContent);
        await vm.RetryWriteAsync();
        Assert.Equal(f.Writes[0], f.Writes[1]);
    }

    [Fact]
    public async Task PartialPermissionLossDoesNotDropAnUnauthorisedChangedRowOrUnlockAfterFullLoss()
    {
        using var f = new Fixture();
        f.Day = d => Task.FromResult(f.Stored(d, true));
        var vm = await f.Open(Date);
        vm.Rows[1].BalanceText = "30";
        f.Role(LedgerRole.Editor, f.Person);
        vm.MastersChanged();
        Assert.Equal("30", vm.Rows[1].BalanceText);
        Assert.False(vm.CanSave);
        Assert.True(vm.CanReload);
        f.Role(LedgerRole.Viewer, null);
        vm.MastersChanged();
        f.Role(LedgerRole.Admin, f.Person);
        vm.MastersChanged();
        Assert.True(vm.IsReadOnly);
        Assert.False(vm.CanReload);
        await vm.ReloadAsync();
        Assert.Single(f.DateReads);
    }

    [Fact]
    public async Task DeniedWriteWaitsForExplicitPermissionRecheckAndNeverSavesAPartialDate()
    {
        using var f = new Fixture();
        f.Day = d => Task.FromResult(f.Stored(d, true));
        var vm = await f.Open(Date);
        vm.Rows[1].BalanceText = "21";
        f.Write = () => new(HttpStatusCode.Forbidden);
        f.Permission = () => ManagementTestContext.StoreUnavailable();
        await vm.SaveAsync(false);
        Assert.True(vm.CanRetryMasters);
        Assert.False(vm.CanSave);
        Assert.False(vm.CanRetryWrite);
        Assert.False(vm.CanReload);
        Assert.Equal("21", vm.Rows[1].BalanceText);
        f.Permission = () => ManagementTestContext.Json(new LedgerInfo(f.Context.LedgerId, "台帳", LedgerRole.Editor, f.Version, f.Person));
        await vm.RetryMastersAsync();
        Assert.True(vm.CanReload);
        Assert.False(vm.CanSave);
        Assert.Equal("21", vm.Rows[1].BalanceText);
        Assert.Single(f.Writes);
        Assert.Single(f.DateReads);
        Assert.Equal(2, f.PermissionReads);
        Assert.Equal(0, f.MasterReads);
    }

    [Fact]
    public async Task SuccessfulEmptyReloadReturnsHomeInsteadOfOpeningAnEmptyEditor()
    {
        using var f = new Fixture();
        f.Day = d => Task.FromResult(f.Stored(d));
        var vm = await f.Open(Date);
        vm.Rows[0].Memo = "維持";
        f.Write = () => Conflict("revision_conflict", "balances[0].revision");
        await vm.SaveAsync(false);
        var completions = new List<(DateOnly, bool)>();
        vm.Completed += (date, deleted) =>
        {
            completions.Add((date, deleted));
            return Task.CompletedTask;
        };
        f.Day = _ => Task.FromResult(f.Empty());
        await vm.ReloadAsync();
        Assert.Equal((Date, true), Assert.Single(completions));
        Assert.True(vm.MissingOnReload);
        Assert.False(vm.CanReload);
        Assert.False(vm.CanSave);
        Assert.Single(f.Writes);
        Assert.Empty(f.EstimateReads);
    }

    [Fact]
    public async Task NewDuplicateIsNeverMergedAndMovedDateCanBeCorrectedWithoutDiscarding()
    {
        using var f = new Fixture();
        var vm = await f.Open();
        await vm.StartAsync();
        vm.Rows[0].BalanceText = "18";
        f.Write = () => Conflict("duplicate_balance", "balances[0]");
        await vm.SaveAsync(false);
        Assert.True(vm.CanOpenExisting);
        Assert.False(vm.CanSave);
        Assert.Equal("18", vm.Rows[0].BalanceText);
        f.Day = d => Task.FromResult(f.Stored(d));
        await vm.OpenExistingAsync();
        Assert.NotNull(vm.OriginalDate);
        Assert.Equal("10", vm.Rows[0].BalanceText);
        var original = vm.OriginalDate!.Value;
        vm.DateText = original.AddDays(-1).ToString("yyyy/MM/dd");
        await vm.CommitDateAsync();
        Assert.False(vm.CanSave);
        Assert.False(vm.CanOpenExisting);
        f.Day = _ => Task.FromResult(f.Empty());
        vm.DateText = original.AddDays(-2).ToString("yyyy/MM/dd");
        await vm.CommitDateAsync();
        Assert.True(vm.CanSave);
        await vm.SaveAsync(false);
        Assert.False(vm.CanSave);
        Assert.False(vm.CanReload);
        Assert.True(vm.CanChangeDate);
    }

    private static HttpResponseMessage Conflict(string code, string field) => new(HttpStatusCode.Conflict)
    {
        Content = JsonContent.Create(new { type = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#" + code,
            title = "競合", status = 409, detail = "変更されています。", field }, mediaType: new("application/problem+json"))
    };

    private sealed class Fixture : IDisposable
    {
        internal readonly Guid Person = Guid.NewGuid(), Method = Guid.NewGuid(), Id = Guid.NewGuid(), Version = Guid.NewGuid();
        private readonly Guid other = Guid.NewGuid(), otherMethod = Guid.NewGuid(), ledger = Guid.NewGuid();
        internal List<DateOnly> DateReads { get; } = [];
        internal List<DateOnly> EstimateReads { get; } = [];
        internal List<(string Key, string Body)> Writes { get; } = [];
        internal Func<DateOnly, Task<HttpResponseMessage>> Day, Estimate;
        internal Func<HttpResponseMessage>? Permission;
        internal int PermissionReads, MasterReads;
        internal Func<HttpResponseMessage> Write = () => new(HttpStatusCode.NoContent);
        private readonly PeopleInfo people;
        private PaymentMethodsInfo methods;
        internal bool FailMaster;
        internal void EndOtherMethod() => methods = methods with { PaymentMethods = methods.PaymentMethods.Select(m =>
            m.OwnerPersonId == other ? m with { ValidTo = DateOnly.FromDateTime(DateTime.Today).AddDays(-1) } : m).ToArray() };
        private readonly HttpClient http;
        internal RecordEditorContext Context { get; }
        internal Fixture()
        {
            Day = _ => Task.FromResult(Empty());
            Estimate = d => Task.FromResult(Estimates(d, "0"));
            people = new([new(Person,"A",null,null,Version),new(other,"B",null,null,Version)], Version);
            methods = new([new(Method,Person,"現金",null,null,Version,true),new(otherMethod,other,"現金",null,null,Version)],
                [new(Person,Version),new(other,Version)]);
            var endpoint = ApiEndpoint.Parse("https://synthetic.example");
            http = new(new Handler(Respond));
            var api = new MonetailApiClient(new(new AuthenticationApiClient(endpoint, http, "monetail-windows"), endpoint, new Store()), http);
            Context = new(api, ledger, Guid.NewGuid(), endpoint.Value, default);
            Role(LedgerRole.Admin, Person);
            var gen = api.Masters.Capture();
            api.Masters.UpdatePeople(gen, ledger, people);
            api.Masters.UpdatePayments(gen, ledger, methods);
        }
        internal void Role(LedgerRole role, Guid? self) => Context.Api.Masters.ConfirmPermissions(Context.Api.Masters.Capture(), ledger, new(role, self), default);
        internal async Task<BalanceEditorViewModel> Open(DateOnly? date = null) =>
            Assert.IsType<BalanceEditorViewModel>(await BalanceEditorViewModel.OpenAsync(Context, date));
        internal HttpResponseMessage Empty() => ManagementTestContext.Json(new { balances = Array.Empty<object>(), nextCursor = (string?)null });
        internal HttpResponseMessage Estimates(DateOnly date, string amount) => ManagementTestContext.Json(new { date,
            estimates = new[] { new { paymentMethodId = Method, status = "calculated", amount = (string?)amount },
                new { paymentMethodId = otherMethod, status = "no_data", amount = (string?)null } } });
        internal HttpResponseMessage Stored(DateOnly date, bool both = false, string amount = "10")
        {
            object Row(Guid method, Guid id) => new { balanceId = id, date, paymentMethodId = method, balance = amount,
                valuationAmount = (string?)null, memo = (string?)null, revision = Version };
            return ManagementTestContext.Json(new { balances = both ? new[] { Row(Method, Id), Row(otherMethod, other) } : [Row(Method, Id)], nextCursor = (string?)null });
        }
        private async Task<HttpResponseMessage> Respond(HttpRequestMessage request)
        {
            var uri = request.RequestUri!;
            if (request.Method == HttpMethod.Patch)
            {
                Writes.Add((request.Headers.GetValues("Idempotency-Key").Single(), await request.Content!.ReadAsStringAsync()));
                return Write();
            }
            if (uri.AbsolutePath == $"/ledgers/{ledger:D}")
            {
                PermissionReads++;
                return Permission!();
            }
            if (uri.AbsolutePath.EndsWith("/people") || uri.AbsolutePath.EndsWith("/payment-methods"))
            {
                MasterReads++;
                if (FailMaster) return ManagementTestContext.StoreUnavailable();
                return uri.AbsolutePath.EndsWith("/people") ? ManagementTestContext.Json(people) : ManagementTestContext.Json(methods);
            }
            var day = DateOnly.ParseExact(uri.Query["?date=".Length..], "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            if (uri.AbsolutePath.EndsWith("/estimates")) { EstimateReads.Add(day); return await Estimate(day); }
            DateReads.Add(day); return await Day(day);
        }
        public void Dispose() { Context.Api.Dispose(); http.Dispose(); }
        private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => respond(request);
        }
        private sealed class Store : ITokenStore
        {
            private TokenSet? saved = new("access", "refresh", DateTimeOffset.UtcNow.AddMinutes(10));
            public TokenSet? Load(ApiEndpoint e) => saved;
            public void Save(ApiEndpoint e, TokenSet t) => saved = t;
            public void Clear() => saved = null;
        }
    }
}
