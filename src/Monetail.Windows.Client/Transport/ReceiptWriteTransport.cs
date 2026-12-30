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
    public async Task<Guid> CreateReceiptAsync(Guid ledgerId, ReceiptWriteRequest request, CancellationToken token = default) =>
        (await WriteReceiptAsync(ledgerId, request, ReceiptWriteOperation.Create, token))!.Value;

    public Task UpdateReceiptAsync(Guid ledgerId, ReceiptWriteRequest request, CancellationToken token = default) =>
        WriteReceiptAsync(ledgerId, request, ReceiptWriteOperation.Update, token);

    public Task DeleteReceiptAsync(Guid ledgerId, ReceiptWriteRequest request, CancellationToken token = default) =>
        WriteReceiptAsync(ledgerId, request, ReceiptWriteOperation.Delete, token);

    public Task<Guid?> WriteReceiptAsync(ReceiptWriteRequest request, CancellationToken token, Action<HttpStatusCode> onDenial)
    {
        if (request.Body is { } body)
            CheckRequestSize(body, static () => new ReceiptRequestException(HttpStatusCode.RequestEntityTooLarge, null, null));
        return ExecuteMasterAsync(request.LedgerId, (access, ct) => SendReceiptWriteAsync(access, request, ct),
            null, token, write: true, onDenial: onDenial);
    }

    private Task<Guid?> WriteReceiptAsync(Guid ledgerId, ReceiptWriteRequest request, ReceiptWriteOperation operation, CancellationToken token)
    {
        request.CheckTarget(ledgerId, operation);
        if (request.Body is { } body)
            CheckRequestSize(body, static () => new ReceiptRequestException(HttpStatusCode.RequestEntityTooLarge, null, null));
        return Session.ExecuteAuthenticatedAsync((access, cancellation) => SendReceiptWriteAsync(access, request, cancellation), token);
    }

    private async Task<Guid?> SendReceiptWriteAsync(string access, ReceiptWriteRequest request, CancellationToken token)
    {
        var method = request.Operation switch { ReceiptWriteOperation.Create => HttpMethod.Post, ReceiptWriteOperation.Update => HttpMethod.Put, _ => HttpMethod.Delete };
        var path = $"{ReceiptPath(request.LedgerId)}/receipts" + (request.ReceiptId is Guid id ? $"/{id:D}" : "");
        if (request.Operation == ReceiptWriteOperation.Delete) path += $"?revision={request.Revision:D}";
        try
        {
            Guid? createdId = null;
            await SendResponseAsync(method, path, access, token, ReadEmptyBusinessResponseAsync,
                request.Body, idempotencyKey: request.RequestId,
                successStatus: request.Operation == ReceiptWriteOperation.Create ? HttpStatusCode.Created : HttpStatusCode.NoContent,
                readFailure: (response, ct) => ReadReceiptWriteFailureAsync(response, method, request, ct),
                connectionFailure: error => new ReceiptWriteUncertainException(error is OperationCanceledException ? ReceiptWriteFailureKind.Timeout : ReceiptWriteFailureKind.Connection),
                validateSuccess: response =>
                {
                    if (request.Operation == ReceiptWriteOperation.Create)
                        createdId = ReadCreatedRecordId(response, request.LedgerId, "receipts");
                });
            return createdId;
        }
        catch (ApiConnectionException) { throw new ReceiptWriteUncertainException(ReceiptWriteFailureKind.InvalidResponse); }
    }
    private static async Task<Exception> ReadReceiptWriteFailureAsync(HttpResponseMessage response, HttpMethod method, ReceiptWriteRequest request, CancellationToken token)
    {
        var bytes = await ReadBusinessResponseAsync(response.Content, token);
        if (ReadBusinessProblem(response.StatusCode, bytes, response.Content.Headers, method,
            acceptsForbidden: true, acceptsRevisionConflict: method == HttpMethod.Put || method == HttpMethod.Delete,
            acceptsMasterField: method == HttpMethod.Put ? request.HasMasterField : null) is { } problem)
            return new ReceiptRequestException(response.StatusCode, problem.Code, problem.Field);
        if (method != HttpMethod.Delete && IsRequestBoundary(response.StatusCode))
            return new ReceiptRequestException(response.StatusCode, null, null);
        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
            return ReadReceiptFailure(response.StatusCode, bytes);
        throw new ApiConnectionException();
    }
}
