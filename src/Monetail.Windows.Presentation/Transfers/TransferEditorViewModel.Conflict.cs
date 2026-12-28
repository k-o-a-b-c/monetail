using System.Net;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transfers;
using Monetail.Windows.Client.Transport;

namespace Monetail.Windows.Presentation.Transfers;

public enum TransferConflictReloadResult { Unchanged, Reloaded, Missing }

public sealed partial class TransferEditorViewModel
{
    private CancellationTokenSource? conflictReload;
    public bool IsReloadingConflict => conflictReload is not null;
    public bool ConflictTargetMissing { get; private set; }

    private void ShowConflictNotice(bool wasUnknown) =>
        ShowNotice(wasUnknown
            ? "前回の保存結果を確認できませんでした。対象はすでに更新されています。編集を再開するには入力を破棄して再読込してください。"
            : "他の操作で更新されています。入力を保持しています。編集を再開するには入力を破棄して再読込してください。",
            TransferNoticeLevel.Warning);

    // ボタンの明示操作だけで詳細GETを行い、通常編集の準備完了まで元入力を保持する。
    public async Task<TransferConflictReloadResult> ReloadConflictAsync()
    {
        if (!CanLoadLatest || Context is not { } context || Editor.TransferId is not Guid id)
            return TransferConflictReloadResult.Unchanged;
        var api = context.Api;
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(context.WindowToken);
        conflictReload = pending;
        bool Current() => ReferenceEquals(conflictReload, pending) && !pending.IsCancellationRequested &&
            ReferenceEquals(Context, context) && ReferenceEquals(context.Api, api);
        Refresh();
        try
        {
            var saved = await api.ReloadTransferAsync(context.LedgerId, id, pending.Token);
            if (!Current())
                return TransferConflictReloadResult.Unchanged;
            var (currentPeople, currentMethods) = await LoadEditorMastersAsync(api, context.LedgerId, saved, pending.Token);
            if (!Current() || Editor.ReadOnlyReason != TransferReadOnlyReason.Conflict)
                return TransferConflictReloadResult.Unchanged;
            if (Permissions?.CurrentRole is null)
            {
                ShowNotice("家計簿への参加状態と権限を確認できませんでした。");
                return TransferConflictReloadResult.Unchanged;
            }
            if (!TransferEditorRules.CanEdit(Permissions, currentMethods, saved.FromPaymentMethodId, saved.ToPaymentMethodId))
            {
                StopForPermissionLoss();
                UpdateMasters(currentPeople, currentMethods);
                return TransferConflictReloadResult.Unchanged;
            }
            capacity.Reset();
            Editor.ReloadAfterConflict(saved);
            UpdateMasters(currentPeople, currentMethods);
            NoticeOpen = Editor.IsReadOnly;
            return TransferConflictReloadResult.Reloaded;
        }
        catch (TransferRequestException error) when (error is { StatusCode: HttpStatusCode.NotFound, Code: "not_found" })
        {
            // Clientの既存の権限再照合まで成功した場合に限り、詳細対象の不在を確定する。
            if (!Current() || Permissions?.CurrentRole is null)
                return TransferConflictReloadResult.Unchanged;
            Editor.EnterReadOnly(TransferReadOnlyReason.NotFound);
            ConflictTargetMissing = true;
            return TransferConflictReloadResult.Missing;
        }
        catch (Exception error) when (error is AuthenticationRejectedException or AuthenticationContextChangedException)
        {
            if (Current())
                AuthenticationRequired?.Invoke();
            return TransferConflictReloadResult.Unchanged;
        }
        catch (Exception error) when (IsReloadFailure(error))
        {
            if (Current())
                ShowNotice(error is ApiConnectionException { SizeFailure: ResponseSizeFailure.FixedResponse }
                    ? "取得データ量が上限を超えています。入力を保持しています。"
                    : "振替またはマスタ情報を再読込できませんでした。入力を保持しています。再試行してください。");
            return TransferConflictReloadResult.Unchanged;
        }
        finally
        {
            if (ReferenceEquals(conflictReload, pending))
            {
                conflictReload = null;
                Refresh();
            }
        }
    }

    private static bool IsReloadFailure(Exception error) => error is ApiConnectionException or LedgerRequestException or TransferRequestException or
        PeopleRequestException or PaymentMethodRequestException or TransferInputException or HttpRequestException or IOException or OperationCanceledException;

    private void CancelConflictReload()
    {
        var pending = conflictReload;
        conflictReload = null;
        pending?.Cancel();
    }
}
