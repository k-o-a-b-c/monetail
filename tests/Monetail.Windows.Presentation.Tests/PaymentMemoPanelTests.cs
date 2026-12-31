using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Monetail.Domain.Ledgers;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.PaymentMemos;
using Monetail.Windows.Presentation.Records;
using Xunit;

namespace Monetail.Windows.Presentation.Tests;

public sealed class PaymentMemoPanelTests
{
    private static readonly DateOnly Today = new(2026, 12, 31);

    [Fact]
    public async Task UsesOwnOrderAndOnlyFetchesBothOnEntryAndCleanExpansion()
    {
        using var f = new Fixture();
        await f.Model.SetExpandedAsync(false);
        Assert.Empty(f.Reads);
        await f.Open();
        Assert.Equal([f.SelfPay, f.OtherPay], f.Model.Rows.Select(r => r.PaymentMethodId));
        Assert.Equal("現金", f.Self.PaymentName);
        Assert.Equal("（他）カード", f.Other.PaymentName);
        Assert.Equal("0", f.Self.EstimateText);
        Assert.Equal("—", f.Other.EstimateText);
        await f.Model.SetExpandedAsync(true);
        Assert.Equal(2, f.Reads.Count);
        await f.Model.SetExpandedAsync(false);
        await f.Model.SetExpandedAsync(true);
        Assert.Equal(4, f.Reads.Count);
        f.Self.Memo = "未保存";
        var row = f.Self;
        await f.Model.SetExpandedAsync(false);
        await f.Model.SetExpandedAsync(true);
        Assert.Same(row, f.Self);
        Assert.Equal("未保存", f.Self.Memo);
        Assert.Equal(2, f.MemoGets);
        Assert.Equal(3, f.EstimateGets);
    }

    [Fact]
    public async Task OptionalDateValidationAndWarningAreIndependentOfUnsavedChanges()
    {
        using var f = new Fixture();
        await f.Open();
        var row = f.Self;
        Assert.True(row.IsUnchecked);
        row.DateText = "12/";
        Assert.Null(row.DateError);
        row.CommitDate();
        Assert.NotNull(row.DateError);
        Assert.Equal("12/", row.DateText);
        Assert.False(f.Model.CanSave);
        row.SetToday();
        Assert.Equal("2026/12/31", row.DateText);
        Assert.Null(row.DateError);
        Assert.False(row.IsUnchecked);
        Assert.True(f.Model.CanSave);
        row.DateText = "";
        row.CommitDate();
        Assert.True(row.IsUnchecked);
        Assert.False(f.Model.IsDirty);
        row.Memo = new string('a',101);
        Assert.NotNull(row.MemoError);
        Assert.False(f.Model.CanSave);
    }

    [Fact]
    public async Task PatchOnlyChangedRowsDeletingBothFieldsAndAdoptsReturnedFullList()
    {
        using var f = new Fixture();
        f.Memos = () => Task.FromResult(f.Stored("元"));
        f.Write = () => f.Stored("別の行", other: true);
        await f.Open();
        f.Self.Memo = "";
        f.Other.SetToday();
        f.Other.DateText = "";
        f.Other.CommitDate();
        await f.Model.SaveAsync();
        using var document = JsonDocument.Parse(Assert.Single(f.Writes).Body);
        var change = Assert.Single(document.RootElement.GetProperty("paymentMemos").EnumerateArray());
        Assert.Equal(f.SelfPay, change.GetProperty("paymentMethodId").GetGuid());
        Assert.Equal(f.Revision, change.GetProperty("revision").GetGuid());
        Assert.Equal(JsonValueKind.Null, change.GetProperty("memo").ValueKind);
        Assert.Equal(JsonValueKind.Null, change.GetProperty("checkDate").ValueKind);
        Assert.False(f.Model.IsDirty);
        Assert.Equal("別の行", f.Other.Memo);
        Assert.Equal(1, f.MemoGets);
        Assert.Equal(1, f.EstimateGets);
    }

    [Fact]
    public async Task MemoAndEstimateFailuresRetryIndependentlyAndDoNotQueueWrites()
    {
        using var f = new Fixture();
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Memos = () =>
        {
            start.TrySetResult();
            return gate.Task;
        };
        f.Estimate = _ => ManagementTestContext.StoreUnavailable();
        var reading = f.Open();
        await start.Task;
        await f.Model.SaveAsync();
        gate.SetResult(ManagementTestContext.StoreUnavailable());
        await reading;
        Assert.Empty(f.Writes);
        Assert.False(f.Self.CanEdit);
        Assert.True(f.Model.CanRetryMemos);
        f.Memos = () => Task.FromResult(f.Empty());
        await f.Model.RetryMemosAsync();
        Assert.True(f.Self.CanEdit);
        Assert.True(f.Model.CanRetryEstimate);
        f.Self.Memo = "入力";
        Assert.True(f.Model.CanSave);
        f.Estimate = day => f.Estimates(day, overflow: true);
        await f.Model.RetryEstimateAsync();
        Assert.Equal("範囲超過", f.Self.EstimateText);
        Assert.Equal("入力", f.Self.Memo);
        Assert.Equal(2, f.MemoGets);
        Assert.Equal(2, f.EstimateGets);
    }

    [Fact]
    public async Task AffectedEstimatesOnlyAndMidnightKeepMemosEvenWhenMethodExpires()
    {
        using var f = new Fixture();
        f.EndSelf(Today);
        await f.Open();
        f.Self.SetToday();
        await f.Model.InvalidateEstimateAsync([Guid.NewGuid()]);
        Assert.Equal(1, f.EstimateGets);
        await f.Model.InvalidateEstimateAsync([f.SelfPay]);
        Assert.Equal(2, f.EstimateGets);
        await f.Model.CheckDateAsync(Today.AddDays(1));
        Assert.Equal("現金（期間外）", f.Self.PaymentName);
        Assert.True(f.Self.IsUnchecked);
        Assert.True(f.Self.CanEdit);
        Assert.Equal("", f.Self.EstimateText);
        Assert.Equal(1, f.MemoGets);
        await f.Model.SetExpandedAsync(false);
        await f.Model.InvalidateEstimateAsync([f.OtherPay]);
        Assert.Equal(3, f.EstimateGets);
    }

    [Fact]
    public async Task ConflictKeepsEveryInputUntilExplicitReadSucceeds()
    {
        using var f = new Fixture();
        await f.Open();
        f.Write = Conflict;
        f.Self.Memo = "自分";
        f.Other.Memo = "他";
        await f.Model.SaveAsync();
        Assert.True(f.Model.CanReload);
        Assert.False(f.Self.CanEdit);
        Assert.False(f.Model.CanSave);
        f.Memos = () => Task.FromResult(ManagementTestContext.StoreUnavailable());
        await f.Model.ReloadAsync();
        Assert.Equal("自分", f.Self.Memo);
        Assert.Equal("他", f.Other.Memo);
        Assert.True(f.Model.CanReload);
        f.Memos = () => Task.FromResult(f.Stored("最新"));
        await f.Model.ReloadAsync();
        Assert.Equal("最新", f.Self.Memo);
        Assert.False(f.Model.CanReload);
        Assert.False(f.Model.IsDirty);
        Assert.Single(f.Writes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NewConflictReloadSupersedesMemoListAwaitingMasters(bool latestGetFailsFirst)
    {
        using var f = new Fixture();
        await f.Open();
        f.Self.Memo = "入力を保持";
        f.Write = Conflict;
        await f.Model.SaveAsync();

        f.AddNewMethodOnServer();
        f.Memos = () => Task.FromResult(f.Stored("他端末で削除するメモ", id: f.NewMethod));
        f.FailMasters = true;
        await f.Model.ReloadAsync();
        Assert.True(f.Model.CanReload);
        Assert.True(f.Model.CanRetryMasters);
        Assert.Equal("入力を保持", f.Self.Memo);
        f.FailMasters = false;

        if (latestGetFailsFirst)
        {
            f.Memos = () => Task.FromResult(ManagementTestContext.StoreUnavailable());
            await f.Model.ReloadAsync();
            await f.Model.RetryMastersAsync();
            Assert.True(f.Model.CanReload);
            Assert.False(f.Self.CanEdit);
            Assert.Equal("入力を保持", f.Self.Memo);
        }

        var latestRevision = Guid.NewGuid();
        f.Memos = () => Task.FromResult(ManagementTestContext.Json(new
        {
            paymentMemos = new[] { new PaymentMemoInfo(f.SelfPay, null, "最新のメモ", latestRevision) }
        }));
        await f.Model.ReloadAsync();
        Assert.Equal("最新のメモ", f.Self.Memo);
        Assert.Empty(f.Model.Rows.Single(r => r.PaymentMethodId == f.NewMethod).Memo);
        Assert.False(f.Model.IsDirty);
        Assert.False(f.Model.CanReload);
        Assert.True(f.Self.CanEdit);
        Assert.Single(f.Writes);
        Assert.Equal(latestGetFailsFirst ? 4 : 3, f.MemoGets);

        f.Self.Memo = "新しい変更";
        f.Write = f.Empty;
        await f.Model.SaveAsync();
        Assert.Equal(2, f.Writes.Count);
        using var document = JsonDocument.Parse(f.Writes[1].Body);
        var row = Assert.Single(document.RootElement.GetProperty("paymentMemos").EnumerateArray());
        Assert.Equal(f.SelfPay, row.GetProperty("paymentMethodId").GetGuid());
        Assert.Equal(latestRevision, row.GetProperty("revision").GetGuid());
    }

    [Fact]
    public async Task UnknownWriteKeepsOriginalBytesThroughAuthenticationAndChangedOwnership()
    {
        using var f = new Fixture();
        await f.Open();
        f.Self.Memo = "不明";
        f.Write = () => throw new HttpRequestException();
        await f.Model.SaveAsync();
        Assert.True(f.Model.HasUnknownWrite);
        Assert.False(f.Self.CanEdit);
        f.Model.SuspendForAuthentication();
        f.Role(LedgerRole.Editor, null);
        await f.Model.ResumeAsync(f.Api);
        Assert.True(f.Model.CanRetryWrite);
        Assert.Equal(1, f.MemoGets);
        Assert.Equal(1, f.EstimateGets);
        Assert.Single(f.Writes);
        f.Write = () => f.Stored("保存済み");
        await f.Model.RetryWriteAsync();
        Assert.Equal(2, f.Writes.Count);
        Assert.Equal(f.Writes[0], f.Writes[1]);
        Assert.False(f.Model.HasUnknownWrite);
        Assert.False(f.Model.IsDirty);
    }

    [Fact]
    public async Task LostOwnerRowCannotBeSilentlyExcludedOrReactivated()
    {
        using var f = new Fixture();
        await f.Open();
        f.Self.Memo = "残す";
        f.Other.Memo = "自動除外しない";
        f.Role(LedgerRole.Editor, f.SelfPerson);
        await f.Model.MastersChangedAsync();
        Assert.True(f.Other.CanDiscard);
        Assert.False(f.Other.CanEdit);
        Assert.False(f.Model.CanSave);
        f.Role(LedgerRole.Admin, f.SelfPerson);
        await f.Model.MastersChangedAsync();
        Assert.False(f.Other.CanEdit);
        f.Other.Discard();
        Assert.False(f.Other.IsDirty);
        Assert.True(f.Model.CanSave);
        Assert.Equal("残す", f.Self.Memo);
        Assert.Empty(f.Writes);
    }

    [Fact]
    public async Task SuccessFollowedByMissingMasterNeverCreatesAnotherWrite()
    {
        using var f = new Fixture();
        await f.Open();
        f.Self.Memo = "保存";
        f.AddNewMethodOnServer();
        f.Write = () => f.Stored("新規行", id: f.NewMethod);
        f.FailMasters = true;
        await f.Model.SaveAsync();
        Assert.False(f.Model.IsDirty);
        Assert.True(f.Model.CanRetryMasters);
        Assert.False(f.Model.CanSave);
        Assert.False(f.Model.HasUnknownWrite);
        f.FailMasters = false;
        await f.Model.RetryMastersAsync();
        Assert.Equal("新規行", f.Model.Rows.Single(r => r.PaymentMethodId == f.NewMethod).Memo);
        Assert.Single(f.Writes);
        Assert.Equal(1, f.MemoGets);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedEstimateMasterRecheckNeverShowsOldAmountOrNoDataAndRetriesOnlyMasters(bool reopening)
    {
        using var f = new Fixture();
        f.Memos = () => Task.FromResult(f.Stored("保存済み"));
        if (reopening)
        {
            await f.Open();
            Assert.Equal("0", f.Self.EstimateText);
            f.Self.Memo = "未保存";
            await f.Model.SetExpandedAsync(false);
        }
        f.AddNewMethodOnServer();
        f.Estimate = d => f.Estimates(d, overflow: true);
        f.FailMasters = true;
        await f.Open();
        Assert.True(f.Model.CanRetryMasters);
        Assert.False(f.Model.CanRetryEstimate);
        Assert.False(f.Model.CanSave);
        Assert.False(f.Self.CanEdit);
        Assert.Equal("取得失敗", f.Self.EstimateText);
        Assert.Equal("取得失敗", f.Other.EstimateText);
        await f.Model.SaveAsync();

        f.FailMasters = false;
        await f.Model.RetryMastersAsync();
        Assert.Equal("範囲超過", f.Self.EstimateText);
        Assert.Equal("—", f.Other.EstimateText);
        Assert.Equal("—", f.Model.Rows.Single(r => r.PaymentMethodId == f.NewMethod).EstimateText);
        Assert.True(f.Self.CanEdit);
        Assert.Equal(reopening, f.Model.CanSave);
        Assert.Equal(reopening ? "未保存" : "保存済み", f.Self.Memo);
        Assert.Empty(f.Writes);
        Assert.Equal(1, f.MemoGets);
        Assert.Equal(reopening ? 2 : 1, f.EstimateGets);
    }

    [Fact]
    public async Task LateCollapsedReadCannotReplaceReopenedGeneration()
    {
        using var f = new Fixture();
        var began = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var delayed = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Memos = () =>
        {
            began.TrySetResult();
            return delayed.Task;
        };
        var initial = f.Open();
        await began.Task;
        await f.Model.SetExpandedAsync(false);
        f.Memos = () => Task.FromResult(f.Stored("現行"));
        var reopened = f.Open();
        delayed.SetResult(f.Stored("遅着"));
        await Task.WhenAll(initial, reopened);
        Assert.Equal("現行", f.Self.Memo);
        f.Write = () => f.Stored("新しい保存");
        f.Self.Memo = "新しい保存";
        await f.Model.SaveAsync();
        Assert.False(f.Model.IsDirty);
        Assert.Equal("新しい保存", f.Self.Memo);
        Assert.Single(f.Writes);
    }

    [Fact]
    public async Task ForbiddenWithFailedParticipationCheckRetainsBothInputsUntilExplicitDiscard()
    {
        using var f = new Fixture();
        await f.Open();
        f.Self.Memo = "本人";
        f.Other.Memo = "他人";
        f.Write = () => new(HttpStatusCode.Forbidden);
        f.Permission = () => ManagementTestContext.StoreUnavailable();
        await f.Model.SaveAsync();
        Assert.True(f.Model.CanRetryMasters);
        Assert.False(f.Model.CanSave);
        Assert.False(f.Model.CanRetryWrite);
        f.Permission = () => f.Participates(LedgerRole.Editor, f.SelfPerson);
        await f.Model.RetryMastersAsync();
        Assert.False(f.Model.CanSave);
        Assert.True(f.Other.CanDiscard);
        Assert.Equal("他人", f.Other.Memo);
        Assert.Single(f.Writes);
        f.Other.Discard();
        Assert.True(f.Model.CanSave);
        Assert.Equal("本人", f.Self.Memo);
        Assert.Single(f.Writes);
    }

    [Fact]
    public async Task ConfirmedLossOfMembershipDiscardsEvenWhenPanelCollapsed()
    {
        using var f = new Fixture();
        await f.Open();
        f.Self.Memo = "見せない";
        await f.Model.SetExpandedAsync(false);
        bool removed = false;
        f.Model.ParticipationEnded += () => removed = true;
        f.RemoveParticipation();
        await f.Model.MastersChangedAsync();
        Assert.True(removed);
        Assert.Empty(f.Model.Rows);
        Assert.False(f.Model.IsDirty);
        Assert.Equal(1, f.MemoGets);
    }

    [Fact]
    public async Task FailedEstimateIsNotRetriedJustForLoginAndResettingTheDayWhileHiddenDoesNotFetch()
    {
        using var f = new Fixture();
        f.Estimate = _ => ManagementTestContext.StoreUnavailable();
        await f.Open();
        f.Self.Memo = "保持";
        f.Model.SuspendForAuthentication();
        f.Model.SuspendForAuthentication();
        await f.Model.ResumeAsync(f.Api);
        Assert.Equal(1, f.EstimateGets);
        Assert.True(f.Model.CanRetryEstimate);
        Assert.True(f.Model.CanSave);
        await f.Model.SetExpandedAsync(false);
        f.Model.SuspendForAuthentication();
        await f.Model.CheckDateAsync(Today.AddDays(1));
        await f.Model.ResumeAsync(f.Api);
        Assert.Equal(1, f.EstimateGets);
        await f.Open();
        Assert.Equal(2, f.EstimateGets);
        Assert.Equal(1, f.MemoGets);
        Assert.Equal("保持", f.Self.Memo);
    }

    [Fact]
    public async Task InterruptedConflictReloadResumesOnlyTheExplicitRead()
    {
        using var f = new Fixture();
        await f.Open();
        f.Self.Memo = "破棄同意済み";
        f.Write = Conflict;
        await f.Model.SaveAsync();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var delayed = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Memos = () =>
        {
            started.TrySetResult();
            return delayed.Task;
        };
        var reload = f.Model.ReloadAsync();
        await started.Task;
        f.Model.SuspendForAuthentication();
        f.Memos = () => Task.FromResult(f.Stored("最新"));
        var restored = f.Model.ResumeAsync(f.Api);
        delayed.SetResult(f.Stored("旧要求"));
        await Task.WhenAll(reload, restored);
        Assert.Equal("最新", f.Self.Memo);
        Assert.False(f.Model.IsDirty);
        Assert.False(f.Model.CanReload);
        Assert.Equal(1, f.EstimateGets);
        Assert.Single(f.Writes);
    }

    [Fact]
    public async Task LostReplayRoleTerminatesUncertainOperationEvenIfLaterPromoted()
    {
        using var f = new Fixture();
        await f.Open();
        f.Self.Memo = "保持";
        f.Write = () => throw new HttpRequestException();
        await f.Model.SaveAsync();
        f.Role(LedgerRole.Viewer, null);
        await f.Model.MastersChangedAsync();
        Assert.False(f.Model.CanRetryWrite);
        Assert.Contains("結果を確認できません", f.Model.Message);
        f.Role(LedgerRole.Admin, f.SelfPerson);
        await f.Model.MastersChangedAsync();
        Assert.False(f.Model.HasUnknownWrite);
        Assert.False(f.Model.CanSave);
        Assert.False(f.Self.CanEdit);
        Assert.Equal("保持", f.Self.Memo);
        Assert.Single(f.Writes);
    }

    private static HttpResponseMessage Conflict() => new(HttpStatusCode.Conflict)
    {
        Content = JsonContent.Create(new { type = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#revision_conflict",
            title = "競合", status = 409, detail = "更新されています。", field = "paymentMemos[0].revision" }, mediaType: new("application/problem+json"))
    };

    private sealed class Fixture : IDisposable
    {
        internal readonly Guid SelfPerson = Guid.NewGuid(), SelfPay = Guid.NewGuid(), OtherPay = Guid.NewGuid(), Revision = Guid.NewGuid(), NewMethod = Guid.NewGuid();
        private readonly Guid other = Guid.NewGuid(), ledger = Guid.NewGuid();
        internal readonly List<string> Reads = [];
        internal readonly List<(string Key, string Body)> Writes = [];
        internal int MemoGets => Reads.Count(k => k == "memos");
        internal int EstimateGets => Reads.Count(k => k == "estimates");
        internal Func<Task<HttpResponseMessage>> Memos;
        internal Func<DateOnly, HttpResponseMessage> Estimate;
        internal Func<HttpResponseMessage> Write;
        internal bool FailMasters;
        internal Func<HttpResponseMessage>? Permission;
        private readonly PeopleInfo people;
        private PaymentMethodsInfo methods;
        private readonly HttpClient http;
        internal MonetailApiClient Api { get; }
        internal PaymentMemoPanelViewModel Model { get; }
        internal PaymentMemoPanelRow Self => Model.Rows.Single(r => r.PaymentMethodId == SelfPay);
        internal PaymentMemoPanelRow Other => Model.Rows.Single(r => r.PaymentMethodId == OtherPay);

        internal Fixture()
        {
            Memos = () => Task.FromResult(Empty());
            Estimate = d => Estimates(d);
            Write = Empty;
            people = new([new(other,"他",null,null,Revision),new(SelfPerson,"本人",null,null,Revision)], Revision);
            methods = new([new(OtherPay,other,"カード",null,null,Revision),new(SelfPay,SelfPerson,"現金",null,null,Revision)],
                [new(other,Revision), new(SelfPerson,Revision)]);
            var endpoint = ApiEndpoint.Parse("https://synthetic.example");
            http = new(new Handler(Respond));
            Api = new(new(new AuthenticationApiClient(endpoint, http, "monetail-windows"), endpoint, new Store()), http);
            Role(LedgerRole.Admin, SelfPerson);
            var gen = Api.Masters.Capture();
            Api.Masters.UpdatePeople(gen, ledger, people);
            Api.Masters.UpdatePayments(gen, ledger, methods);
            Model = new(new(Api, ledger, Guid.NewGuid(), endpoint.Value, default), Today);
        }
        internal void Role(LedgerRole role, Guid? id) => Api.Masters.ConfirmPermissions(Api.Masters.Capture(), ledger, new(role,id), default);
        internal HttpResponseMessage Participates(LedgerRole role, Guid? person) =>
            ManagementTestContext.Json(new LedgerInfo(ledger, "家計簿", role, Revision, person));
        internal void RemoveParticipation() => Api.Masters.ConfirmPermissions(Api.Masters.Capture(), ledger, new(null, null), default);
        internal Task Open() => Model.SetExpandedAsync(true);
        internal HttpResponseMessage Empty() => ManagementTestContext.Json(new { paymentMemos = Array.Empty<object>() });
        internal HttpResponseMessage Stored(string memo, bool other = false, Guid? id = null) => ManagementTestContext.Json(new
        {
            paymentMemos = new[] { new { paymentMethodId = id ?? (other ? OtherPay : SelfPay), memo, checkDate = (DateOnly?)null, revision = Revision } }
        });
        internal void EndSelf(DateOnly end)
        {
            methods = methods with { PaymentMethods = methods.PaymentMethods.Select(m => m.PaymentMethodId == SelfPay ? m with { ValidTo = end } : m).ToArray() };
            Api.Masters.UpdatePayments(Api.Masters.Capture(), ledger, methods);
        }
        internal void AddNewMethodOnServer() => methods = methods with
        {
            PaymentMethods = [..methods.PaymentMethods, new(NewMethod, SelfPerson, "口座", null, null, Revision)]
        };
        internal HttpResponseMessage Estimates(DateOnly date, bool overflow = false) => ManagementTestContext.Json(new { date,
            estimates = methods.PaymentMethods.Where(m => m.ValidTo is null || m.ValidTo >= date).Select(m => new
            {
                paymentMethodId = m.PaymentMethodId, status = m.PaymentMethodId == SelfPay ? overflow ? "overflow" : "calculated" : "no_data",
                amount = m.PaymentMethodId == SelfPay && !overflow ? "0" : null
            }).ToArray() });
        private async Task<HttpResponseMessage> Respond(HttpRequestMessage req)
        {
            if (req.Method == HttpMethod.Patch)
            {
                Writes.Add((req.Headers.GetValues("Idempotency-Key").Single(), await req.Content!.ReadAsStringAsync()));
                return Write();
            }
            var uri = req.RequestUri!;
            if (uri.AbsolutePath == $"/ledgers/{ledger:D}") return Permission!();
            if (uri.AbsolutePath.EndsWith("/payment-memos"))
            {
                Reads.Add("memos");
                return await Memos();
            }
            if (uri.AbsolutePath.EndsWith("/estimates"))
            {
                Reads.Add("estimates");
                return Estimate(DateOnly.ParseExact(uri.Query["?date=".Length..], "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
            }
            if (uri.AbsolutePath.EndsWith("/people") || uri.AbsolutePath.EndsWith("/payment-methods"))
            {
                if (FailMasters) return ManagementTestContext.StoreUnavailable();
                return uri.AbsolutePath.EndsWith("/people") ? ManagementTestContext.Json(people) : ManagementTestContext.Json(methods);
            }
            throw new InvalidOperationException(uri.AbsolutePath);
        }
        public void Dispose()
        {
            Model.Release();
            Api.Dispose();
            http.Dispose();
        }
        private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken token) => respond(req);
        }
        private sealed class Store : ITokenStore
        {
            private TokenSet? saved = new("access","refresh",DateTimeOffset.UtcNow.AddMinutes(10));
            public TokenSet? Load(ApiEndpoint e) => saved;
            public void Save(ApiEndpoint e, TokenSet t) => saved = t;
            public void Clear() => saved = null;
        }
    }
}
