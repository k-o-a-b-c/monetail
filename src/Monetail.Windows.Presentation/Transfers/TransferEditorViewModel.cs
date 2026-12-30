using Monetail.Domain.Ledgers;
using Monetail.Domain.Text;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transfers;
using Monetail.Windows.Client.Transport;
namespace Monetail.Windows.Presentation.Transfers;

public enum TransferEditorAction
{
    Back, Save, Reuse, Delete, RetryWrite, RetryMasters, LoadLatest
}
public enum TransferNoticeLevel
{
    Information, Warning, Error
}
// Windowに残る認証・マスタ再取得・ダイアログのコンテキスト。書込状態は含めない。
public readonly record struct TransferEditorAvailability(bool RecoveryBlocked, bool MastersFailed, bool MastersLoading,
    bool DialogOpen, bool HasAccount);
public sealed record TransferPaymentChoice(Guid Id, string Name, bool CanSelect = true);
/// <summary>入力の正本はEditor/Draft。書込状態・表示・検証とWindowへの操作要求を担当する。</summary>
public sealed partial class TransferEditorViewModel(
    TransferEditorState editor,
    Func<TransferEditorAvailability> availability,
    Func<Guid, string> paymentName,
    Func<TransferSuggestionQuery, CancellationToken, Task<TransferSuggestionsInfo>> suggest,
    Func<TransferAutofillQuery, CancellationToken, Task<TransferAutofillInfo>> autofill) : ObservableObject
{
    public TransferEditorState Editor
    {
        get;
    } = editor;
    private readonly WriteCapacity capacity = new();
    private PeopleInfo? people;
    private PaymentMethodsInfo? methods;
    public event Func<TransferEditorAction, Task>? ActionRequested;
    public event Action? AuthenticationRequired;
    public string Name => Editor.Draft.Name;
    public string Title => Editor.IsExisting ? "振替の編集" : "振替の登録";
    public string SaveText => Editor.IsExisting ? "更新" : "登録";
    public string BackText => Editor.ReadOnlyReason == TransferReadOnlyReason.NotFound ? "← 一覧に戻る" : "← 戻る";
    public TransferWriteRequest? PendingRequest
    {
        get; private set;
    }
    public TransferSnapshot? PendingSnapshot
    {
        get; private set;
    }
    public bool IsSending
    {
        get; private set;
    }
    public bool IsUnknown
    {
        get; private set;
    }
    public bool IsStopped
    {
        get; private set;
    }
    public bool RetryAfterLogin
    {
        get; private set;
    }
    public bool IsPreparingSave
    {
        get; private set;
    }
    public bool IsFrozen => Editor.IsReadOnly || Availability.RecoveryBlocked || Availability.DialogOpen ||
        IsSending || PendingRequest is not null || IsStopped;
    public bool CanReloadConflict => !Availability.RecoveryBlocked && !IsStopped && !IsUnknown && PendingRequest is null &&
        Editor.ReadOnlyReason == TransferReadOnlyReason.Conflict;
    public bool HasUnknownWrite => PendingRequest is not null && IsUnknown;
    public bool CanRetryPendingWrite => !Availability.RecoveryBlocked && !IsStopped && Availability.HasAccount &&
        PendingRequest is { } request && (!capacity.HasRejection || capacity.Allows(request.BodyByteCount)) && (IsUnknown ? CanReplayUnknown && Editor.ReadOnlyReason != TransferReadOnlyReason.NotFound : !Editor.IsReadOnly && RetryAfterLogin);
    private bool CanReplayUnknown => Permissions?.CurrentRole is LedgerRole.Admin or LedgerRole.Editor;
    private PeoplePermissions? Permissions => Context is { } context ? context.Api.LedgerPermissions(context.LedgerId) : null;
    public bool ShowSave => !(Editor.IsReadOnly || IsStopped) || IsUnknown;
    public bool ShowExistingActions => Editor.IsExisting && !Editor.IsReadOnly && !IsStopped;
    public bool ShowRetryWrite => CanRetryPendingWrite;
    public bool ShowRetryMasters => Availability.MastersFailed || !AwaitingLogin && Context is not null && Permissions is null;
    public bool ShowLoadLatest => CanReloadConflict;
    public bool CanDelete => Editor.IsExisting && !IsFrozen && !IsPreparingSave;
    public bool CanRetryWrite => ShowRetryWrite && !IsSending && !Availability.DialogOpen;
    public bool CanRetryMasters => ShowRetryMasters && !Availability.MastersLoading && !Availability.DialogOpen && !IsSending && !IsReloadingConflict;
    public bool CanLoadLatest => ShowLoadLatest && !IsSending && !IsReloadingConflict && !Availability.DialogOpen;
    public bool CanSave => CanPrepare(false);
    public bool CanReuse => Editor.IsExisting && CanPrepare(true);
    private bool CanPrepare(bool reuse)
    {
        if (IsFrozen || IsPreparingSave) return false;
        try
        {
            PrepareSave(reuse);
            return true;
        }
        catch (TransferInputException)
        {
            return false;
        }
    }
    [ObservableProperty] private string fromName = "";
    [ObservableProperty] private string toName = "";
    [ObservableProperty] private string suggestionError = "";
    [ObservableProperty] private string noticeMessage = "";
    [ObservableProperty] private TransferNoticeLevel noticeLevel;
    [ObservableProperty] private bool noticeOpen;
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task BackAsync() => RequestAsync(TransferEditorAction.Back);
    [RelayCommand(CanExecute = nameof(CanSave), AllowConcurrentExecutions = true)]
    private Task SaveAsync() => RequestAsync(TransferEditorAction.Save);
    [RelayCommand(CanExecute = nameof(CanReuse), AllowConcurrentExecutions = true)]
    private Task ReuseAsync() => RequestAsync(TransferEditorAction.Reuse);
    [RelayCommand(CanExecute = nameof(CanDelete), AllowConcurrentExecutions = true)]
    private Task DeleteAsync() => RequestAsync(TransferEditorAction.Delete);
    [RelayCommand(CanExecute = nameof(CanRetryWrite), AllowConcurrentExecutions = true)]
    private Task RetryWriteAsync() => RequestAsync(TransferEditorAction.RetryWrite);
    [RelayCommand(CanExecute = nameof(CanRetryMasters), AllowConcurrentExecutions = true)]
    private Task RetryMastersAsync() => RequestAsync(TransferEditorAction.RetryMasters);
    [RelayCommand(CanExecute = nameof(CanLoadLatest), AllowConcurrentExecutions = true)]
    private Task LoadLatestAsync() => RequestAsync(TransferEditorAction.LoadLatest);
    private Task RequestAsync(TransferEditorAction action) => ActionRequested?.Invoke(action) ?? Task.CompletedTask;
    public Task<TransferSuggestionsInfo> SuggestAsync(TransferSuggestionQuery query, CancellationToken token) => suggest(query, token);
    public bool TryApplyAutofill(TransferAutofillContext request, TransferAutofillInfo result)
    {
        if (Editor.Draft.UnresolvedDateText is not null || Editor.Draft.TransactionDate is null)
            return false;
        if ((result.FromPaymentMethodId is Guid from && !IsPaymentAvailable(from)) ||
            (result.ToPaymentMethodId is Guid to && !IsPaymentAvailable(to)))
            result = new(null, null);

        return Editor.TryApplyAutofill(request, result);
    }

    public void RequireAuthentication() => AuthenticationRequired?.Invoke();
    public void SetPreparingSave(bool preparing)
    {
        IsPreparingSave = preparing;
        Refresh();
    }
    // 確認後に一度だけ作成する。不明結果/401後はこの要求そのものを明示再送する。
    public void PrepareWrite(Guid ledgerId, TransferSavePreparation prepared)
    {
        var request = prepared.Kind == TransferSaveKind.Update
            ? TransferWriteRequest.Update(ledgerId, prepared.TransferId!.Value, prepared.Revision!.Value, prepared.Snapshot)
            : TransferWriteRequest.Create(ledgerId, prepared.Snapshot);
        PendingRequest = request;
        PendingSnapshot = prepared.Snapshot;
        Refresh();
    }
    public void PrepareDeleteWrite(Guid ledgerId)
    {
        var target = Editor.PrepareDelete();
        var request = TransferWriteRequest.Delete(ledgerId, target.TransferId, target.Revision);
        PendingRequest = request;
        PendingSnapshot = null;
        Refresh();
    }
    public void StartSending()
    {
        IsSending = true;
        RetryAfterLogin = false;
        NoticeOpen = false;
        Refresh();
    }
    public void FinishSending()
    {
        IsSending = false;
        Refresh();
    }
    public void SetUncertainResult(bool uncertain)
    {
        IsUnknown = uncertain;
        Refresh();
    }
    public void RememberAuthentication()
    {
        RetryAfterLogin |= PendingRequest is not null;
        Refresh();
    }
    public void ClearPendingWrite()
    {
        PendingRequest = null;
        PendingSnapshot = null;
        IsUnknown = RetryAfterLogin = false;
        Refresh();
    }
    public void StopWriting()
    {
        IsStopped = true;
        Refresh();
    }
    public void DiscardWrite()
    {
        capacity.Reset();
        PendingRequest = null;
        PendingSnapshot = null;
        IsSending = IsUnknown = IsStopped = RetryAfterLogin = IsPreparingSave = false;
        Refresh();
    }
    private bool dateErrorConfirmed, timeErrorConfirmed;
    public void UpdateInput(string dateText, string timeText, string amountText, string memoText, bool confirmDate = false, bool confirmTime = false)
    {
        if (IsFrozen)
            return;
        var date = DateTime.TryParseExact(dateText, "yyyy/MM/dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
            ? DateOnly.FromDateTime(day) : (DateOnly?)null;
        var time = TimeOnly.TryParseExact(timeText, "HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var clock)
            ? clock : (TimeOnly?)null;
        // 入力中の未確定文字列は保存と日付依存処理を止めるが、形式エラーは確定時だけ表示する。
        dateErrorConfirmed = date is null && (confirmDate || dateErrorConfirmed && Editor.Draft.UnresolvedDateText == dateText);
        timeErrorConfirmed = time is null && (confirmTime || timeErrorConfirmed && Editor.Draft.UnresolvedTimeText == timeText);
        Editor.Draft.SetDate(date, date is null ? dateText : null);
        Editor.Draft.SetTime(time, time is null ? timeText : null);
        var validAmount = int.TryParse(amountText, NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var amount) && amount > 0 &&
            (amountText.All(char.IsAsciiDigit) || amountText == amount.ToString("N0", CultureInfo.InvariantCulture));
        Editor.Draft.SetAmount(validAmount ? amount : null, validAmount || amountText.Length == 0 ? null : amountText);
        Editor.Draft.Memo = memoText is "" ? null : memoText;
        Refresh();
    }
    public void UpdateMasters(PeopleInfo? currentPeople, PaymentMethodsInfo? currentMethods)
    {
        people = currentPeople;
        methods = currentMethods;
        if (!RecoveryBlocked)
            StopIfPermissionLost(currentMethods);
        Refresh();
    }
    public (TransferPaymentChoice[] From, TransferPaymentChoice[] To)? PaymentChoices()
    {
        if (people is null || methods is null)
            return null;
        var order = people.People.OrderByDescending(p => p.PersonId == Permissions?.MyPersonId)
            .Select((p, i) => (p.PersonId, i)).ToDictionary(p => p.PersonId, p => p.i);
        var choices = methods.PaymentMethods.Where(p => IsPaymentAvailable(p.PaymentMethodId))
            .OrderBy(p => order.GetValueOrDefault(p.OwnerPersonId, int.MaxValue))
            .Select(p => new TransferPaymentChoice(p.PaymentMethodId, paymentName(p.PaymentMethodId))).ToArray();
        TransferPaymentChoice[] IncludeSelection(Guid? selected) => selected is Guid id && choices.All(c => c.Id != id)
            ? [.. choices, new(id, paymentName(id) + (PaymentError(id).Length == 0 ? "" : "（要再選択）"), false)] : choices;
        return (IncludeSelection(Editor.Draft.From.PaymentMethodId), IncludeSelection(Editor.Draft.To.PaymentMethodId));
    }
    private bool IsPaymentAvailable(Guid id) =>
        Editor.Draft.UnresolvedDateText is null && Editor.Draft.TransactionDate is DateOnly day &&
        people is not null && methods is not null &&
        TransferEditorRules.PaymentError(id, day, people, methods, Permissions) is null;

    public TransferSavePreparation PrepareSave(bool reuse)
    {
        if (people is null || methods is null)
            throw new TransferInputException("master", "マスタ情報を取得してください。");
        var prepared = Editor.PrepareSave(reuse ? TransferSaveKind.ReuseRegistration : Editor.IsExisting ? TransferSaveKind.Update : TransferSaveKind.Register);
        TransferEditorRules.Validate(prepared.Snapshot, people, methods, Permissions);
        if (capacity.HasRejection && !capacity.Allows(TransferWriteRequest.MeasureBody(prepared.Revision, prepared.Snapshot)))
            throw new TransferInputException("memo", WriteCapacity.Reduce);
        return prepared;
    }
    public void ShowNotice(string message, TransferNoticeLevel level = TransferNoticeLevel.Error)
    {
        NoticeMessage = message;
        NoticeLevel = level;
        NoticeOpen = true;
    }
    public void Refresh()
    {
        if (people is not null && methods is not null)
        {
            FromName = Editor.Draft.From.PaymentMethodId is Guid from ? paymentName(from) : "";
            ToName = Editor.Draft.To.PaymentMethodId is Guid to ? paymentName(to) : "";
        }
        if (Editor.IsReadOnly && !NoticeOpen)
            ShowNotice("この振替は読み取り専用です。", TransferNoticeLevel.Information);
        foreach (var name in new[] { nameof(Name), nameof(Title), nameof(SaveText), nameof(BackText), nameof(IsFrozen), nameof(IsSending), nameof(ShowSave),
            nameof(ShowExistingActions), nameof(ShowRetryWrite), nameof(ShowRetryMasters), nameof(ShowLoadLatest), nameof(DateError), nameof(TimeError), nameof(NameError), nameof(FromError), nameof(ToError), nameof(AmountError), nameof(MemoError),
            nameof(PendingRequest), nameof(PendingSnapshot), nameof(IsUnknown), nameof(IsStopped), nameof(RetryAfterLogin),
            nameof(IsPreparingSave), nameof(IsReloadingConflict), nameof(CanReloadConflict), nameof(HasUnknownWrite), nameof(CanRetryPendingWrite) })
            OnPropertyChanged(name);
        SaveCommand.NotifyCanExecuteChanged();
        ReuseCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
        RetryWriteCommand.NotifyCanExecuteChanged();
        RetryMastersCommand.NotifyCanExecuteChanged();
        LoadLatestCommand.NotifyCanExecuteChanged();
    }
    public string DateError => !Editor.IsReadOnly && dateErrorConfirmed && Editor.Draft.UnresolvedDateText is not null ? "有効な日付を入力してください。" : "";
    public string TimeError => !Editor.IsReadOnly && timeErrorConfirmed && Editor.Draft.UnresolvedTimeText is not null ? "有効な時刻を入力してください。" : "";
    public string NameError => !Editor.IsReadOnly && !SavedText.TryNormalize(Editor.Draft.Name, required: true, out _)
        ? "振替名は空白のみを避け、必須・100文字以内で入力してください。" : "";
    public string FromError => Editor.IsReadOnly ? "" : PaymentError(Editor.Draft.From.PaymentMethodId);
    public string ToError => Editor.IsReadOnly ? "" : Editor.Draft.From.PaymentMethodId is Guid from && Editor.Draft.To.PaymentMethodId == from
        ? "振替元と振替先は異なる支払方法を選択してください。" : PaymentError(Editor.Draft.To.PaymentMethodId);
    public string AmountError => Editor.IsReadOnly ? "" : Editor.Draft.UnresolvedAmountText is not null || Editor.Draft.Amount is null
        ? "金額は1〜2,147,483,647の整数で入力してください。" : "";
    public string MemoError => Editor.IsReadOnly ? "" : Editor.Draft.Memo is { } memo && !SavedText.TryNormalize(memo, required: false, out _)
        ? "メモは100文字以内で入力してください。" : "";
    private string PaymentError(Guid? selected)
    {
        if (selected is not Guid id)
            return "支払方法を選択してください。";
        if (people is null || methods is null || Editor.Draft.UnresolvedDateText is not null || Editor.Draft.TransactionDate is not DateOnly day || Permissions is null)
            return "";
        return TransferEditorRules.PaymentError(id, day, people, methods, Permissions) is { } error ? "要再選択：" + error : "";
    }
}
