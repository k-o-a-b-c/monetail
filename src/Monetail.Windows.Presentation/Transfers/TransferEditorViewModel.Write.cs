using Monetail.Windows.Authentication;
using System.Net;
using Monetail.Windows.Presentation.Records;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transfers;
using Monetail.Windows.Client.Transport;

namespace Monetail.Windows.Presentation.Transfers;

public sealed record TransferWriteCompletion(TransferWriteRequest Request, TransferSnapshot? Snapshot, Guid? SavedId)
{
    public IEnumerable<Guid> AffectedEstimates(TransferEditorState original, DateOnly target)
    {
        if (Request.Operation != TransferWriteOperation.Create && original.SavedTransactionDate <= target &&
            original.SavedFromPaymentMethodId is Guid from && original.SavedToPaymentMethodId is Guid to)
        {
            yield return from;
            yield return to;
        }
        if (Snapshot is not null && DateOnly.FromDateTime(Snapshot.TransactionAt) <= target)
        {
            yield return Snapshot.FromPaymentMethodId;
            yield return Snapshot.ToPaymentMethodId;
        }
    }
}
public readonly record struct TransferWriteResult(TransferWriteCompletion? Completion = null, string? Field = null, bool RefreshMasters = false);

public sealed partial class TransferEditorViewModel
{
    public async Task<TransferWriteResult> SendPendingAsync()
    {
        if (PendingRequest is not { } request || Context is not { } context || IsSending ||
            request.LedgerId != context.LedgerId || Editor.ReadOnlyReason == TransferReadOnlyReason.NotFound ||
            IsUnknown && !CanRetryPendingWrite)
            return default;
        var api = context.Api;
        bool Current() => ReferenceEquals(Context, context) && ReferenceEquals(context.Api, api) && ReferenceEquals(PendingRequest, request);
        StartSending();
        Guid? savedId;
        try
        {
            savedId = await api.WriteTransferAsync(request, context.WindowToken, () =>
            {
                if (Current())
                    Editor.EnterReadOnly(TransferReadOnlyReason.NotFound);
            }) ?? request.TransferId;
        }
        catch (Exception error) when (error is AuthenticationRejectedException or AuthenticationContextChangedException)
        {
            if (Current())
            {
                if (error is AuthenticationContextChangedException && Editor.ReadOnlyReason != TransferReadOnlyReason.NotFound)
                    SetUncertainResult(true);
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
            if (!wasUnknown && error.StatusCode == HttpStatusCode.Forbidden)
                ClearPendingWrite();
            if (Permissions is null)
            {
                ShowNotice("家計簿への参加状態と権限を確認できませんでした。");
                return default;
            }
            if (Permissions is { CurrentRole: null })
            {
                ClearPendingWrite();
                return default;
            }
            if (error.StatusCode == HttpStatusCode.NotFound)
                FinishMissingTransfer();
            else if (wasUnknown && !CanReplayUnknown)
            {
                ClearPendingWrite();
                Editor.EnterReadOnly(TransferReadOnlyReason.Forbidden);
                ShowNotice("保存結果を確認できませんでした。現在の権限では再試行できません");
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

        if (error.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity)
        {
            ClearPendingWrite();
            if (request.Operation is TransferWriteOperation.Update or TransferWriteOperation.Delete &&
                error.Code == "revision_conflict")
            {
                Editor.RegisterConflict();
                ShowConflictNotice(wasUnknown);
                return default;
            }
            StopWriting();
            ShowNotice("要求を確認できません。入力を保持して書込を停止しました。");
            return default;
        }

        if (request.Operation != TransferWriteOperation.Delete && error.StatusCode == HttpStatusCode.RequestEntityTooLarge)
            capacity.Reject(request.BodyByteCount);
        if (!wasUnknown)
            ClearPendingWrite();
        if (error.Code == "master_changed")
        {
            NeedsChangedMasterRecovery = true;
            recovery.State = RecordEditorRecovery.Phase.Failed;
            ShowNotice("参照している支払方法または人物が変更されました。入力を保持してマスタを再取得します。", TransferNoticeLevel.Warning);
            return new(Field: error.Field, RefreshMasters: true);
        }
        var message = error.StatusCode switch
        {
            HttpStatusCode.RequestEntityTooLarge => wasUnknown ? "送信データ量が上限を超えています。" : WriteCapacity.Reduce,
            HttpStatusCode.UnsupportedMediaType => WriteCapacity.Format,
            HttpStatusCode.TooManyRequests => "操作回数の上限に達しました。",
            HttpStatusCode.ServiceUnavailable => "保存先を利用できません。",
            _ => "入力内容を確認してください。"
        };
        ShowNotice(wasUnknown ? message + " 保存結果は未確認です。元の要求を保持しています。" : message);
        return new(Field: error.Field);
    }

    private void FinishMissingTransfer()
    {
        if (PendingRequest is null)
            return;
        var wasUnknown = IsUnknown;
        ClearPendingWrite();
        const string unavailable = "振替が削除されたか、アクセスできなくなりました。";
        ShowNotice(wasUnknown ? "保存結果を確認できませんでした。" + unavailable : unavailable);
    }
}
