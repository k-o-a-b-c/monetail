using Monetail.Windows.Authentication;
using CommunityToolkit.Mvvm.ComponentModel;
using Monetail.Windows.Client.Transport;

namespace Monetail.Windows.Presentation.Management;
/// <summary>管理機能が共有する本人・家計簿とAPI権限の表示用コンテキスト。画面は保持しない。</summary>
public sealed partial class ManagementContext : ObservableObject, IDisposable
{
    private readonly Func<Func<Task>, Action<string>?, Task> execute;
    private CancellationTokenSource? lifetime;
    public ManagementContext(MonetailApiClient api, LedgerInfo ledger, Guid accountId, string origin, Func<Func<Task>, Action<string>?, Task> execute, CancellationToken token = default)
    {
        Ledger = ledger;
        AccountId = accountId;
        Origin = origin;
        this.execute = execute;
        lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        Permissions = new(ledger.Role, ledger.MyPersonId);
        Api = api;
    }

    public LedgerInfo Ledger { get; private set; }
    public Guid AccountId { get; }
    public string Origin { get; }
    public MonetailApiClient Api { get; private set; }
    public CancellationToken Token => lifetime?.Token ?? new CancellationToken(true);
    public bool IsDisposed => lifetime is null;
    public bool CanOperate => !IsBusy && !IsSuspended && !IsDisposed;

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial bool IsSuspended { get; set; }

    [ObservableProperty]
    public partial PeoplePermissions Permissions { get; set; }

    public Task RunAsync(Func<Task> action, Action<string>? failed = null) => IsDisposed ? Task.CompletedTask : execute(action, failed);
    public void ApplyPermissions(PeoplePermissions? permission)
    {
        if (!IsDisposed && permission is not null)
            Permissions = permission;
    }

    public void Rebind(LedgerInfo ledger, MonetailApiClient api)
    {
        Ledger = ledger;
        Api = api;
        Permissions = new(ledger.Role, ledger.MyPersonId);
    }

    internal const string LostCreationReplayPermission = "保存結果を確認できませんでした。現在の権限では再試行できません";

    internal static bool CanReplayCreation(PeoplePermissions? permission, Guid? owner = null) =>
        permission?.CurrentRole == "Admin" || owner is Guid id && permission?.CurrentRole == "Editor" && permission.MyPersonId == id;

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
                failed("保存結果を確認できませんでした。同じ要求で再試行してください。");
            }
        }, failed);

    public Task ReadAsync(Func<Task> action, CancellationToken token, Action<string> failed) => RunAsync(async () =>
    {
        try
        {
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
