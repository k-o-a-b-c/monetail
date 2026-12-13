using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Transport;

namespace Monetail.Windows.Client.Ledgers;

/// <summary>接続先/認証セッション内で共有する全履歴。期限・ディスク保存・暗黙の再取得はない。</summary>
internal sealed class TaxRateHistoryCache
{
    private readonly object gate = new();
    private long generation;
    private bool ended;
    private TaxRatesInfo? value;
    private Task<TaxRatesInfo>? pending;
    public TaxRatesInfo? Current { get { lock (gate) return value; } }
    public void Clear()
    {
        lock (gate)
            InvalidateLocked();
    }

    internal void End()
    {
        lock (gate)
        {
            ended = true;
            InvalidateLocked();
        }
    }

    private void InvalidateLocked()
    {
        generation++;
        value = null;
        pending = null;
    }

    public Task<TaxRatesInfo> GetAsync(Func<CancellationToken, Task<TaxRatesInfo>> load, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested(); long epoch; TaskCompletionSource<TaxRatesInfo> completion;
        lock (gate)
        {
            if (ended) throw new AuthenticationContextChangedException();
            if (value is not null) return Task.FromResult(value);
            if (pending is not null) return pending.WaitAsync(token);
            epoch = generation; completion = new(TaskCreationOptions.RunContinuationsAsynchronously); pending = completion.Task;
        }
        _ = Load(); return completion.Task;
        async Task Load()
        {
            try
            {
                var loaded = await load(token);
                lock (gate)
                {
                    if (generation != epoch) throw new AuthenticationContextChangedException();
                    value = loaded; pending = null;
                    completion.TrySetResult(loaded);
                }
            }
            catch (OperationCanceledException) { Reset(); completion.TrySetCanceled(token); }
            catch (Exception error) { Reset(); completion.TrySetException(error); }
            void Reset() { lock (gate) if (generation == epoch) pending = null; }
        }
    }
}
