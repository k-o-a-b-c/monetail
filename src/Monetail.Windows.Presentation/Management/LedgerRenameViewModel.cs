using System.Net;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using Monetail.Domain.Ledgers;
using Monetail.Domain.Text;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;

namespace Monetail.Windows.Presentation.Management;

/// <summary>家計簿名変更の入力・行版・保留中要求を、選択した家計簿一つに限定して保持する。</summary>
public sealed partial class LedgerRenameViewModel : ObservableObject
{
    private const string UnknownNotice = "保存結果を確認できませんでした。同じ内容で再試行できます。";
    private const string ConflictNotice = "ほかの操作で更新されています。入力を保持しています。再読込すると未保存の入力を破棄します。";
    private const string CapacityNotice = "送信データ量が上限を超えています。名前を短くしてください。";
    private readonly LedgerChoiceState memberships;
    private string name;
    private string? pendingName;
    private int? rejectedNameBytes;
    private bool denied;
    private bool permissionRejected;

    public LedgerRenameViewModel(LedgerChoiceState memberships, LedgerInfo target)
    {
        this.memberships = memberships;
        Target = target;
        name = target.Name;
        denied = target.Role != LedgerRole.Admin;
        if (memberships.IsRejected(target))
        {
            IsConflicted = true;
            Notice = ConflictNotice;
        }
    }

    public LedgerInfo Target { get; private set; }
    public string Name
    {
        get => name;
        set
        {
            if (IsReadOnly || !SetProperty(ref name, value))
                return;
            if (NameError is not null && SavedText.TryNormalize(value, required: true, out _))
                NameError = null;
            if (rejectedNameBytes.HasValue)
                Notice = IsCapacityBlocked ? CapacityNotice : null;
            OnPropertyChanged(nameof(CanSave));
        }
    }

    [ObservableProperty]
    public partial bool IsConflicted { get; private set; }

    [ObservableProperty]
    public partial bool IsSaving { get; private set; }

    [ObservableProperty]
    public partial bool IsResultUnknown { get; private set; }

    [ObservableProperty]
    public partial bool NeedsPermissionCheck { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotice))]
    public partial string? Notice { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNameError))]
    public partial string? NameError { get; private set; }

    public bool HasNotice => Notice is not null;
    public bool HasNameError => NameError is not null;
    public bool IsReadOnly => IsSaving || denied || NeedsPermissionCheck || IsResultUnknown || IsConflicted;
    public bool CanSave => !IsSaving && !denied && !NeedsPermissionCheck && !IsConflicted && !IsCapacityBlocked;
    public bool CanReload => !IsSaving && !denied && IsConflicted;
    public string SaveLabel => IsResultUnknown || NeedsPermissionCheck ? "再試行" : "保存";
    public string CloseLabel => IsResultUnknown ? "結果未確認のまま閉じる" : denied ? "閉じる" : "キャンセル";

    // 変更可能なJSON本文は名前だけ。UTF-16文字数でなく、エスケープ後の送信量で比較する。
    private bool IsCapacityBlocked => rejectedNameBytes is int limit &&
        (!SavedText.TryNormalize(Name, required: true, out var normalized) || NameBytes(normalized!) >= limit);
    private static int NameBytes(string normalized) => JsonEncodedText.Encode(normalized).EncodedUtf8Bytes.Length;

    // 明示操作の個別GETだけで編集を開き直す。401復帰の権限照合は入力・元版を置き換えない。
    public void ReloadVerified(LedgerInfo verified)
    {
        if (!CanReload)
            return;
        ApplyPermission(verified);
        if (denied || NeedsPermissionCheck)
            return;
        if (memberships.IsRejected(verified))
        {
            ReloadFailed();
            return;
        }
        Target = verified;
        OnPropertyChanged(nameof(Target));
        IsConflicted = false;
        rejectedNameBytes = null;
        Name = verified.Name;
        NameError = null;
        Notice = null;
        NotifyEditor();
    }

    public void ReloadFailed() => Notice = "再読込できませんでした。元の入力を保持しています。";

    public async Task<LedgerList?> SaveAsync(MonetailApiClient api, CancellationToken token = default)
    {
        if (!CanSave)
            return null;
        token.ThrowIfCancellationRequested();
        string normalized;
        try
        {
            normalized = pendingName ?? LedgerCreationDraft.ValidateName(Name);
        }
        catch (FormatException error)
        {
            NameError = error.Message;
            return null;
        }

        IsSaving = true;
        NameError = null;
        NotifyEditor();
        try
        {
            var saved = await api.RenameLedgerAsync(Target, normalized, token);
            token.ThrowIfCancellationRequested();
            pendingName = null;
            IsResultUnknown = false;
            Notice = null;
            return saved;
        }
        catch (LedgerRenameConflictException)
        {
            token.ThrowIfCancellationRequested();
            memberships.RejectRow(Target);
            IsConflicted = true;
            pendingName = null;
            Notice = WithUnknown(ConflictNotice);
            IsResultUnknown = false;
        }
        catch (LedgerRequestException error) when (error.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
        {
            token.ThrowIfCancellationRequested();
            permissionRejected = true;
            NeedsPermissionCheck = true;
            Notice = WithUnknown("対象の家計簿への参加と権限を確認しています。");
            throw;
        }
        catch (LedgerRequestException error)
        {
            token.ThrowIfCancellationRequested();
            if (error.StatusCode == HttpStatusCode.RequestEntityTooLarge)
                rejectedNameBytes = NameBytes(normalized);
            if (error.StatusCode == HttpStatusCode.BadRequest && error.Field == "name" && !IsResultUnknown)
            {
                NameError = "家計簿名を確認してください。";
                Notice = null;
            }
            else
            {
                Notice = WithUnknown(error.StatusCode switch
                {
                    HttpStatusCode.RequestEntityTooLarge => IsResultUnknown ? "送信データ量が上限を超えているため再試行できません。" : CapacityNotice,
                    HttpStatusCode.TooManyRequests => "操作回数の上限に達しました。しばらく待って再試行してください。",
                    HttpStatusCode.ServiceUnavailable => ManagementContext.StoreUnavailable,
                    HttpStatusCode.UnsupportedMediaType => "サーバーが送信形式に対応していません。",
                    _ => "名前変更の要求が受け付けられませんでした。"
                });
            }
        }
        catch (ApiConnectionException)
        {
            token.ThrowIfCancellationRequested();
            MarkUnknown(normalized);
        }
        catch (AuthenticationContextChangedException)
        {
            MarkUnknown(normalized);
            throw;
        }
        catch (OperationCanceledException)
        {
            MarkUnknown(normalized);
            throw;
        }
        finally
        {
            IsSaving = false;
            NotifyEditor();
        }
        return null;
    }

    private string WithUnknown(string message) => IsResultUnknown ? $"前回の保存結果は未確認です。{message}" : message;

    private void MarkUnknown(string normalized)
    {
        pendingName = normalized;
        IsResultUnknown = true;
        Notice = UnknownNotice;
    }

    public void PermissionCheckFailed()
    {
        NeedsPermissionCheck = true;
        Notice = WithUnknown(ManagementContext.PermissionCheckFailure);
        NotifyEditor();
    }

    // Shellで同じ本人・接続先を照合してから、対象個別GETの確定応答を渡す。
    // 権限照合では名称・行版を採用しない。降格が確定した旧操作は昇格後も再開しない。
    public void ApplyPermission(LedgerInfo verified)
    {
        if (verified.LedgerId != Target.LedgerId)
        {
            PermissionCheckFailed();
            return;
        }
        var rejected = permissionRejected;
        permissionRejected = false;
        NeedsPermissionCheck = false;
        denied |= verified.Role != LedgerRole.Admin;
        if (denied)
        {
            pendingName = null;
            IsConflicted = false;
            Notice = WithUnknown("この家計簿を編集する権限がありません。");
        }
        else if (IsCapacityBlocked)
        {
            Notice = WithUnknown(IsResultUnknown ? "送信データ量が上限を超えているため再試行できません。" : CapacityNotice);
        }
        else if (IsResultUnknown)
        {
            Notice = rejected ? "前回の保存結果は未確認です。再試行は拒否されましたが、現在の編集権限を確認しました。同じ内容で再試行できます。" : UnknownNotice;
        }
        else if (IsConflicted)
        {
            Notice = ConflictNotice;
        }
        else
        {
            Notice = rejected ? "名前変更は拒否されました。現在の編集権限を確認しました。" : "家計簿名の入力を復元しました。";
        }
        NotifyEditor();
    }

    private void NotifyEditor()
    {
        OnPropertyChanged(nameof(CanSave));
        OnPropertyChanged(nameof(CanReload));
        OnPropertyChanged(nameof(IsReadOnly));
        OnPropertyChanged(nameof(SaveLabel));
        OnPropertyChanged(nameof(CloseLabel));
    }
}
