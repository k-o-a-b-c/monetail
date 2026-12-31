using System.Net;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Monetail.Domain.Ledgers;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Receipts;
using Monetail.Windows.Client.Transport;
using Monetail.Windows.Presentation.Records;

namespace Monetail.Windows.Presentation.Receipts;

public sealed record ReceiptWriteCompletion(ReceiptWriteRequest Request, ReceiptSnapshot? Snapshot, Guid? SavedId)
{
    public IEnumerable<Guid> AffectedEstimates(ReceiptEditorState original, DateOnly target)
    {
        if (Request.Operation != ReceiptWriteOperation.Create && original.SavedTransactionDate <= target &&
            original.SavedPaymentMethodId is Guid oldMethod)
            yield return oldMethod;
        if (Snapshot is not null && DateOnly.FromDateTime(Snapshot.TransactionAt) <= target)
            yield return Snapshot.PaymentMethodId;
    }
}
public readonly record struct ReceiptWriteResult(ReceiptWriteCompletion? Completion = null, string? Field = null, bool RefreshMasters = false);

public sealed partial class ReceiptEditorViewModel
{
    private readonly WriteCapacity capacity = new();
    private bool conflict;
    private bool writeStopped;
    private HttpStatusCode? deniedStatus;
    private string? changedMasterField;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotice))]
    private string noticeMessage = "";
    public event Action? AuthenticationRequired;
    public ReceiptWriteRequest? PendingRequest { get; private set; }
    public bool HasUnknownWrite { get; private set; }
    public bool IsSending { get; private set; }
    public bool IsMissing { get; private set; }
    public bool ReturnToListOnMissing { get; private set; }
    private bool CanReplay => Permissions?.CurrentRole is LedgerRole.Admin or LedgerRole.Editor;
    private PeoplePermissions? Permissions => Context is { } c ? c.Api.LedgerPermissions(c.LedgerId) : null;
    private bool WriteBlocked => writeStopped || conflict || IsMissing || IsSending || PendingRequest is not null || deniedStatus is not null;
    public bool ShowRetryWrite => CanRetryPendingWrite;
    public bool CanRetryPendingWrite => PendingRequest is { } request && recovery.State == RecordEditorRecovery.Phase.Ready &&
        !IsDialogOpen && !IsSending && !IsMissing && deniedStatus is null && capacity.Allows(request.BodyByteCount) &&
        (HasUnknownWrite ? CanReplay : !permissionLost && Permissions?.CurrentRole is not null);
    public bool ShowLoadLatest => conflict && !permissionLost && !IsMissing;
    public bool CanLoadLatest => ShowLoadLatest && !IsDialogOpen && !IsReloadingConflict && !IsSending &&
        deniedStatus is null && !RecoveryBlocked && Permissions?.CurrentRole is not null;
    public bool RecoveryBlocked => recovery.State != RecordEditorRecovery.Phase.Ready;
    public bool CanDelete => IsExisting && !IsReadOnly && !IsDialogOpen && !IsTransitioning;
    public bool CanInspectRows => !IsReadOnly || (permissionLost || IsMissing) && !RecoveryBlocked &&
        !IsSending && !IsDialogOpen && PendingRequest is null;
    public bool NeedsWriteRecovery => changedMasterField is not null || deniedStatus is not null || historyPermissionFailed;
    public bool HasRecoveryMessage => RecoveryMessage.Length != 0;
    public bool HasNotice => NoticeMessage.Length != 0;
    public bool HasValidation => !IsReadOnly && ValidationMessage.Length != 0;
    public bool ShowSave => !writeStopped && !permissionLost && !IsMissing && !conflict && PendingRequest is null;
    public bool ShowExistingActions => IsExisting && ShowSave;
    private bool capacityAllowsReuse = true;
    public bool CanSave => !IsReadOnly && !IsDialogOpen && !IsTransitioning && ValidationMessage.Length == 0;
    public bool CanReuse => IsExisting && !IsReadOnly && !IsDialogOpen && !IsTransitioning &&
        (ValidationMessage.Length == 0 || ValidationMessage == WriteCapacity.Reduce) && capacityAllowsReuse;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasValidation))]
    private string validationMessage = "入力内容を確認してください。";

    public ReceiptSavePreparation PrepareSave(bool reuse) => PrepareSave(reuse, null);
    private ReceiptSavePreparation PrepareSave(bool reuse, ReceiptCalculationDisplay? calculation)
    {
        if (IsReadOnly || calculation is null && (IsDialogOpen || IsTransitioning))
            throw new ReceiptInputException("receipt", "現在このレシートを保存できません。");
        if (ConfirmedDate is null || timeInvalid || IntervalInvalid)
            throw new ReceiptInputException(IntervalInvalid ? "recurrenceInterval" : "transactionAt", "日時・周期の入力を確定してください。");
        if (HasUnappliedInput)
            throw new ReceiptInputException("detailDraft", "明細を追加／更新するか、入力を明示的に破棄してください。");
        var prepared = Editor.PrepareSave(reuse ? ReceiptSaveKind.ReuseRegistration : IsExisting ? ReceiptSaveKind.Update : ReceiptSaveKind.Register);
        calculation ??= ReceiptCalculationDisplay.Evaluate(Editor, TaxHistory, ConfirmedDate, true);
        if (calculation.Amounts is null)
            throw new ReceiptInputException(calculation.Field ?? "groups", calculation.Message ?? "レシートを計算できません。");
        if (capacity.HasRejection && !capacity.Allows(ReceiptWriteRequest.MeasureBody(prepared.Revision, prepared.Snapshot)))
            throw new ReceiptInputException("receipt", WriteCapacity.Reduce);
        return prepared;
    }
    // 表示更新で算出した正式額を再利用し、各ボタンのgetterで全明細を再計算しない。
    private void ProjectSaveValidation(ReceiptCalculationDisplay calculation)
    {
        capacityAllowsReuse = true;
        try
        {
            if (!IsReadOnly)
            {
                _ = PrepareSave(false, calculation);
                if (IsExisting && capacity.HasRejection)
                    capacityAllowsReuse = capacity.Allows(ReceiptWriteRequest.MeasureBody(null, Editor.PrepareSave(ReceiptSaveKind.ReuseRegistration).Snapshot));
                ValidationMessage = "";
            }
        }
        catch (ReceiptInputException error)
        {
            ValidationMessage = error.Message;
            if (IsExisting && error.Message == WriteCapacity.Reduce)
                try { _ = PrepareSave(true, calculation); }
                catch (ReceiptInputException) { capacityAllowsReuse = false; }
        }
        OnPropertyChanged(nameof(CanSave));
        OnPropertyChanged(nameof(CanReuse));
        SaveCommand.NotifyCanExecuteChanged();
        ReuseCommand.NotifyCanExecuteChanged();
    }

    public void PrepareWrite(Guid ledgerId, ReceiptSavePreparation prepared)
    {
        if (IsReadOnly)
            throw new ReceiptInputException("receipt", "現在このレシートを保存できません。");
        CloseSuggestions();
        CancelAutofill();
        PendingRequest = prepared.Kind == ReceiptSaveKind.Update
            ? ReceiptWriteRequest.Update(ledgerId, prepared.ReceiptId!.Value, prepared.Revision!.Value, prepared.Snapshot)
            : ReceiptWriteRequest.Create(ledgerId, prepared.Snapshot);
        Refresh();
    }
    public void PrepareDeleteWrite(Guid ledgerId)
    {
        if (!CanDelete)
            throw new ReceiptInputException("receipt", "現在このレシートを削除できません。");
        CloseSuggestions();
        CancelAutofill();
        PendingRequest = ReceiptWriteRequest.Delete(ledgerId, Editor.ReceiptId!.Value, Editor.Revision!.Value);
        Refresh();
    }
    private void ClearPending()
    {
        PendingRequest = null;
        HasUnknownWrite = false;
    }
    public void ShowNotice(string message) => NoticeMessage = message;

    [RelayCommand(CanExecute = nameof(CanSave))]
    private Task SaveAsync() => RequestAsync(ReceiptEditorAction.Save);
    [RelayCommand(CanExecute = nameof(CanReuse))]
    private Task ReuseAsync() => RequestAsync(ReceiptEditorAction.Reuse);
    [RelayCommand(CanExecute = nameof(CanDelete))]
    private Task DeleteAsync() => RequestAsync(ReceiptEditorAction.Delete);
    [RelayCommand(CanExecute = nameof(CanRetryPendingWrite))]
    private Task RetryWriteAsync() => RequestAsync(ReceiptEditorAction.RetryWrite);
    [RelayCommand(CanExecute = nameof(CanLoadLatest))]
    private Task LoadLatestAsync() => RequestAsync(ReceiptEditorAction.LoadLatest);
    private Task RequestAsync(ReceiptEditorAction action) => ActionRequested?.Invoke(action) ?? Task.CompletedTask;
    private void RefreshWriteCommands()
    {
        foreach (var name in new[] { nameof(IsSending), nameof(HasUnknownWrite), nameof(PendingRequest), nameof(IsMissing),
            nameof(CanSave), nameof(CanReuse), nameof(CanDelete), nameof(CanRetryPendingWrite), nameof(CanLoadLatest),
            nameof(ShowRetryWrite), nameof(ShowLoadLatest), nameof(ShowSave), nameof(ShowExistingActions), nameof(CanInspectRows),
            nameof(HasRecoveryMessage), nameof(HasValidation), nameof(NeedsWriteRecovery), nameof(IsReloadingConflict) })
            OnPropertyChanged(name);
        SaveCommand.NotifyCanExecuteChanged();
        ReuseCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
        RetryWriteCommand.NotifyCanExecuteChanged();
        LoadLatestCommand.NotifyCanExecuteChanged();
    }
    public async Task<ReceiptWriteResult> SendPendingAsync()
    {
        if (Context is not { } context || PendingRequest is not { } request || context.LedgerId != request.LedgerId ||
            !CanRetryPendingWrite)
            return default;
        var api = context.Api;
        bool Current() => ReferenceEquals(Context, context) && ReferenceEquals(context.Api, api) && ReferenceEquals(PendingRequest, request);
        var recheckCapacity = false;
        IsSending = true;
        ShowNotice("");
        Refresh();
        try
        {
            var id = await api.WriteReceiptAsync(request, context.WindowToken, status =>
            {
                if (Current())
                    deniedStatus = status;
            });
            if (!Current())
                return default;
            ResetHistoryReads();
            var completed = new ReceiptWriteCompletion(request, request.Snapshot, id ?? request.ReceiptId);
            ClearPending();
            return new(completed);
        }
        catch (Exception error) when (error is AuthenticationRejectedException or AuthenticationContextChangedException)
        {
            if (Current())
            {
                if (error is AuthenticationContextChangedException && deniedStatus is null)
                    HasUnknownWrite = true;
                AuthenticationRequired?.Invoke();
            }
        }
        catch (ReceiptRequestException error)
        {
            if (Current())
            {
                recheckCapacity = error.StatusCode == HttpStatusCode.RequestEntityTooLarge;
                return RejectWrite(request, error);
            }
        }
        catch (Exception error) when (error is ReceiptWriteUncertainException or ApiConnectionException or HttpRequestException or IOException or OperationCanceledException)
        {
            if (Current())
            {
                HasUnknownWrite = true;
                ShowNotice("保存結果を確認できませんでした。同じ要求で再試行してください。");
            }
        }
        finally
        {
            IsSending = false;
            if (ReferenceEquals(Context, context))
            {
                if (recheckCapacity && !IsReadOnly)
                    Calculate(ConfirmedDate, !timeInvalid && !IntervalInvalid);
                Refresh();
            }
        }
        return default;
    }
    private ReceiptWriteResult RejectWrite(ReceiptWriteRequest request, ReceiptRequestException error)
    {
        var unknown = HasUnknownWrite;
        if (error.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
        {
            if (Permissions is null)
            {
                recovery.State = RecordEditorRecovery.Phase.Failed;
                ShowNotice(unknown ? WriteCapacity.Unknown : "家計簿への参加状態と権限を確認できませんでした。");
            }
            else
                ResolveDenial();
            return default;
        }
        if (error.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity)
        {
            ClearPending();
            if (error.Code == "revision_conflict")
            {
                conflict = true;
                ShowNotice((unknown ? "前回の保存結果を確認できませんでした。" : "") +
                    "他の操作で更新されています。編集を再開するには入力を破棄して再読込してください。");
            }
            else
            {
                writeStopped = true;
                ShowNotice((unknown ? "前回の保存結果を確認できませんでした。" : "") + "要求を確認できません。入力を保持して書込を停止しました。");
            }
            return default;
        }
        if (!unknown)
            ClearPending();
        if (error.Code == "master_changed" && error.Field is { } field)
        {
            changedMasterField = field;
            recovery.State = RecordEditorRecovery.Phase.Failed;
            ShowNotice((unknown ? WriteCapacity.Unknown + " " : "") + "参照マスタが変更されました。入力を保持して再取得します。");
            return new(Field: field, RefreshMasters: true);
        }
        if (error.StatusCode == HttpStatusCode.RequestEntityTooLarge)
            capacity.Reject(request.BodyByteCount);
        var reason = error.StatusCode switch
        {
            HttpStatusCode.RequestEntityTooLarge => WriteCapacity.Reduce,
            HttpStatusCode.UnsupportedMediaType => WriteCapacity.Format,
            HttpStatusCode.TooManyRequests => "操作回数の上限に達しました。",
            HttpStatusCode.ServiceUnavailable => "保存先を利用できません。",
            _ => "入力内容を確認してください。"
        };
        ShowNotice(reason + (unknown ? " " + WriteCapacity.Unknown : ""));
        return new(Field: error.Field);
    }
    private void ResolveDenial(bool fromConflictReload = false)
    {
        var status = deniedStatus;
        if (status is null || Permissions is null)
            return;
        var unknown = HasUnknownWrite;
        if (Context is { } context)
            RefreshPermissions(context.Api.CachedPayments(context.LedgerId));
        deniedStatus = null;
        if (status == HttpStatusCode.NotFound)
        {
            ClearPending();
            IsMissing = true;
            ReturnToListOnMissing = fromConflictReload && !permissionLost && Permissions?.CurrentRole is not null;
            ShowNotice((unknown ? "保存結果を確認できませんでした。" : "") + "レシートが削除されたか、アクセスできなくなりました。");
        }
        else if (unknown && CanReplay)
            ShowNotice("再試行は拒否されました。保存結果は未確認です。元の要求を保持しています。");
        else
        {
            ClearPending();
            if (unknown)
                permissionLost = true;
            ShowNotice(unknown ? "保存結果を確認できませんでした。現在の権限では再試行できません" :
                permissionLost ? "編集権限がなくなったため、保存できません" : "この操作を行う権限がありません。入力を確認してください。");
        }
    }
}
