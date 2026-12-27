using Monetail.Windows.Authentication;

namespace Monetail.Windows.Presentation.Management;

/// <summary>競合中・対象確認中の操作と、表示中の一覧で再取得が必要な行・順序を管理する。版の履歴は持たない。</summary>
internal sealed class MasterListRecovery
{
    internal const string Notice = "ほかの操作で変更されています。再読込すると、編集中の並び順を破棄して最新の順序に戻します。";
    internal const string AccessLost = "現在の権限ではこの操作を続けられません。入力を保持しています。";
    public bool HasConflict { get; private set; }
    public bool CheckingTarget { get; private set; }
    private readonly HashSet<Guid> staleRows = [];
    private readonly HashSet<Guid> staleOrders = [];

    public bool NeedsFreshRow(Guid id) => staleRows.Contains(id);
    public bool NeedsFreshOrder(Guid owner = default) => staleOrders.Contains(owner);

    // 対象404は削除による順序変更もあり得る。編集の寿命とは分け、対象の一覧を読み直すまで保持する。
    private readonly Dictionary<Guid, (Guid OrderScope, Func<bool> Permitted)> uncheckedTargets = [];
    private readonly HashSet<Guid> uncheckedOrders = [];
    public bool HasOrderCheck => uncheckedOrders.Count != 0;
    public bool CheckingOrder(Guid scope) => uncheckedOrders.Contains(scope);
    public void RequireOrderCheck(Guid scope) => uncheckedOrders.Add(scope);
    public void AcceptOrderLists() => uncheckedOrders.Clear();
    public bool HasListRetry => uncheckedTargets.Count != 0 || HasOrderCheck;
    public bool BlocksRow(Guid id) => uncheckedTargets.ContainsKey(id);
    public bool BlocksOrder(Guid scope = default) => CheckingOrder(scope) || uncheckedTargets.Values.Any(target => target.OrderScope == scope);
    public bool CanReadPendingList => uncheckedTargets.Values.Any(target => target.Permitted());
    public const string PendingListNotice = "対象の一覧を確認できていません。再試行してください。";

    private long targetGeneration;
    public void ChangeTarget()
    {
        targetGeneration++;
        HasConflict = false;
        CheckingTarget = false;
    }

    public Func<bool> CaptureTarget(ManagementContext context, bool resuming = false)
    {
        var generation = targetGeneration;
        var api = context.Api;
        var token = context.Token;
        return () => generation == targetGeneration && ReferenceEquals(api, context.Api) &&
            !token.IsCancellationRequested && !context.IsDisposed && context.IsSuspended == resuming;
    }

    // 正規の404は直後の権限確認より先に記録する。閉じても古い表示行からの再送を許さない。
    public void RequireTargetCheck(Guid id, Guid scope, Func<bool> permitted)
    {
        CheckingTarget = true;
        uncheckedTargets[id] = (scope, permitted);
    }

    public Task RetryTargetAsync(ManagementContext context, Func<CancellationToken, Task> read, Action<string> failed)
    {
        var current = CaptureTarget(context);
        var token = context.Token;
        return context.ReadAsync(() => current() ? read(token) : Task.CompletedTask, token,
            message =>
            {
                if (current()) failed(context.Permissions is null ? ManagementContext.PermissionCheckFailure : message);
            });
    }

    public Task RetryListAsync<T>(ManagementContext context, Func<CancellationToken, Task<T>> read,
        Action<T> apply, Action<string> failed) =>
        RetryTargetAsync(context, token =>
        {
            if (!CanReadPendingList)
            {
                failed("現在の権限では対象を確認できません。");
                return Task.CompletedTask;
            }
            return ReadTargetAsync(CaptureTarget(context), () => CanReadPendingList, () => read(token), apply, failed, token);
        }, failed);

    public async Task ReadTargetAsync<T>(Func<bool> current, Func<bool> permitted, Func<Task<T>> read,
        Action<T> apply, Action<string> failed, CancellationToken token)
    {
        if (!HasListRetry || !current() || !permitted()) return;
        try
        {
            var list = await read();
            token.ThrowIfCancellationRequested();
            if (!current() || !HasListRetry || !permitted()) return;
            apply(list);
            CheckingTarget = false;
        }
        catch (Exception error) when (error is ApiConnectionException or
            (DefiniteApiResponseException and not AuthenticationRejectedException))
        {
            if (current() && !token.IsCancellationRequested && permitted())
                failed("対象の一覧を取得できませんでした。再試行してください。");
        }
    }

    public void RejectRow(Guid id)
    {
        staleRows.Add(id);
        HasConflict = true;
    }

    public void RejectOrder(Guid owner = default)
    {
        staleOrders.Add(owner);
        HasConflict = true;
    }

    public void AcceptList(bool fromRead)
    {
        if (fromRead) uncheckedTargets.Clear();
        staleRows.Clear();
        staleOrders.Clear();
    }

    public async Task<bool> RefreshListAsync(ManagementContext context, Func<CancellationToken, Func<bool>, Task> read)
    {
        var current = CaptureTarget(context);
        await read(context.Token, current);
        return current() && staleRows.Count == 0 && staleOrders.Count == 0 && context.CanOperate;
    }
}
