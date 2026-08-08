namespace SteamStation.Core;

public sealed class ApplicationLifetime : IDisposable
{
    private readonly CancellationTokenSource _stopping = new();
    private int _stopRequested;

    public CancellationToken Stopping => _stopping.Token;
    public bool IsStopping => Volatile.Read(ref _stopRequested) != 0;

    public async Task StopAsync(Func<CancellationToken, Task>? cleanup = null, TimeSpan? timeout = null)
    {
        if (Interlocked.Exchange(ref _stopRequested, 1) != 0)
            return;

        _stopping.Cancel();
        if (cleanup is null)
            return;

        using var deadline = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(3));
        try
        {
            await cleanup(deadline.Token).WaitAsync(deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
        }
    }

    public void Dispose() => _stopping.Dispose();
}
