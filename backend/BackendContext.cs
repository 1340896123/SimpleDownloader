using System.Collections.Concurrent;

namespace SimpleDownloader;

// A single owner for queue mutations, RPC calls and progress callbacks. No UI framework dependency.
internal sealed class BackendContext : SynchronizationContext
{
    private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> callbacks = new();

    public override void Post(SendOrPostCallback callback, object? state) => callbacks.Add((callback, state));

    public static int Run(Func<Task> action)
    {
        var previous = Current;
        var owner = new BackendContext();
        using var context = owner.callbacks;
        SetSynchronizationContext(owner);
        try
        {
            var task = action();
            _ = task.ContinueWith(_ => context.CompleteAdding(), TaskScheduler.Default);
            foreach (var (callback, state) in context.GetConsumingEnumerable()) callback(state);
            task.GetAwaiter().GetResult();
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
        finally { SetSynchronizationContext(previous); }
    }

    private BackendContext() { }
}
