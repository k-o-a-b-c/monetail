using Monetail.Windows.Authentication;
using System.Net;
using Monetail.Windows.Client.Ledgers;

namespace Monetail.Windows.Client.Transport;

public enum ReceiptWriteFailureKind { Connection, Timeout, InvalidResponse }
/// <summary>保存済み/未保存のどちらとも断定できない。同じ要求を保持して利用者の再試行を待つ。</summary>
public sealed class ReceiptWriteUncertainException(ReceiptWriteFailureKind kind) : Exception("保存結果を確認できませんでした。")
{
    public ReceiptWriteFailureKind Kind { get; } = kind;
}

public sealed partial class MonetailApiClient
{
    public Task CreateReceiptAsync(Guid ledgerId, ReceiptWriteRequest request, CancellationToken token = default) =>
        WriteReceiptAsync(ledgerId, request, ReceiptWriteOperation.Create, token);

    public Task UpdateReceiptAsync(Guid ledgerId, ReceiptWriteRequest request, CancellationToken token = default) =>
        WriteReceiptAsync(ledgerId, request, ReceiptWriteOperation.Update, token);

    public Task DeleteReceiptAsync(Guid ledgerId, ReceiptWriteRequest request, CancellationToken token = default) =>
        WriteReceiptAsync(ledgerId, request, ReceiptWriteOperation.Delete, token);

    private Task WriteReceiptAsync(Guid ledgerId, ReceiptWriteRequest request, ReceiptWriteOperation operation, CancellationToken token)
    {
        request.CheckTarget(ledgerId, operation);
        return Session.ExecuteAuthenticatedAsync((access, cancellation) => SendReceiptWriteAsync(access, request, cancellation), token);
    }

    private async Task<bool> SendReceiptWriteAsync(string access, ReceiptWriteRequest request, CancellationToken token)
    {
        var method = request.Operation switch { ReceiptWriteOperation.Create => HttpMethod.Post, ReceiptWriteOperation.Update => HttpMethod.Put, _ => HttpMethod.Delete };
        var path = $"{ReceiptPath(request.LedgerId)}/receipts" + (request.ReceiptId is Guid id ? $"/{id:D}" : "");
        if (request.Operation == ReceiptWriteOperation.Delete) path += $"?revision={request.Revision:D}";
        try
        {
            return await SendResponseAsync(method, path, access, token, async (content, ct) =>
            {
                await using var stream = await content.ReadAsStreamAsync(ct);
                if (await stream.ReadAsync(new byte[1], ct) != 0) throw new ApiConnectionException();
                return true;
            }, request.Content(), idempotencyKey: request.RequestId,
                successStatus: request.Operation == ReceiptWriteOperation.Create ? HttpStatusCode.Created : HttpStatusCode.NoContent,
                readFailure: (response, ct) => ReadReceiptWriteFailureAsync(response, method, request, ct),
                connectionFailure: error => new ReceiptWriteUncertainException(error is OperationCanceledException ? ReceiptWriteFailureKind.Timeout : ReceiptWriteFailureKind.Connection));
        }
        catch (ApiConnectionException) { throw new ReceiptWriteUncertainException(ReceiptWriteFailureKind.InvalidResponse); }
    }
    private static async Task<Exception> ReadReceiptWriteFailureAsync(HttpResponseMessage response, HttpMethod method, ReceiptWriteRequest request, CancellationToken token)
    {
        if (response.StatusCode == HttpStatusCode.Conflict)
        {
            var id = RequireRecordRevision(response, method, request.ReceiptId);
            try
            {
                var revision = await ReadStreamedRevisionAsync<RecordRevisionProblem<ReceiptInfo>>(response.Content, ReceiptJson.RevisionOptions, token);
                return new ReceiptRequestException(response.StatusCode, "revision_conflict", null, latestReceipt: ValidateReceipt(revision.ReadLatest(), id));
            }
            catch (Exception error) when (error is InvalidOperationException or System.Text.Json.JsonException)
            {
                // JSON文字列の遅延デコードで判明する不正Unicodeも応答異常とする。
                throw new ApiConnectionException();
            }
        }
        var bytes = await ReadBoundedAsync(response.Content, token);
        if (ReadBusinessProblem(response.StatusCode, bytes, response.Content.Headers, method, acceptsMasterField: method == HttpMethod.Put ? request.HasMasterField : null) is { } problem)
            return new ReceiptRequestException(response.StatusCode, problem.Code, problem.Field);
        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Forbidden or HttpStatusCode.NotFound or HttpStatusCode.TooManyRequests)
            return ReadReceiptFailure(response.StatusCode, bytes);
        throw new ApiConnectionException();
    }
}
