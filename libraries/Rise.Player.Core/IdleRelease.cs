namespace Rise.App.Player;

/// <summary>
/// Decides when something expensive to keep may be let go: once nothing uses it, and it has stayed unused for a while.
/// Safe to call from any thread.
/// </summary>
public sealed class IdleRelease : IDisposable
{
    private readonly Lock gate = new();
    private readonly TimeSpan delay;
    private readonly Timer timer;
    private int users;
    private bool disposed;

    /// <param name="delay">How long it must stay unused.</param>
    /// <param name="release">Runs on a background thread. It should let go inside <see cref="TryRelease"/>.</param>
    public IdleRelease(TimeSpan delay, Action release)
    {
        this.delay = delay;
        timer = new Timer(_ => release());
    }

    /// <summary>Marks it as used until the returned value is disposed, after which the wait starts again.</summary>
    public IDisposable Use()
    {
        lock (gate)
        {
            users++;
            if (!disposed) timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
        return new Usage(this);
    }

    /// <summary>Starts the wait again, unless it is in use.</summary>
    public void Restart()
    {
        lock (gate)
            if (users == 0 && !disposed) timer.Change(delay, Timeout.InfiniteTimeSpan);
    }

    /// <summary>
    /// Runs <paramref name="release"/> if nothing is using it. A use that begins meanwhile waits, so it never starts on
    /// something half let go.
    /// </summary>
    public bool TryRelease(Action release)
    {
        lock (gate)
        {
            if (users > 0 || disposed) return false;
            release();
            return true;
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            timer.Dispose();
        }
    }

    private sealed class Usage(IdleRelease owner) : IDisposable
    {
        private int ended;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref ended, 1) != 0) return;
            lock (owner.gate) owner.users--;
            owner.Restart();
        }
    }
}
