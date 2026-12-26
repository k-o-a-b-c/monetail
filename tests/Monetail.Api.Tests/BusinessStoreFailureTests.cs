using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Monetail.Api.Features.Monetail.Ledgers;
using Monetail.Api.Persistence;
using Monetail.Authentication;
using Xunit;

namespace Monetail.Api.Tests;

/// <summary>認証を通過した業務HTTP境界で保存先障害と内部異常を区別する。</summary>
public sealed class BusinessStoreFailureTests
{
    private const string Secret = "synthetic-sensitive-database-detail";

    [Fact]
    public async Task ActualSqliteWriteLockReturns503AndSameCreateRequestSucceedsAfterUnlock()
    {
        await using var app = await LoginTestApp.CreateAsync();
        await using var factory = app.Factory.WithWebHostBuilder(builder =>
            builder.UseSetting("ConnectionStrings:Monetail",
                new SqliteConnectionStringBuilder(app.Database.ConnectionString) { DefaultTimeout = 1 }.ToString()));
        using var client = app.Client(factory);
        await app.LoginAsync(client);
        await LoginTestApp.CsrfAsync(client);

        var before = app.Database.Snapshot();
        var input = new { requestId = Guid.NewGuid(), name = "保存先の競合" };
        using (var connection = app.Database.OpenForeignKeyConnection())
        using (var transaction = connection.BeginTransaction())
        {
            using var failed = await client.PostBusinessAsync("/ledgers", input);
            await AssertProblemAsync(failed, 503);
        }
        Assert.Equal(before, app.Database.Snapshot());

        using var retry = await client.PostBusinessAsync("/ledgers", input);
        var created = await retry.ReadCreatedLedgerAsync();
        Assert.Equal(input.name, created.Name);
        using var response = await client.GetAsync("/ledgers");
        response.EnsureSuccessStatusCode();
        var list = await response.Content.ReadFromJsonAsync<LedgerListResponse>();
        Assert.Equal(created.LedgerId, Assert.Single(list!.Ledgers).LedgerId);
    }

    [Fact]
    public async Task FailureAfterCommitReturns500WithoutDenyingTheRecordedWrite()
    {
        await using var app = await LoginTestApp.CreateAsync();
        var mutation = new AfterCommitFailure();
        await using var factory = app.Factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.AddDbContext<ApiDbContext>((_, options) => options.AddInterceptors(mutation))));
        using var client = app.Client(factory);
        await app.LoginWithCsrfAsync(client);

        var input = new { requestId = Guid.NewGuid(), name = "確定済み" };
        mutation.Armed = true;
        using var failure = await client.PostBusinessAsync("/ledgers", input);
        await AssertProblemAsync(failure, 500);
        Assert.False(mutation.Armed);
        Assert.Equal(1L, app.Database.Scalar("SELECT COUNT(*) FROM ledgers"));
        Assert.Equal(1L, app.Database.Scalar("SELECT COUNT(*) FROM operation_requests"));
        var beforeRetry = app.Database.Snapshot();

        using var retry = await client.PostBusinessAsync("/ledgers", input);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        var list = await retry.Content.ReadFromJsonAsync<LedgerListResponse>();
        Assert.Equal(input.name, Assert.Single(list!.Ledgers).Name);
        Assert.Equal(beforeRetry, app.Database.Snapshot());
    }

    [Theory]
    [InlineData(5, 5, false, 503)]
    [InlineData(5, 517, true, 503)]
    [InlineData(6, 262, false, 503)]
    [InlineData(6, 6, true, 503)]
    [InlineData(8, 8, false, 500)]
    [InlineData(10, 778, true, 500)]
    [InlineData(11, 11, false, 500)]
    [InlineData(13, 13, true, 500)]
    [InlineData(14, 14, false, 500)]
    [InlineData(19, 2067, true, 500)]
    [InlineData(19, 787, false, 500)]
    public async Task TaxRateReadClassifiesOnlyBusyAndLockedByPrimaryCode(int primary, int extended, bool wrapped, int status)
    {
        var sqlite = new SqliteException(Secret, primary, extended);
        await CheckReadFailureAsync(wrapped ? new DbUpdateException(Secret, sqlite) : sqlite, status);
    }

    [Theory]
    [InlineData("invalid-operation")]
    [InlineData("io")]
    [InlineData("unexpected")]
    [InlineData("db-update")]
    public async Task NonSqliteFailuresReturn500(string kind)
    {
        Exception failure = kind switch
        {
            "invalid-operation" => new InvalidOperationException(Secret),
            "io" => new IOException(Secret),
            "unexpected" => new NotSupportedException(Secret),
            _ => new DbUpdateException(Secret)
        };
        await CheckReadFailureAsync(failure, 500);
    }

    [Fact]
    public async Task BusinessReadPreservesHttpRejection()
    {
        await using var app = await LoginTestApp.CreateAsync();
        var mutation = new TaxReadFailure(new BadHttpRequestException(Secret, 413));
        await using var factory = app.Factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.AddDbContext<ApiDbContext>((_, options) => options.AddInterceptors(mutation))));
        using var client = app.Client(factory);
        client.DefaultRequestHeaders.Add("Cookie", await LoginCookieAsync(app));
        mutation.Armed = true;
        using var response = await client.GetAsync("/tax-rates");
        Assert.Equal((HttpStatusCode)413, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync());
        Assert.False(mutation.Armed);
    }

    [Fact]
    public async Task CancellationIsNotConvertedToProblemDetails()
    {
        var filter = new LedgerApiFilter(NullLogger<LedgerApiFilter>.Instance);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var http = new DefaultHttpContext { RequestAborted = cancellation.Token };
        var invocation = new DefaultEndpointFilterInvocationContext(http);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await filter.InvokeAsync(invocation, _ => ValueTask.FromCanceled<object?>(cancellation.Token)));
    }

    [Fact]
    public async Task FailureAfterResponseStartsPropagatesInsteadOfBeingRewrittenByHostFilter()
    {
        await using var app = await LoginTestApp.CreateAsync();
        await using var scope = app.Factory.Services.CreateAsyncScope();
        var host = scope.ServiceProvider.GetRequiredService<AuthRequestFilter>();
        var business = new LedgerApiFilter(NullLogger<LedgerApiFilter>.Instance);
        var http = new DefaultHttpContext();
        http.Features.Set<IHttpResponseFeature>(new StartedResponse());
        http.Items[typeof(AuthRequestFilter)] = true; // CSRF確認済みの業務境界。
        Assert.True(http.Response.HasStarted);
        var invocation = new DefaultEndpointFilterInvocationContext(http);
        var original = new InvalidOperationException(Secret);

        var propagated = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await host.InvokeForHostAsync(invocation,
                inner => business.InvokeAsync(inner, _ => throw original), (_, result) => result));
        Assert.Same(original, propagated);
    }

    private sealed class StartedResponse : HttpResponseFeature
    {
        public override bool HasStarted => true;
    }

    private static async Task<string> LoginCookieAsync(LoginTestApp app)
    {
        using var client = app.Client();
        await app.LoginAsync(client);
        return app.SessionCookie;
    }

    private static async Task CheckReadFailureAsync(Exception failure, int status)
    {
        await using var app = await LoginTestApp.CreateAsync();
        var mutation = new TaxReadFailure(failure);
        await using var factory = app.Factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.AddDbContext<ApiDbContext>((_, options) => options.AddInterceptors(mutation))));
        using var client = app.Client(factory);
        client.DefaultRequestHeaders.Add("Cookie", await LoginCookieAsync(app));

        // 認証や通常のDB初期処理ではなく、業務のSELECTだけで例外を発生させる。
        mutation.Armed = true;
        using var response = await client.GetAsync("/tax-rates");
        await AssertProblemAsync(response, status);
        Assert.False(mutation.Armed);
        using var retry = await client.GetAsync("/tax-rates");
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
    }

    private static async Task AssertProblemAsync(HttpResponseMessage response, int status)
    {
        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Null(response.Headers.RetryAfter);
        Assert.Null(response.Headers.Location);
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain(Secret, body, StringComparison.Ordinal);
        using var document = JsonDocument.Parse(body);
        var problem = document.RootElement;
        if (status == 503)
        {
            StoreProblemAssertions.AssertBody(problem);
        }
        else
        {
            StoreProblemAssertions.AssertInternalError(problem);
            Assert.Equal("処理を完了できませんでした。", problem.GetProperty("detail").GetString());
        }
        Assert.False(problem.TryGetProperty("rates", out _));
    }

    private sealed class AfterCommitFailure : DbTransactionInterceptor
    {
        public bool Armed { get; set; }

        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken token = default)
        {
            if (Armed)
            {
                Armed = false;
                throw new InvalidOperationException(Secret);
            }
            return Task.CompletedTask;
        }
    }

    private sealed class TaxReadFailure(Exception failure) : DbCommandInterceptor
    {
        public bool Armed { get; set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken token = default)
        {
            if (Armed && command.CommandText.Contains("FROM \"tax_rate_history\"", StringComparison.Ordinal))
            {
                Armed = false;
                throw failure;
            }
            return ValueTask.FromResult(result);
        }
    }
}
