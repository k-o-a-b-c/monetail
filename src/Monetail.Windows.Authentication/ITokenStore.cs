using System.Runtime.CompilerServices;

namespace Monetail.Windows.Authentication;

internal interface ITokenStore
{
    TokenSet? Load(ApiEndpoint endpoint);

    // 排他の内外で読み取れる。破損を検出しても、この読取自体はファイルを変更しない。
    TokenSet? Load(ApiEndpoint endpoint, out bool corrupt)
    {
        corrupt = false;
        return Load(endpoint);
    }

    // 保存値を変更する間は、同じ保存先のすべての操作がこの排他を共有する。
    ValueTask<IDisposable> AcquireAsync(CancellationToken token) => MemoryTokenStoreGate.AcquireAsync(this, token);
    IDisposable? TryAcquire() => MemoryTokenStoreGate.TryAcquire(this);
    object? ReadStamp(ApiEndpoint endpoint) => Load(endpoint);
    // 呼び出し元が保存先の排他を保持しているときだけ修復する。
    internal static TokenSet? LoadAndRepair(ITokenStore store, ApiEndpoint endpoint)
    {
        var current = store.Load(endpoint, out var corrupt);
        if (corrupt) store.Clear();
        return current;
    }

    void Save(ApiEndpoint endpoint, TokenSet tokens);
    void Clear();
}

// インメモリ実装はストアの実体単位で排他する。ファイル実装はOSの排他を使用する。
internal static class MemoryTokenStoreGate
{
    private static readonly ConditionalWeakTable<ITokenStore, SemaphoreSlim> Gates = new();

    private static SemaphoreSlim Get(ITokenStore store) => Gates.GetValue(store, _ => new(1, 1));

    public static async ValueTask<IDisposable> AcquireAsync(ITokenStore store, CancellationToken token)
    {
        var gate = Get(store);
        await gate.WaitAsync(token).ConfigureAwait(false);
        return new Lease(gate);
    }

    public static IDisposable? TryAcquire(ITokenStore store)
    {
        var gate = Get(store);
        return gate.Wait(0) ? new Lease(gate) : null;
    }

    private sealed class Lease(SemaphoreSlim gate) : IDisposable
    {
        private SemaphoreSlim? held = gate;
        public void Dispose() => Interlocked.Exchange(ref held, null)?.Release();
    }
}
