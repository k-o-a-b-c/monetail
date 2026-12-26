using System.Collections.ObjectModel;
using System.Net;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Transport;

namespace Monetail.Windows.Presentation.Management;

/// <summary>本人の家計簿全件の並び順。現在開いている家計簿やその管理権限には依存しない。</summary>
public sealed partial class LedgerOrderViewModel : ObservableObject
{
    private const string UnknownMessage = "保存結果を確認できませんでした。同じ並び順で再試行できます。";
    private readonly LedgerChoiceState memberships;
    private const string ConflictMessage = "ほかの操作で変更されています。未保存の並び順を保持しています。再読込すると入力を破棄します。";
    private LedgerList original;
    private Guid[]? pendingIds;
    private bool capacityExceeded;

    public LedgerOrderViewModel(LedgerChoiceState memberships)
    {
        if (!memberships.CanStartOrder || memberships.List is not { } initial)
            throw new InvalidOperationException("並び順を変更するには所属一覧を確認してください。");
        this.memberships = memberships;
        Baseline = original = initial;
        Rows = new(initial.Ledgers);
        if (memberships.IsOrderRejected(initial.OrderRevision))
        {
            IsConflicted = true;
            Notice = ConflictMessage;
        }
    }

    // 一覧への復帰先。再認証時は最新一覧に更新するが、編集中の元版・比較基準は更新しない。
    public LedgerList Baseline { get; private set; }
    public ObservableCollection<LedgerInfo> Rows { get; }

    [ObservableProperty]
    public partial LedgerInfo? Selected { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    public partial bool IsSaving { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SaveLabel))]
    public partial bool IsResultUnknown { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotice))]
    public partial string? Notice { get; private set; }

    [ObservableProperty]
    public partial bool IsConflicted { get; private set; }

    public bool HasNotice => Notice is not null;
    public bool CanSave => memberships.CanStartOrder && !IsSaving && !capacityExceeded && !IsConflicted;
    public string SaveLabel => IsResultUnknown ? "再試行" : "保存";
    public bool HasOrderChanges => !Rows.Select(row => row.LedgerId).SequenceEqual(original.Ledgers.Select(row => row.LedgerId));

    partial void OnSelectedChanged(LedgerInfo? value) => NotifyMove();
    partial void OnIsSavingChanged(bool value) => NotifyMove();
    partial void OnIsResultUnknownChanged(bool value) => NotifyMove();

    // ヘッダー等で取得状態が変化した時、未保存順や結果不明の要求を変えず操作可否だけを再表示する。
    public void RefreshAvailability()
    {
        OnPropertyChanged(nameof(CanSave));
        NotifyMove();
    }

    private void NotifyMove()
    {
        MoveUpCommand.NotifyCanExecuteChanged();
        MoveDownCommand.NotifyCanExecuteChanged();
    }

    private bool CanMove(int delta)
    {
        if (!CanSave || IsResultUnknown || Selected is null)
            return false;
        var index = Rows.IndexOf(Selected);
        return index >= 0 && index + delta >= 0 && index + delta < Rows.Count;
    }

    private bool CanMoveUp() => CanMove(-1);
    private bool CanMoveDown() => CanMove(1);

    [RelayCommand(CanExecute = nameof(CanMoveUp))]
    private void MoveUp() => Move(-1);

    [RelayCommand(CanExecute = nameof(CanMoveDown))]
    private void MoveDown() => Move(1);

    private void Move(int delta)
    {
        if (!CanMove(delta))
            return;
        var row = Selected!;
        var index = Rows.IndexOf(row);
        Rows.Move(index, index + delta);
        Selected = row;
        NotifyMove();
        OnPropertyChanged(nameof(HasOrderChanges));
    }

    public async Task<LedgerList?> SaveAsync(MonetailApiClient api, CancellationToken token = default)
    {
        if (!CanSave)
            return null;
        token.ThrowIfCancellationRequested();
        IsSaving = true;
        var ids = pendingIds ?? Rows.Select(row => row.LedgerId).ToArray();
        try
        {
            var saved = await api.SaveLedgerOrderAsync(original.OrderRevision, ids, token);
            token.ThrowIfCancellationRequested();
            Accept(saved);
            Notice = null;
            return saved;
        }
        catch (LedgerOrderConflictException)
        {
            token.ThrowIfCancellationRequested();
            pendingIds = null;
            memberships.RejectOrder(original.OrderRevision);
            IsConflicted = true;
            Notice = IsResultUnknown ? $"前回の保存結果は未確認です。{ConflictMessage}" : ConflictMessage;
            IsResultUnknown = false;
            throw; // 所属喪失を確定した場合だけShellが編集を終了し、通常一覧へ戻す。
        }
        catch (LedgerRequestException error)
        {
            token.ThrowIfCancellationRequested();
            // 全件のUUIDが必須のため、並べ替えだけでは容量を減らせない。
            capacityExceeded = error.StatusCode == HttpStatusCode.RequestEntityTooLarge;
            var reason = error.StatusCode switch
            {
                HttpStatusCode.TooManyRequests => "操作回数の上限に達しました。しばらく待って再試行してください。",
                HttpStatusCode.ServiceUnavailable => ManagementContext.StoreUnavailable,
                HttpStatusCode.RequestEntityTooLarge => "送信データ量が上限を超えています。一覧に戻り、対象件数が減った後で並び順を変更してください。",
                HttpStatusCode.UnsupportedMediaType => "サーバーが送信形式に対応していません。",
                _ => "並び順を保存できませんでした。内容を確認してください。"
            };
            Notice = IsResultUnknown ? $"前回の保存結果は未確認です。{reason}" : reason;
        }
        catch (ApiConnectionException)
        {
            token.ThrowIfCancellationRequested();
            MarkUnknown(ids);
        }
        catch (AuthenticationContextChangedException)
        {
            MarkUnknown(ids);
            throw;
        }
        catch (OperationCanceledException)
        {
            // 送信後の中断を未送信とは断定しない。画面破棄後はこの状態を持ち越さない。
            MarkUnknown(ids);
            throw;
        }
        finally
        {
            IsSaving = false;
        }
        return null;
    }

    private void MarkUnknown(Guid[] ids)
    {
        pendingIds = ids;
        IsResultUnknown = true;
        Notice = UnknownMessage;
    }

    private void Accept(LedgerList latest)
    {
        pendingIds = null;
        IsResultUnknown = false;
        Baseline = original = latest;
        ReplaceRows(latest.Ledgers, null);
    }

    public void ReloadVerified(LedgerList latest)
    {
        if (!IsConflicted)
            return;
        if (memberships.IsOrderRejected(latest.OrderRevision))
        {
            ReloadFailed();
            return;
        }
        IsConflicted = false;
        Accept(latest);
        Notice = null;
        RefreshAvailability();
    }

    public void ReloadFailed() => Notice = "再読込できませんでした。元の並び順を保持しています。";

    // 呼出側で同じ本人・接続先と所属一覧を確認した場合だけ呼ぶ。
    public void Resume(LedgerList latest)
    {
        if (IsConflicted)
            return;
        Baseline = latest;
        var byId = latest.Ledgers.ToDictionary(row => row.LedgerId);
        var selectedId = Selected?.LedgerId;
        var rows = Rows.Select(row => byId.GetValueOrDefault(row.LedgerId, row)).ToArray();
        ReplaceRows(rows, selectedId);
        if (!capacityExceeded)
            Notice = IsResultUnknown ? UnknownMessage : "未保存の並び順を復元しました。";
    }

    private void ReplaceRows(IReadOnlyList<LedgerInfo> rows, Guid? selectedId)
    {
        Selected = null;
        Rows.Clear();
        foreach (var row in rows)
            Rows.Add(row);
        Selected = selectedId is Guid id ? Rows.FirstOrDefault(row => row.LedgerId == id) : null;
        NotifyMove();
        OnPropertyChanged(nameof(HasOrderChanges));
    }
}
