using System.Net;
using System.Text.Json;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;

namespace Monetail.WinUI.Smoke;

public partial class App
{
    private static HttpResponseMessage OversizedTransferResponse(HttpStatusCode status)
    {
        var content = new ByteArrayContent([]);
        content.Headers.ContentType = new(status == HttpStatusCode.OK ? "application/json" : "application/problem+json");
        content.Headers.ContentLength = 16 * 1024 * 1024 + 1;
        return new(status) { Content = content };
    }

    private sealed class TransferInputServer(PaymentServer masters)
    {
        internal readonly Dictionary<Guid, TransferInfo> Rows = [];
        internal readonly List<(HttpMethod Method, string Body)> Writes = [];
        internal readonly List<Uri> Reads = [];
        internal int Details, Suggestions, Autofills;
        internal bool LoseResponse, RejectSuggestions, MalformedNotFound, DetailFailure;
        internal bool OversizedDetail;
        internal HttpStatusCode? WriteError;
        internal bool RejectAutofill;
        internal (string Name, Guid? From) LastAutofill;
        internal string? WriteErrorCode;
        internal TaskCompletionSource<bool>? DetailGate, AutofillGate, SuggestionGate;
        private readonly Dictionary<Guid, Guid> created = [];
        internal async Task<HttpResponseMessage> HandleAsync(HttpRequestMessage request, CancellationToken token)
        {
            var uri = request.RequestUri!; var path = uri.AbsolutePath; var query = TransferQueryValues(uri);
            if (path.EndsWith("/transfers/suggestions"))
            { Suggestions++; if (SuggestionGate is { } gate) await gate.Task.WaitAsync(token); return RejectSuggestions ? new(HttpStatusCode.Unauthorized) : PaymentServer.Json(new TransferSuggestionsInfo(["ATM", "ＡＴＭ", "銀行振替"], false)); }
            if (path.EndsWith("/transfers/autofill"))
            {
                var requestedFrom = query.TryGetValue("fromPaymentMethodId", out var idText) ? Guid.Parse(idText) : (Guid?)null;
                LastAutofill = (query["name"], requestedFrom);
                Autofills++;
                if (AutofillGate is { } gate)
                    await gate.Task.WaitAsync(token);
                return RejectAutofill ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                {
                    Content = System.Net.Http.Json.JsonContent.Create(new { type = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#store_unavailable", title = "保存先を利用できません。", status = 503, detail = "時間をおいて再試行してください。" },
                        new System.Net.Http.Headers.MediaTypeHeaderValue("application/problem+json"))
                }
                    : PaymentServer.Json(requestedFrom == masters.OtherActiveId
                        ? new TransferAutofillInfo(masters.OtherActiveId, masters.ActiveId)
                        : requestedFrom is null || requestedFrom == masters.ActiveId
                            ? new TransferAutofillInfo(masters.ActiveId, masters.OtherActiveId)
                            : new TransferAutofillInfo(null, null));
            }
            var detail = !path.EndsWith("/transfers");
            Guid? id = detail ? Guid.Parse(path.Split('/')[^1]) : null;
            if (request.Method == HttpMethod.Get)
            {
                Reads.Add(uri);
                if (detail)
                {
                    Details++; if (DetailGate is { } gate) await gate.Task.WaitAsync(token);
                    if (OversizedDetail)
                        return OversizedTransferResponse(HttpStatusCode.OK);
                    if (DetailFailure)
                        return new(HttpStatusCode.ServiceUnavailable);
                    return Rows.TryGetValue(id!.Value, out var row) ? PaymentServer.Json(row) : Fault(HttpStatusCode.NotFound, "not_found");
                }
                var all = Rows.Values.OrderByDescending(r => r.TransactionAt).ThenByDescending(r => r.TransferId.ToString("N"), StringComparer.Ordinal).ToArray();
                var start = query.TryGetValue("cursor", out var cursor) ? int.Parse(cursor) : 0;
                var month = query["month"];
                var filtered = month == "all" ? all : all.Where(r => r.TransactionAt.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture) == month).ToArray();
                var items = month == "all" ? filtered.Skip(start).Take(100) : filtered;
                return PaymentServer.Json(new TransferListInfo(items.Select(r => new TransferSummaryInfo(r.TransferId, r.TransactionAt, r.Name,
                    r.FromPaymentMethodId, r.ToPaymentMethodId, r.Amount, r.Memo)).ToArray(), month == "all" && filtered.Length > start + 100 ? (start + 100).ToString() : null));
            }
            var body = request.Method == HttpMethod.Delete
                ? WriteRequestCapture.Read(request, replay: true)
                : await WriteRequestCapture.ReadReplayBodyAsync(request, token);
            Writes.Add((request.Method, body));
            if (WriteError is { } status)
            {
                if (status == HttpStatusCode.NotFound && MalformedNotFound)
                    return NotFoundProblem(malformed: true);
                if (status == HttpStatusCode.UnprocessableEntity) return WriteRequestCapture.RequestConflict();
                if (status == HttpStatusCode.BadRequest && WriteErrorCode == "master_changed")
                    return new(status) { Content = new StringContent("""{"type":"https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#master_changed","title":"マスタ変更","status":400,"detail":"支払方法を確認してください。","field":"toPaymentMethodId"}""", System.Text.Encoding.UTF8, "application/problem+json") };
                if (status == HttpStatusCode.BadRequest) return new HttpResponseMessage(HttpStatusCode.BadRequest)
                {
                    Content = new StringContent("""{"type":"https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#invalid_input","title":"入力不正","status":400,"detail":"確認してください。"}""", System.Text.Encoding.UTF8, "application/problem+json")
                };
                var code = WriteErrorCode ?? (status == HttpStatusCode.Conflict ? "revision_conflict" : status == HttpStatusCode.Forbidden ? "forbidden" : status == HttpStatusCode.NotFound ? "not_found" : "invalid_input");
                return Fault(status, code);
            }
            using var json = JsonDocument.Parse(body); var value = json.RootElement;
            if (id is Guid existing && Rows.TryGetValue(existing, out var stored) && value.GetProperty("revision").GetGuid() != stored.Revision)
                return Fault(HttpStatusCode.Conflict, "revision_conflict");
            if (request.Method == HttpMethod.Delete) { Rows.Remove(id!.Value); return new(HttpStatusCode.NoContent); }
            if (request.Method == HttpMethod.Post)
            {
                var requestId = value.GetProperty("requestId").GetGuid();
                if (!created.TryGetValue(requestId, out var result)) { result = Guid.CreateVersion7(); created[requestId] = result; Rows[result] = Read(result, Guid.NewGuid(), value); }
                if (LoseResponse) { LoseResponse = false; throw new HttpRequestException("synthetic response lost"); }
                var response = new HttpResponseMessage(HttpStatusCode.Created); response.Headers.Location = new Uri(path + "/" + result.ToString("D"), UriKind.Relative); return response;
            }
            Rows[id!.Value] = Read(id.Value, Guid.NewGuid(), value);
            if (LoseResponse)
            {
                LoseResponse = false;
                throw new HttpRequestException("synthetic response lost");
            }
            return new(HttpStatusCode.NoContent);
        }
        internal TransferInfo Add(string name = "ATM", int amount = 100)
        {
            var id = Guid.CreateVersion7(); var row = new TransferInfo(id, DateTime.SpecifyKind(DateTime.Today.AddHours(12), DateTimeKind.Unspecified), name, masters.ActiveId, masters.OtherActiveId, amount, null, Guid.NewGuid()); Rows[id] = row; return row;
        }
        private static TransferInfo Read(Guid id, Guid revision, JsonElement row) => new(id, DateTime.SpecifyKind(DateTime.Parse(row.GetProperty("transactionAt").GetString()!, System.Globalization.CultureInfo.InvariantCulture), DateTimeKind.Unspecified), row.GetProperty("name").GetString()!, row.GetProperty("fromPaymentMethodId").GetGuid(), row.GetProperty("toPaymentMethodId").GetGuid(), row.GetProperty("amount").GetInt32(), row.GetProperty("memo").ValueKind == JsonValueKind.Null ? null : row.GetProperty("memo").GetString(), revision);
        private static HttpResponseMessage Fault(HttpStatusCode status, string code) =>
            status == HttpStatusCode.NotFound && code == "not_found" ? NotFoundProblem() :
            status == HttpStatusCode.Forbidden && code == "forbidden" ? ForbiddenProblem() :
            status == HttpStatusCode.Conflict && code == "revision_conflict" ? RevisionProblem() :
            PaymentServer.Json(new { code, message = (string?)null, field = (string?)null, latest = (object?)null, permissions = (object?)null }, status);
    }
}
