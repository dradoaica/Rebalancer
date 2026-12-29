using Rebalancer.LeaseCoordination.Clients;

namespace Rebalancer.IntegrationTests;

/// <summary>
///     Freezes one node's coordination: while paused, every call it makes to the store (lease, client and resource
///     services) waits, as it would during a GC pause or VM freeze. Calls already in flight complete. The node's own
///     threads and resource handlers keep running, which a real process pause would also freeze; so the node stops its
///     handlers while paused, as one that lost its store does (ADR-0049). It can also make the node's next keep-alive
///     fail, as a store error the node recovers from (PRB-0005).
/// </summary>
internal sealed class NodePause
{
    private readonly object sync = new();
    private int failNextKeepAlive;
    private string? pauseAfter;
    private bool resumed;
    private TaskCompletionSource running = Completed();

    public bool HasResumed
    {
        get
        {
            lock (sync)
            {
                return resumed;
            }
        }
    }

    /// <summary>Reads this node's record from the store, also while the node is paused.</summary>
    public Func<Task<Client>>? ReadRecordAsync { get; set; }

    /// <summary>Raised when the node stalls; a <see cref="ProcessingMonitor" /> follows it (US-0024).</summary>
    public event Action? Paused;

    /// <summary>Raised when the node runs again.</summary>
    public event Action? Resumed;

    public void Pause()
    {
        lock (sync)
        {
            running = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        Paused?.Invoke();
    }

    public void Resume()
    {
        lock (sync)
        {
            resumed = true;
            running.TrySetResult();
        }

        Resumed?.Invoke();
    }

    /// <summary>
    ///     Stalls the node right after its next successful store call named <paramref name="operation" /> (e.g.
    ///     <c>StopActivityAsync</c>: a coordinator then stalls at its stop barrier; <c>StartActivityAsync</c>: right after it
    ///     granted), as a GC pause at that point would (ADR-0026).
    /// </summary>
    public void PauseAfterNext(string operation)
    {
        lock (sync)
        {
            pauseAfter = operation;
        }
    }

    /// <summary>Called by the pausable services after a store call; pauses here if <see cref="PauseAfterNext" /> asked.</summary>
    public void After(string operation, bool succeeded)
    {
        lock (sync)
        {
            if (!succeeded || pauseAfter != operation)
            {
                return;
            }

            pauseAfter = null;
        }

        Pause();
    }

    /// <summary>Waits while paused.</summary>
    public async Task WaitWhilePausedAsync()
    {
        Task gate;
        lock (sync)
        {
            gate = running.Task;
        }

        await gate;
    }

    /// <summary>Makes the node's next keep-alive throw, once.</summary>
    public void FailNextKeepAlive() => Interlocked.Exchange(ref failNextKeepAlive, 1);

    /// <summary>Throws if <see cref="FailNextKeepAlive" /> was requested and has not been used yet.</summary>
    public void ThrowIfKeepAliveFailureRequested()
    {
        if (Interlocked.Exchange(ref failNextKeepAlive, 0) == 1)
        {
            throw new InvalidOperationException("Injected store error");
        }
    }

    private static TaskCompletionSource Completed()
    {
        var tcs = new TaskCompletionSource();
        tcs.SetResult();
        return tcs;
    }
}
