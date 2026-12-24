using System.Collections.Concurrent;

namespace SteamStation.Engine;

/// <summary>Runs all of the engine's own code on one thread, so its state needs no locks; awaited work continues there.</summary>
internal sealed class EngineLoop(Action<Exception> unhandled) : SynchronizationContext
{
    private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = [];

    public override void Post(SendOrPostCallback d, object? state)
    {
        // Late callbacks have nothing left to run on once the engine has stopped.
        try { _queue.Add((d, state)); }
        catch (InvalidOperationException) { }
    }

    public void Post(Action action) => Post(static state => ((Action)state!)(), action);

    public override void Send(SendOrPostCallback d, object? state) => throw new NotSupportedException();

    public void Run(Func<Task> main)
    {
        SetSynchronizationContext(this);
        Task task = main();
        task.ContinueWith(_ => _queue.CompleteAdding(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        foreach ((SendOrPostCallback callback, object? state) in _queue.GetConsumingEnumerable())
        {
            try { callback(state); }
            catch (Exception exception) { unhandled(exception); }
        }
        task.GetAwaiter().GetResult();
    }
}
