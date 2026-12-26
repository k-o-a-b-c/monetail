using Monetail.Domain.Masters;
using System.Text.Json;
using System.Text.Json.Serialization;
using Monetail.Domain.Ledgers;
using Monetail.Windows.Authentication;
using System.Net;
using System.Net.Http.Json;
using Monetail.Windows.Client;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Management;

namespace Monetail.Windows.Presentation.Tests;

internal sealed class ManagementTestContext : IDisposable
{
    private readonly HttpClient http;
    private readonly Store tokens = new();
    public ManagementContext Context { get; }
    public List<(HttpMethod Method, string Path, string? Body, string? Key)> Requests { get; } = [];
    public bool FailPermissionCheck { get; set; }
    public int PermissionReads { get; private set; }
    public bool RejectPermissionAuthentication { get; set; }
    public PeoplePermissions ConfirmedPermissions { get; set; }
    public ManagementTestContext(Func<HttpRequestMessage, HttpResponseMessage> respond, string role = "Admin", Guid? person = null)
    {
        var ledger = Guid.NewGuid();
        ConfirmedPermissions = new(role is { } roleName ? Enum.Parse<LedgerRole>(roleName) : null, person);
        var endpoint = ApiEndpoint.Parse("https://synthetic-api.example");
        http = new(new Handler(request =>
        {
            if (request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath == $"/ledgers/{ledger:D}")
            {
                PermissionReads++;
                if (RejectPermissionAuthentication)
                    return new(HttpStatusCode.Unauthorized);
                return FailPermissionCheck ? new(HttpStatusCode.ServiceUnavailable) :
                    ConfirmedPermissions.CurrentRole is not { } confirmedRole ? IndividualFailure(HttpStatusCode.NotFound) :
                    Json(new LedgerInfo(ledger, "家計簿", confirmedRole, Guid.NewGuid(), ConfirmedPermissions.MyPersonId));
            }
            if (RejectPermissionAuthentication && request.RequestUri!.AbsolutePath == "/connect/token")
                return Json(new { error = "invalid_grant" }, HttpStatusCode.BadRequest);
            Requests.Add((request.Method, request.RequestUri!.AbsolutePath, request.Content?.ReadAsStringAsync().GetAwaiter().GetResult(),
                request.Headers.TryGetValues("Idempotency-Key", out var keys) ? keys.Single() : null));
            return respond(request);
        }));
        var api = new MonetailApiClient(new(new AuthenticationApiClient(endpoint, http, "monetail-windows"), endpoint, tokens), http);
        api.Masters.ConfirmPermissions(api.Masters.Capture(), ledger, ConfirmedPermissions, default);
        Context = new(api, ledger, "家計簿",
            Guid.NewGuid(), endpoint.Value, ExecuteAsync);
    }
    internal static HttpResponseMessage IndividualFailure(HttpStatusCode status) => status == HttpStatusCode.NotFound
        ? new(status)
        {
            Content = JsonContent.Create(new
            {
                type = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#not_found",
                title = "不存在", detail = "確認できません。", status = 404
            }, mediaType: new("application/problem+json"))
        }
        : new(status);
    internal static HttpResponseMessage StoreUnavailable() => new(HttpStatusCode.ServiceUnavailable)
    {
        Content = new StringContent("""{"type":"https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#store_unavailable","title":"一時停止","status":503,"detail":"非公開の文言"}""",
            System.Text.Encoding.UTF8, "application/problem+json")
    };

    public void SetPermissions(string role, Guid? person)
    {
        ConfirmedPermissions = new(role is { } roleName ? Enum.Parse<LedgerRole>(roleName) : null, person);
        var cache = Context.Api.Masters;
        cache.ConfirmPermissions(cache.Capture(), Context.LedgerId, ConfirmedPermissions, default);
        Context.RefreshPermissions();
    }

    public void RestoreAuthentication()
    {
        var endpoint = ApiEndpoint.Parse(Context.Origin);
        tokens.Restore();
        var oldApi = Context.Api;
        var session = new ClientSession(new AuthenticationApiClient(endpoint, http, "monetail-windows"), endpoint, tokens);
        Context.Rebind(new(session, http));
        oldApi.Dispose();
    }

    private async Task ExecuteAsync(Func<Task> action, Action<string>? failed)
    {
        Context.IsBusy = true;
        try { await action(); }
        catch (ApiConnectionException) { failed?.Invoke("接続できませんでした。"); }
        catch (CategoryRequestException error) when (error.StatusCode == HttpStatusCode.ServiceUnavailable)
        {
            failed?.Invoke("サーバーが一時的に利用できません。");
        }
        finally { Context.IsBusy = false; }
    }
    internal static HttpResponseMessage RevisionProblem(bool unexpectedLatest = false)
    {
        var body = new Dictionary<string, object>
        {
            ["type"] = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#revision_conflict",
            ["status"] = 409, ["title"] = "更新されています。", ["detail"] = "最新の内容を確認してください。"
        };
        if (unexpectedLatest)
            body["latest"] = new { };
        return new(HttpStatusCode.Conflict) { Content = JsonContent.Create(body, new("application/problem+json"), BusinessJson) };
    }

    internal static readonly JsonSerializerOptions BusinessJson = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter<LedgerRole>(), new JsonStringEnumConverter<IncomeExpenseKind>() }
    };

    public static HttpResponseMessage Json(object value, HttpStatusCode status = HttpStatusCode.OK) => new(status) { Content = JsonContent.Create(value, options: BusinessJson) };
    public void Dispose() { Context.Dispose(); http.Dispose(); }
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => Task.FromResult(respond(request));
    }
    private sealed class Store : ITokenStore
    {
        private TokenSet? current = new("access", "refresh", DateTimeOffset.UtcNow.AddMinutes(10));
        public void Restore() => current = new("new-access", "new-refresh", DateTimeOffset.UtcNow.AddMinutes(10));
        public TokenSet? Load(ApiEndpoint endpoint) => current;
        public void Save(ApiEndpoint endpoint, TokenSet tokens) => current = tokens;
        public void Clear() => current = null;
    }
}
