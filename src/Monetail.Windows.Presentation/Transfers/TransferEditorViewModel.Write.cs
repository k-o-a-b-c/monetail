using Monetail.Windows.Authentication;
using System.Net;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transfers;
using Monetail.Windows.Client.Transport;

namespace Monetail.Windows.Presentation.Transfers;

public sealed record TransferWriteCompletion(TransferWriteRequest Request, TransferSnapshot? Snapshot, Guid? SavedId);
public readonly record struct TransferWriteResult(TransferWriteCompletion? Completion = null, string? Field = null, bool OfferLatest = false);

public sealed partial class TransferEditorViewModel
{
    public async Task<TransferWriteResult> SendPendingAsync()
    {
        if (PendingRequest is not { } request || Context is not { } context || IsSending || request.LedgerId != context.LedgerId || IsUnknown && !CanRetryPendingWrite)
            return default;
        var api = context.Api;
        bool Current() => ReferenceEquals(Context, context) && ReferenceEquals(context.Api, api) && ReferenceEquals(PendingRequest, request);
        StartSending();
        Guid? savedId = request.TransferId;
        try
        {
            if (request.Operation == TransferWriteOperation.Create)
                savedId = (await api.CreateTransferAsync(context.LedgerId, request, context.WindowToken)).TransferId;
            else if (request.Operation == TransferWriteOperation.Update)
                await api.UpdateTransferAsync(context.LedgerId, request, context.WindowToken);
            else
                await api.DeleteTransferAsync(context.LedgerId, request, context.WindowToken);
        }
        catch (Exception error) when (error is AuthenticationRejectedException or AuthenticationContextChangedException)
        {
            if (Current())
            {
                SetUncertainResult(IsUnknown || error is AuthenticationContextChangedException);
                AuthenticationRequired?.Invoke();
            }
            return default;
        }
        catch (TransferRequestException error)
        {
            return Current() ? RejectWrite(request, error) : default;
        }
        catch (Exception error) when (error is TransferWriteUncertainException or ApiConnectionException or HttpRequestException or IOException or OperationCanceledException)
        {
            if (Current() && Permissions is { CurrentRole: null })
                ClearPendingWrite();
            else if (Current())
            {
                SetUncertainResult(true);
                ShowNotice("保存結果を確認できませんでした。同じ要求で再試行してください。");
            }
            return default;
        }
        finally
        {
            FinishSending();
        }
        if (!Current())
            return default;
        var completion = new TransferWriteCompletion(request, PendingSnapshot, savedId);
        ClearPendingWrite();
        return new(completion);
    }

    private TransferWriteResult RejectWrite(TransferWriteRequest request, TransferRequestException error)
    {
        var wasUnknown = IsUnknown;
        if (error.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
        {
            if (!wasUnknown)
                ClearPendingWrite();
            if (Permissions is null)
            {
                if (error.StatusCode == HttpStatusCode.NotFound)
                    Editor.EnterReadOnly(TransferReadOnlyReason.NotFound);
                ShowNotice("家計簿への参加状態と権限を確認できませんでした。");
                return default;
            }
            if (Permissions is { CurrentRole: null })
            {
                ClearPendingWrite();
                return default;
            }
            if (wasUnknown && !CanReplayUnknown)
            {
                ClearPendingWrite();
                Editor.EnterReadOnly(TransferReadOnlyReason.Forbidden);
                ShowNotice("保存結果を確認できませんでした。現在の権限では再試行できません");
            }
            else if (error.StatusCode == HttpStatusCode.NotFound)
            {
                ClearPendingWrite();
                Editor.EnterReadOnly(TransferReadOnlyReason.NotFound);
                ShowNotice("振替が削除されたか、アクセスできなくなりました。");
            }
            else if (wasUnknown)
            {
                ShowNotice("再試行は拒否されました。元の要求を保持しています。");
            }
            else if (!StopIfPermissionLost(CurrentMethods))
            {
                Editor.EnterReadOnly(TransferReadOnlyReason.Forbidden);
                ShowNotice("この操作を行う権限がありません。");
            }
            return default;
        }

        if (error.StatusCode == HttpStatusCode.Conflict)
        {
            ClearPendingWrite();
            if (request.Operation is TransferWriteOperation.Update or TransferWriteOperation.Delete &&
                error.Code == "revision_conflict" && error.LatestTransfer is { } latest)
            {
                Editor.RegisterConflict(latest);
                ShowNotice(wasUnknown
                    ? "保存結果を確認できませんでした。入力を保持しました。編集を再開するには最新情報を読み込んでください。"
                    : "他の端末で更新されています。入力を保持して読み取り専用にしました。編集を再開するには最新情報を読み込んでください。",
                    TransferNoticeLevel.Warning);
                return new(OfferLatest: true);
            }
            StopWriting();
            ShowNotice("要求を確認できません。入力を保持して書込を停止しました。");
            return default;
        }

        if (!wasUnknown)
            ClearPendingWrite();
        var message = error.StatusCode switch
        {
            HttpStatusCode.TooManyRequests => "操作回数の上限に達しました。",
            HttpStatusCode.ServiceUnavailable => "保存先を利用できません。",
            _ => "入力内容を確認してください。"
        };
        ShowNotice(wasUnknown ? message + " 保存結果は未確認です。元の要求を保持しています。" : message);
        return new(Field: error.Field);
    }
}
