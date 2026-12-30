using System.Net;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Records;

namespace Monetail.Windows.Presentation.Receipts;

public sealed partial class ReceiptEditorViewModel
{
    private CancellationTokenSource? conflictReload;
    public bool IsReloadingConflict => conflictReload is not null;

    // 明示操作で通常の編集初期化が完了したときだけ新しいVMを返す。
    public async Task<ReceiptEditorViewModel?> ReloadConflictAsync()
    {
        if (!CanLoadLatest || Context is not { } context || Editor.ReceiptId is not Guid id)
            return null;
        var api = context.Api;
        using var read = CancellationTokenSource.CreateLinkedTokenSource(context.WindowToken);
        conflictReload = read;
        bool Current() => ReferenceEquals(conflictReload, read) && !read.IsCancellationRequested &&
            ReferenceEquals(Context, context) && ReferenceEquals(context.Api, api);
        Refresh();
        try
        {
            var latest = await OpenAsync(context, id, read.Token, status =>
            {
                if (Current())
                    deniedStatus = status;
            });
            if (!Current() || permissionLost || latest.permissionLost || Permissions?.CurrentRole is null)
            {
                if (Current() && (permissionLost || latest.permissionLost))
                {
                    permissionLost = true;
                    ShowNotice("編集権限がなくなったため、保存できません");
                }
                latest.Discard();
                return null;
            }
            return latest;
        }
        catch (Exception error) when (error is AuthenticationRejectedException or AuthenticationContextChangedException)
        {
            if (Current())
                AuthenticationRequired?.Invoke();
        }
        catch (Exception error) when (error is ReceiptRequestException or LedgerRequestException or CategoryRequestException or
            PeopleRequestException or PaymentMethodRequestException or TaxRateRequestException or ApiConnectionException or
            ReceiptInputException or HttpRequestException or IOException or OperationCanceledException)
        {
            if (Current())
            {
                if (deniedStatus is not null && Permissions is null)
                    recovery.State = RecordEditorRecovery.Phase.Failed;
                else if (deniedStatus is not null)
                    ResolveDenial(fromConflictReload: true);
                else if (error is PeopleRequestException { StatusCode: HttpStatusCode.NotFound } or
                    PaymentMethodRequestException { StatusCode: HttpStatusCode.NotFound } or CategoryRequestException { StatusCode: HttpStatusCode.NotFound } &&
                    Permissions?.CurrentRole is not null)
                {
                    deniedStatus = HttpStatusCode.NotFound;
                    ResolveDenial(fromConflictReload: true);
                }
                else if (error is ApiConnectionException { SizeFailure: ResponseSizeFailure.FixedResponse })
                    ShowNotice("取得データ量が上限を超えています。入力を保持しています。");
                else
                    ShowNotice("レシートまたはマスタ情報を再読込できませんでした。入力を保持しています。再試行してください。");
            }
        }
        finally
        {
            if (ReferenceEquals(conflictReload, read))
            {
                conflictReload = null;
                Refresh();
            }
        }
        return null;
    }

    private void CancelConflictReload()
    {
        var previous = conflictReload;
        conflictReload = null;
        previous?.Cancel();
    }
}
