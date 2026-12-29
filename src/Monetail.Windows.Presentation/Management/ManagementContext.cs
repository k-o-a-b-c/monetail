using Monetail.Domain.Ledgers;
using Monetail.Windows.Authentication;
using CommunityToolkit.Mvvm.ComponentModel;
using Monetail.Windows.Client.Transport;

namespace Monetail.Windows.Presentation.Management;
/// <summary>管理機能が共有する本人・家計簿とAPI権限の表示用コンテキスト。画面は保持しない。</summary>
public sealed partial class ManagementContext : ObservableObject, IDisposable
{
    private readonly Func<Func<Task>, Action<string>?, Task> execute;
    private CancellationTokenSource? lifetime;
    public ManagementContext(MonetailApiClient api, Guid ledgerId, string ledgerName, Guid accountId, string origin, Func<Func<Task>, Action<string>?, Task> execute, CancellationToken token = default)
    {
        LedgerId = ledgerId;
        LedgerName = ledgerName;
        AccountId = accountId;
        Origin = origin;
        this.execute = execute;
        lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        Api = api;
    }

    public Guid LedgerId { get; }
    [ObservableProperty]
    public partial string LedgerName { get; private set; }

    public void ObserveLedgerName(LedgerInfo ledger)
    {
        if (ledger.LedgerId == LedgerId)
            LedgerName = ledger.Name;
    }
    public Guid AccountId { get; }
    public string Origin { get; }
    public MonetailApiClient Api { get; private set; }
    public CancellationToken Token => lifetime?.Token ?? new CancellationToken(true);
    public bool IsDisposed => lifetime is null;
    public bool CanOperate => !IsBusy && !IsSuspended && !IsDisposed && Permissions?.CurrentRole is not null;

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial bool IsSuspended { get; set; }

    public bool CanRetryPermissionCheck => !IsBusy && !IsSuspended && !IsDisposed && Permissions is null;
    public const string PermissionCheckFailure = "家計簿への参加状態と権限を確認できませんでした。";

    public Task RetryPermissionCheckAsync(Action<string> failed) => CanRetryPermissionCheck
        ? RunAsync(async () => { await Api.GetLedgerAsync(LedgerId, Token); }, _ => failed(PermissionCheckFailure))
        : Task.CompletedTask;

    public PeoplePermissions? Permissions => Api.LedgerPermissions(LedgerId);

    public Task RunAsync(Func<Task> action, Action<string>? failed = null) => IsDisposed ? Task.CompletedTask : execute(action, failed);

    public void RefreshPermissions() => OnPropertyChanged(nameof(Permissions));

    public void Rebind(MonetailApiClient api)
    {
        Api = api;
        RefreshPermissions();
    }

    internal const string StoreUnavailable = "サーバーが一時的に利用できません。";
    private const string UnknownCreation = "保存結果を確認できませんでした。";
    public const string LostCreationReplayPermission = UnknownCreation + "現在の権限では再試行できません";

    internal static string? MasterOperationNotice(bool uncertain, string? reason) =>
        !uncertain ? reason : reason is null ? UnknownCreation : UnknownCreation + " " + reason;

    internal static bool CanReplayCreation(PeoplePermissions? permission, Guid? owner = null) =>
        owner is Guid id
            ? LedgerWriteRules.CanWriteForPaymentOwner(permission?.CurrentRole, permission?.MyPersonId, id)
            : permission?.CurrentRole == LedgerRole.Admin;

    internal Task RunEditorSaveAsync(Func<Task> action, Action<string> failed, Action? markCreationUncertain) =>
        RunAsync(async () =>
        {
            try
            {
                await action();
            }
            catch (AuthenticationContextChangedException) when (markCreationUncertain is not null)
            {
                markCreationUncertain();
                throw;
            }
            catch (ApiConnectionException) when (markCreationUncertain is not null)
            {
                markCreationUncertain();
                failed("元の要求を保持しています。");
            }
        }, failed);

    public Task ReadAsync(Func<Task> action, CancellationToken token, Action<string> failed) => RunAsync(async () =>
    {
        try
        {
            if (Permissions is null)
                await Api.GetLedgerAsync(LedgerId, token);
            await action();
        }
        catch (Exception error) when (token.IsCancellationRequested && error is OperationCanceledException or AuthenticationRejectedException or AuthenticationContextChangedException)
        {
            // 通常の認証失効はWindowへ渡し、破棄済み読取の応答だけを無効化する。
        }
    }, message =>
    {
        if (!token.IsCancellationRequested)
            failed(message);
    });
    public void Dispose()
    {
        var current = lifetime;
        lifetime = null;
        current?.Cancel();
        current?.Dispose();
    }
}
