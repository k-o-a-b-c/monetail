using Monetail.Domain.Text;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;

namespace Monetail.Windows.Client.Transfers;

public enum TransferSaveKind { Register, Update, ReuseRegistration }
public enum TransferReadOnlyReason { None, Conflict, Forbidden, NotFound }
public sealed record TransferSavePreparation(TransferSaveKind Kind, Guid? TransferId, Guid? Revision, TransferSnapshot Snapshot);
public sealed record TransferDeletePreparation(Guid TransferId, Guid Revision);

/// <summary>一回の補完に対応する条件。呼出側がHTTPへ渡し、同じ文脈の応答だけを適用する。</summary>
public sealed class TransferAutofillContext
{
    public string Name { get; }
    public Guid? FromPaymentMethodId { get; }
    internal TransferAutofillContext(string name, Guid? from)
    {
        Name = name;
        FromPaymentMethodId = from;
    }
}

/// <summary>HTTP・時計・requestId発行に依存しない振替編集状態。表示だけでは変更としない。</summary>
public sealed class TransferEditorState
{
    public Guid? TransferId { get; private set; }
    public Guid? Revision { get; private set; }
    public bool IsExisting => TransferId is not null;
    public TransferDraft Draft { get; }
    public TransferReadOnlyReason ReadOnlyReason { get; private set; }
    public bool IsReadOnly => ReadOnlyReason != TransferReadOnlyReason.None;
    private readonly TransferRevisionConflicts conflicts;
    private TransferAutofillContext? autofill;
    private (string Name, Guid? From)? lastAutofillScope;
    private sealed record Baseline(DateTime At, string Name, Guid? From, Guid? To, int? Amount, string? Memo);
    private Baseline baseline;
    public Guid? SavedFromPaymentMethodId => IsExisting ? baseline.From : null;
    public Guid? SavedToPaymentMethodId => IsExisting ? baseline.To : null;
    public bool HasUnsavedChanges => Draft.HasUnresolvedInput || Draft.TransactionAt != baseline.At || Draft.Name != baseline.Name ||
        Draft.From.PaymentMethodId != baseline.From || Draft.To.PaymentMethodId != baseline.To || Draft.Amount != baseline.Amount || NormalizeMemo(Draft.Memo) != NormalizeMemo(baseline.Memo);
    public bool NeedsLeaveConfirmation => HasUnsavedChanges;
    public bool? IsMidnight => Draft.TransactionAt is DateTime at ? at.TimeOfDay == TimeSpan.Zero : null;
    public bool? HasSavedDateChanged => !IsExisting ? false : Draft.UnresolvedDateText is null && Draft.TransactionDate is DateOnly date ? date != DateOnly.FromDateTime(baseline.At) : null;

    private TransferEditorState(DateTime at, TransferInfo? saved, TransferRevisionConflicts? conflicts = null)
    {
        this.conflicts = conflicts ?? new();
        if (saved is not null) ValidateSaved(saved);
        Draft = new(EnsureEditable, () => autofill = null);
        Draft.Load(at, saved?.Name ?? "", saved?.FromPaymentMethodId, saved?.ToPaymentMethodId, saved?.Amount, saved?.Memo, TransferSelectionSource.Saved);
        TransferId = saved?.TransferId; Revision = saved?.Revision; baseline = CaptureBaseline();
        if (saved is not null && this.conflicts.IsRejected(saved))
            EnterReadOnly(TransferReadOnlyReason.Conflict);
    }
    public static TransferEditorState Create(DateOnly initialDate) => new(initialDate.ToDateTime(TimeOnly.MinValue), null);
    public static TransferEditorState Edit(TransferInfo saved, TransferRevisionConflicts? conflicts = null) => new(saved.TransactionAt, saved, conflicts);
    private Baseline CaptureBaseline() => new(Draft.TransactionAt!.Value, Draft.Name, Draft.From.PaymentMethodId, Draft.To.PaymentMethodId, Draft.Amount, Draft.Memo);
    private static string? NormalizeMemo(string? value) => value is "" ? null : value;
    private void EnsureEditable() { if (IsReadOnly) throw new InvalidOperationException("読み取り専用の振替は変更・保存できません。"); }
    public void SelectFrom(Guid? id)
    {
        EnsureEditable(); if (id is Guid value) TransferQueries.Id(value, "fromPaymentMethodId");
        var next = new TransferPaymentSelection(id, id is null ? TransferSelectionSource.Unselected : TransferSelectionSource.Manual);
        if (Draft.From != next) autofill = null; Draft.From = next;
    }
    public void SelectTo(Guid? id)
    {
        EnsureEditable(); if (id is Guid value) TransferQueries.Id(value, "toPaymentMethodId");
        Draft.To = new(id, id is null ? TransferSelectionSource.Unselected : TransferSelectionSource.Manual);
    }
    public TransferAutofillContext? BeginAutofill()
    {
        autofill = null;
        if (IsExisting || IsReadOnly ||
            (Draft.From.Source == TransferSelectionSource.Manual && Draft.To.Source == TransferSelectionSource.Manual) ||
            !SavedText.TryNormalize(Draft.Name, required: true, out var name))
            return null;
        var from = Draft.From.Source == TransferSelectionSource.Manual ? Draft.From.PaymentMethodId : null;
        var scope = (Name: name!, From: from);
        if (lastAutofillScope is { } previous && previous != scope)
        {
            if (previous.Name != scope.Name && Draft.From.Source == TransferSelectionSource.Automatic)
                Draft.From = new(null, TransferSelectionSource.Unselected);
            if (Draft.To.Source == TransferSelectionSource.Automatic)
                Draft.To = new(null, TransferSelectionSource.Unselected);
        }
        lastAutofillScope = scope;
        return autofill = new(scope.Name, scope.From);
    }
    public bool TryApplyAutofill(TransferAutofillContext context, TransferAutofillInfo result)
    {
        if (!ReferenceEquals(autofill, context) || context is null || IsReadOnly || IsExisting) return false;
        if ((result.FromPaymentMethodId is null) != (result.ToPaymentMethodId is null) ||
            result.FromPaymentMethodId is Guid from && (from == Guid.Empty || result.ToPaymentMethodId == Guid.Empty || from == result.ToPaymentMethodId || context.FromPaymentMethodId is Guid specified && from != specified))
            throw new TransferInputException("autofill", "補完結果を確認してください。");
        static TransferPaymentSelection Apply(TransferPaymentSelection current, Guid? id) => current.Source is TransferSelectionSource.Unselected or TransferSelectionSource.Automatic
            ? new(id, id is null ? TransferSelectionSource.Unselected : TransferSelectionSource.Automatic) : current;
        var fromCandidate = Draft.To.Source == TransferSelectionSource.Manual && Draft.To.PaymentMethodId == result.FromPaymentMethodId
            ? null : result.FromPaymentMethodId;
        var toCandidate = Draft.From.Source == TransferSelectionSource.Manual && Draft.From.PaymentMethodId == result.ToPaymentMethodId
            ? null : result.ToPaymentMethodId;
        Draft.From = Apply(Draft.From, fromCandidate);
        Draft.To = Apply(Draft.To, toCandidate);
        autofill = null;
        return true;
    }
    public TransferSavePreparation PrepareSave(TransferSaveKind kind)
    {
        EnsureEditable();
        if (!Enum.IsDefined(kind) || (kind == TransferSaveKind.Register) == IsExisting) throw new TransferInputException("saveKind", "編集状態に合う保存方式を選択してください。");
        if (Draft.TransactionAt is not DateTime at) throw new TransferInputException("transactionAt", "日時を確定してください。");
        if (Draft.UnresolvedAmountText is not null || Draft.Amount is null) throw new TransferInputException("amount", "金額を確定してください。");
        Guid Required(Guid? id, string field) => id ?? throw new TransferInputException(field, "支払方法を選択してください。");
        var snapshot = new TransferSnapshot(at, Draft.Name, Required(Draft.From.PaymentMethodId, "fromPaymentMethodId"), Required(Draft.To.PaymentMethodId, "toPaymentMethodId"), Draft.Amount.Value, Draft.Memo);
        var memo = TransferWriteRequest.ValidateSnapshot(snapshot);
        return new(kind, kind == TransferSaveKind.Update ? TransferId : null, kind == TransferSaveKind.Update ? Revision : null, snapshot with { Memo = memo });
    }
    public TransferDeletePreparation PrepareDelete()
    {
        EnsureEditable(); if (TransferId is not Guid id || Revision is not Guid version) throw new TransferInputException("transferId", "保存済みの振替を指定してください。");
        return new(id, version);
    }
    public void RegisterConflict(TransferInfo latest)
    {
        if (ReadOnlyReason is TransferReadOnlyReason.Forbidden or TransferReadOnlyReason.NotFound) throw new InvalidOperationException("アクセスできない振替の競合情報は採用できません。");
        if (latest.TransferId != TransferId) throw new TransferInputException("transferId", "同じ振替の最新情報を指定してください。");
        ValidateSaved(latest); EnterReadOnly(TransferReadOnlyReason.Conflict);
    }
    // 競合応答のlatestではなく、明示的な詳細GETと通常の編集初期化が完了した内容を採用する。
    public void ReloadAfterConflict(TransferInfo saved)
    {
        if (ReadOnlyReason != TransferReadOnlyReason.Conflict)
            throw new InvalidOperationException("再読込できる競合状態ではありません。");
        if (saved.TransferId != TransferId) throw new TransferInputException("transferId", "同じ振替を再読込してください。");
        ValidateSaved(saved);
        if (conflicts.IsRejected(saved)) throw new TransferInputException("revision", "競合した更新版は再読込できません。");
        Draft.Load(saved.TransactionAt, saved.Name, saved.FromPaymentMethodId, saved.ToPaymentMethodId, saved.Amount, saved.Memo, TransferSelectionSource.Saved);
        Revision = saved.Revision;
        baseline = CaptureBaseline();
        autofill = null;
        lastAutofillScope = null;
        ReadOnlyReason = TransferReadOnlyReason.None;
    }
    public void EnterReadOnly(TransferReadOnlyReason reason)
    {
        if (!Enum.IsDefined(reason) || reason == TransferReadOnlyReason.None) throw new ArgumentOutOfRangeException(nameof(reason));
        if (ReadOnlyReason is TransferReadOnlyReason.Forbidden or TransferReadOnlyReason.NotFound && reason == TransferReadOnlyReason.Conflict)
            throw new InvalidOperationException("アクセスできない振替の競合情報は採用できません。");
        if (reason == TransferReadOnlyReason.Conflict && TransferId is Guid id && Revision is Guid revision)
            conflicts.Reject(id, revision);
        ReadOnlyReason = reason; autofill = null;
    }
    private static void ValidateSaved(TransferInfo saved)
    {
        TransferQueries.Id(saved.TransferId, "transferId");
        if (saved.Revision.Version != 4 || (saved.Revision.ToByteArray()[8] & 0xc0) != 0x80)
            throw new TransferInputException("revision", "取得したUUID v4の更新版を指定してください。");
        TransferWriteRequest.ValidateSnapshot(new(saved.TransactionAt, saved.Name, saved.FromPaymentMethodId, saved.ToPaymentMethodId, saved.Amount, saved.Memo));
    }
}
