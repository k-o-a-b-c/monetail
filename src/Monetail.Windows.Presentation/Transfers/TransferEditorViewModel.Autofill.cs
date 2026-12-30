using System.Net;
using Monetail.Domain.Text;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transfers;
using Monetail.Windows.Client.Transport;

namespace Monetail.Windows.Presentation.Transfers;

public sealed partial class TransferEditorViewModel
{
    private string? confirmedName;
    private bool nameEdited, autofillFailed;
    private (string Name, Guid? From, PeoplePermissions Permissions)? autofillScope;
    private CancellationTokenSource? autofillRead;
    private Task<bool>? pendingAutofill;
    public event Action? AutofillChanged;

    public void EditTransferName(string raw)
    {
        if (IsFrozen || Editor.Draft.Name == raw)
            return;
        Editor.Draft.Name = raw;
        nameEdited = true;
        CancelAutofill();
    }

    private void CancelAutofill()
    {
        var read = autofillRead;
        autofillRead = null;
        pendingAutofill = null;
        read?.Cancel();
        if (read is not null)
            autofillScope = null;
    }

    // 確定・保存は同じ条件の読み取りを共有する。手動元の変更は確定名に限る。
    public Task<bool> ConfirmAutofillAsync(bool confirmName, bool explicitRetry = false)
    {
        if (IsFrozen || Context is not { } context || Permissions is not { CurrentRole: not null } permissions)
            return Task.FromResult(false);
        if (!SavedText.TryNormalize(Editor.Draft.Name, required: true, out var name))
            return Task.FromResult(false);
        if (confirmName)
        {
            Editor.Draft.Name = name!;
            confirmedName = name;
            nameEdited = false;
        }
        if (Editor.IsExisting || nameEdited || confirmedName != name)
            return Task.FromResult(true);
        var key = (name!, Editor.Draft.From.Source == TransferSelectionSource.Manual ? Editor.Draft.From.PaymentMethodId : null, permissions);
        if (autofillScope == key)
        {
            if (pendingAutofill is not null)
                return pendingAutofill;
            if (!autofillFailed || !explicitRetry)
                return Task.FromResult(true);
        }
        CancelAutofill();
        if (Editor.Draft.TransactionDate is null || Editor.Draft.UnresolvedDateText is not null)
            return Task.FromResult(true);
        var request = Editor.BeginAutofill();
        if (request is null)
            return Task.FromResult(true);
        autofillScope = key;
        autofillFailed = false;
        SuggestionError = "";
        var read = CancellationTokenSource.CreateLinkedTokenSource(context.WindowToken);
        autofillRead = read;
        var task = ReadAsync();
        // 表示反映から再入場しても同じ要求を待てるよう、通知より先に登録する。
        if (ReferenceEquals(autofillRead, read))
            pendingAutofill = task;
        AutofillChanged?.Invoke();
        return task;

        async Task<bool> ReadAsync()
        {
            var api = context.Api;
            var applied = false;
            bool Current() => ReferenceEquals(autofillRead, read) && !read.IsCancellationRequested &&
                ReferenceEquals(Context, context) && ReferenceEquals(context.Api, api);
            try
            {
                // QuerySubmittedやフォーカス通知を抜けてから、即時401などの画面遷移を扱う。
                await Task.Yield();
                if (!Current() || IsFrozen || Permissions != permissions)
                    return false;
                var result = await autofill(new(request.Name, request.FromPaymentMethodId), read.Token);
                if (!Current() || IsFrozen || Permissions != permissions)
                    return false;
                if (TryApplyAutofill(request, result))
                {
                    applied = true;
                    SuggestionError = "";
                    AutofillChanged?.Invoke();
                }
                return true;
            }
            catch (OperationCanceledException) when (read.IsCancellationRequested)
            {
                return false;
            }
            catch (TransferRequestException error) when (error.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
            {
                if (Current())
                {
                    autofillFailed = true;
                    RequireAutofillPermissionRecovery();
                    await RequestAsync(TransferEditorAction.RetryMasters);
                }
                return false;
            }
            catch (Exception error) when (error is AuthenticationRejectedException or AuthenticationContextChangedException)
            {
                if (Current())
                    RequireAuthentication();
                return false;
            }
            catch (Exception error) when (error is TransferRequestException or ApiConnectionException or HttpRequestException or IOException or OperationCanceledException)
            {
                if (!Current() || IsFrozen || Permissions != permissions)
                    return false;
                autofillFailed = true;
                SuggestionError = error is ApiConnectionException { SizeFailure: ResponseSizeFailure.FixedResponse }
                    ? "取得データ量が上限を超えています。"
                    : "支払方法を補完できませんでした。手動で選択できます。";
                // 補完の通常失敗だけで、有効な手入力による明示保存を止めない。
                return true;
            }
            finally
            {
                if (ReferenceEquals(autofillRead, read))
                {
                    autofillRead = null;
                    pendingAutofill = null;
                    // 確認ダイアログ・未確定日付などで捨てた応答は、成功済み条件ではない。
                    if (!applied && !autofillFailed)
                        autofillScope = null;
                }
                read.Dispose();
            }
        }
    }
}
