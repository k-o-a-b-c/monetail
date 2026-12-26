namespace Monetail.Windows.Presentation.Management;

/// <summary>再表示しても、競合が確定した対象と版の組では書き込まない。</summary>
internal sealed class MasterRevisionConflicts
{
    internal const string Notice = "ほかの操作で変更されています。再読込すると、編集中の並び順を破棄して最新の順序に戻します。";
    internal const string AccessLost = "現在の権限ではこの操作を続けられません。入力を保持しています。";
    internal const string Stale = "最新の版を確認できませんでした。入力を保持しています。もう一度再読込してください。";
    private readonly HashSet<(Guid Id, Guid Revision)> rows = [];
    private readonly HashSet<(Guid Scope, Guid Revision)> orders = [];

    private long targetGeneration;
    public void ChangeTarget() => targetGeneration++;

    public Func<bool> CaptureTarget(ManagementContext context)
    {
        var generation = targetGeneration;
        var api = context.Api;
        var token = context.Token;
        return () => generation == targetGeneration && ReferenceEquals(api, context.Api) &&
            !token.IsCancellationRequested && !context.IsDisposed && !context.IsSuspended;
    }

    public void RejectRow(Guid id, Guid revision) => rows.Add((id, revision));
    public void RejectOrder(Guid owner, Guid revision) => orders.Add((owner, revision));
    public bool RowBlocked(Guid id, Guid revision) => rows.Contains((id, revision));
    public bool OrderBlocked(Guid owner, Guid revision) => orders.Contains((owner, revision));
}
