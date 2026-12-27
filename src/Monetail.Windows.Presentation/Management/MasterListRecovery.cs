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
    public void RequireTargetCheck(Guid id)
    {
        CheckingTarget = true;
        staleRows.Add(id);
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

    public async Task ReadTargetAsync<T>(Func<bool> current, Func<bool> permitted, Func<Task<T>> read,
        Action<T> apply, Action<string> failed, CancellationToken token)
    {
        if (!CheckingTarget || !current() || !permitted()) return;
        try
        {
            var list = await read();
            token.ThrowIfCancellationRequested();
            if (!current() || !CheckingTarget || !permitted()) return;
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

    public void AcceptList()
    {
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
