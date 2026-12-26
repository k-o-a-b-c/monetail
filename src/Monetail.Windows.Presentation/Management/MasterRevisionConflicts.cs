namespace Monetail.Windows.Presentation.Management;

/// <summary>競合中の操作と、その操作の元になった一覧の鮮度を管理する。版の履歴は持たない。</summary>
internal sealed class MasterRevisionConflicts
{
    internal const string Notice = "ほかの操作で変更されています。再読込すると、編集中の並び順を破棄して最新の順序に戻します。";
    internal const string AccessLost = "現在の権限ではこの操作を続けられません。入力を保持しています。";
    public bool Active { get; private set; }
    public bool NeedsFreshList { get; private set; }

    private long targetGeneration;
    public void ChangeTarget()
    {
        targetGeneration++;
        Active = false;
    }

    public Func<bool> CaptureTarget(ManagementContext context)
    {
        var generation = targetGeneration;
        var api = context.Api;
        var token = context.Token;
        return () => generation == targetGeneration && ReferenceEquals(api, context.Api) &&
            !token.IsCancellationRequested && !context.IsDisposed && !context.IsSuspended;
    }

    public void Reject() => Active = NeedsFreshList = true;
    public void AcceptList() => NeedsFreshList = false;

    public async Task<bool> RefreshListAsync(ManagementContext context, Func<CancellationToken, Func<bool>, Task> read)
    {
        var current = CaptureTarget(context);
        await read(context.Token, current);
        return current() && !NeedsFreshList && context.CanOperate;
    }
}
