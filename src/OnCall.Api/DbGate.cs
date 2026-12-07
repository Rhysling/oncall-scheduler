namespace OnCall.Api;

/// <summary>
/// Keeps API requests out of oncall.db while a snapshot is restored. Ordinary requests enter shared (any number at
/// once); a restore enters alone: it waits for the requests already running (a solve can take two minutes) and holds
/// new ones back until it is done.
/// </summary>
public sealed class DbGate
{
    /// <summary>How long a restore waits for running requests before giving up.</summary>
    public static readonly TimeSpan ExclusiveTimeout = TimeSpan.FromSeconds(150);

    private readonly SemaphoreSlim entry = new(1, 1);
    private int running;

    public async Task<IDisposable> EnterShared(CancellationToken cancel)
    {
        await entry.WaitAsync(cancel);
        Interlocked.Increment(ref running);
        entry.Release();
        return new Releaser(() => Interlocked.Decrement(ref running));
    }

    public async Task<IDisposable> EnterExclusive(TimeSpan timeout, CancellationToken cancel)
    {
        var deadline = DateTime.UtcNow + timeout;
        if (!await entry.WaitAsync(timeout, cancel)) throw Busy();
        try
        {
            while (Volatile.Read(ref running) > 0)
            {
                if (DateTime.UtcNow > deadline) throw Busy();
                await Task.Delay(25, cancel);
            }
        }
        catch
        {
            entry.Release();
            throw;
        }
        return new Releaser(() => entry.Release());
    }

    private static InvalidOperationException Busy() =>
        new("Other requests (perhaps a schedule being generated) are still running. Try again in a moment.");

    /// <summary>Applies the gate to /api requests that use oncall.db: all but /api/auth and /api/db.</summary>
    public static async Task Middleware(HttpContext http, Func<Task> next)
    {
        var path = http.Request.Path;
        if (!path.StartsWithSegments("/api") || path.StartsWithSegments("/api/auth") || path.StartsWithSegments("/api/db"))
        {
            await next();
            return;
        }
        using (await http.RequestServices.GetRequiredService<DbGate>().EnterShared(http.RequestAborted))
            await next();
    }

    private sealed class Releaser(Action release) : IDisposable
    {
        private int done;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref done, 1) == 0) release();
        }
    }
}
