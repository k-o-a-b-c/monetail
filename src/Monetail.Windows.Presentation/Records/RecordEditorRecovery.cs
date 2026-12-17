namespace Monetail.Windows.Presentation.Records;

// 編集ごとの復帰読取を所有する。共有マスタ通信の寿命は業務Clientが管理する。
internal sealed class RecordEditorRecovery
{
    internal enum Phase { Ready, Login, Loading, Failed }

    private CancellationTokenSource? read;
    public Phase State { get; set; }
    public long Version { get; private set; }

    public CancellationTokenSource? Begin(CancellationToken token)
    {
        if (read is not null || token.IsCancellationRequested)
            return null;
        State = Phase.Loading;
        Version++;
        return read = CancellationTokenSource.CreateLinkedTokenSource(token);
    }

    public bool IsCurrent(CancellationTokenSource attempt) => ReferenceEquals(read, attempt) && !attempt.IsCancellationRequested;

    public bool Finish(CancellationTokenSource attempt)
    {
        if (!ReferenceEquals(read, attempt))
            return false;
        read = null;
        return !attempt.IsCancellationRequested;
    }

    public void Cancel(Phase state)
    {
        State = state;
        Version++;
        var previous = read;
        read = null;
        previous?.Cancel();
    }
}
