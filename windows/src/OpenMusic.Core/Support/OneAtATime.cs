namespace OpenMusic.Core.Support;

/// <summary>Work that runs once at a time for each key. Asked again meanwhile, it runs once more after that when it has to
/// (something changed), however the run under way ended. Single-threaded: one thread or one dispatcher.</summary>
public sealed class OneAtATime<TKey> where TKey : notnull
{
    private readonly HashSet<TKey> _running = [], _again = [];

    /// <param name="mustRun">While another run is under way: run again after it. False: that one is enough.</param>
    /// <param name="work">Gets whether this run has to be (the first one's <paramref name="mustRun"/>, or asked for
    /// meanwhile).</param>
    public async Task RunAsync(TKey key, bool mustRun, Func<bool, Task> work)
    {
        if (!_running.Add(key))
        {
            if (mustRun) _again.Add(key);
            return;
        }
        try
        {
            for (; ; mustRun = true)
            {
                try
                {
                    await work(mustRun);
                }
                catch when (_again.Remove(key))
                {
                    continue;
                }
                if (!_again.Remove(key)) return;
            }
        }
        finally
        {
            _running.Remove(key);
        }
    }
}
