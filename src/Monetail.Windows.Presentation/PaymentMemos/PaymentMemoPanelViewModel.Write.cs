using System.Net;
using Monetail.Domain.Ledgers;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;

namespace Monetail.Windows.Presentation.PaymentMemos;

public sealed partial class PaymentMemoPanelViewModel
{
    private readonly WriteCapacity capacity = new();
    private PaymentMemoWriteRequest? pending, sending;
    private bool unknown;
    private HttpStatusCode? denial;
    public bool HasUnknownWrite => pending is not null && unknown;
    private bool ReplayRole => Permissions?.CurrentRole is LedgerRole.Admin or LedgerRole.Editor;
    public bool CanRetryWrite => Active && !IsBusy && !ended && pending is not null && denial is null && MasterError is null &&
        !LoadingMasters && capacity.Allows(pending.BodyByteCount) && (HasUnknownWrite ? ReplayRole : Rows.Where(r => r.IsDirty).All(r => r.CanWrite));
    private PaymentMemoWriteRequest Prepare() => PaymentMemoWriteRequest.Create(Ledger, Rows.Where(r => r.IsDirty).Select(r => r.ToWrite()).ToArray());
    public Task SaveAsync()
    {
        if (!CanSave) return Task.CompletedTask;
        pending = Prepare();
        return SendAsync();
    }
    public Task RetryWriteAsync() => CanRetryWrite ? SendAsync() : Task.CompletedTask;

    private async Task SendAsync()
    {
        var request = pending!;
        var api = Api;
        bool Current() => !released && ReferenceEquals(api, Api) && ReferenceEquals(pending, request);
        sending = request;
        Message = null;
        Notify();
        try
        {
            var result = await api.WritePaymentMemosAsync(request, Context.WindowToken, status => { if (Current()) denial = status; });
            if (!Current()) return;
            CancelRead(ref memoRead);
            stagedMemos = null;
            ClearPending();
            sending = null;
            // PATCH成功は確定済み。後続のマスタ照合が失敗しても変更を二重保存しない。
            AcceptMemos(result);
            if (!MemosMatch(result))
            {
                stagedMemos = result;
                memoState = State.Loading;
                if (expanded && Active)
                {
                    if (!await LoadMastersAsync(true) && !released) memoState = State.Failed;
                }
                else memoState = State.Idle;
            }
        }
        catch (Exception e) when (IsAuth(e))
        {
            if (Current())
            {
                if (denial is null && e is AuthenticationContextChangedException) unknown = true;
                Login();
            }
        }
        catch (PaymentMemoRequestException e) when (Current())
        {
            if (e.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
            {
                denial = e.StatusCode;
                if (Permissions is { CurrentRole: null }) EndMembership();
                else if (Permissions is null) MasterError = "家計簿の参加状態を確認できませんでした。";
                else
                {
                    if (ReplayRole && expanded && Active) await LoadMastersAsync(true);
                    if (MasterError is null && Active && (expanded || !ReplayRole)) ResolveDenial();
                }
            }
            else Reject(e);
        }
        catch (Exception e) when (e is PaymentMemoWriteUncertainException || Expected(e))
        {
            if (Current())
            {
                unknown = true;
                Message = "保存結果を確認できませんでした。同じ要求で再試行してください。";
            }
        }
        finally
        {
            if (ReferenceEquals(sending, request)) sending = null;
            if (!released) Rebuild();
        }
    }
    private void ResolveDenial()
    {
        if (denial is not { } status || Permissions is null) return;
        if (Permissions.CurrentRole is null)
        {
            EndMembership();
            return;
        }
        denial = null;
        if (HasUnknownWrite && status == HttpStatusCode.Forbidden)
        {
            if (ReplayRole) Message = "再試行は拒否されました。保存結果は未確認です。元の要求を保持しています。";
            else
            {
                ClearPending();
                ended = true;
                Message = "保存結果を確認できませんでした。現在の権限では再試行できません。";
            }
        }
        else
        {
            bool wasUnknown = HasUnknownWrite;
            ClearPending();
            Message = (wasUnknown ? "前回の保存結果は未確認です。" : "") + "保存できなかった変更を保持しています。対象と権限を確認してください。";
        }
        Rebuild();
    }
    private void Reject(PaymentMemoRequestException error)
    {
        var previous = unknown;
        if (error.StatusCode == HttpStatusCode.RequestEntityTooLarge) capacity.Reject(pending!.BodyByteCount);
        if (!unknown || error.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity) ClearPending();
        Message = error.StatusCode switch
        {
            HttpStatusCode.Conflict => "他の操作で支払メモが変更されています。パネルの入力をすべて破棄して再読込してください。",
            HttpStatusCode.UnprocessableEntity => "保存要求の内容が一致しません。この操作を終了してください。",
            HttpStatusCode.RequestEntityTooLarge => WriteCapacity.Reduce,
            HttpStatusCode.UnsupportedMediaType => WriteCapacity.Format,
            HttpStatusCode.TooManyRequests => "操作回数の上限に達しました。",
            HttpStatusCode.ServiceUnavailable => "保存先を利用できません。",
            _ => "入力内容を確認してください。"
        };
        if (previous) Message += " 前回の保存結果は確認できませんでした。";
        if (error.StatusCode == HttpStatusCode.Conflict) conflict = true;
        else if (error.StatusCode == HttpStatusCode.UnprocessableEntity) ended = true;
    }
    private void ClearPending()
    {
        denial = null;
        pending = null;
        unknown = false;
    }
}
