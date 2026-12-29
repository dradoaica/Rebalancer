using Rebalancer.Core;
using System;
using System.Diagnostics;

namespace Rebalancer.LeaseCoordination.Store;

/// <summary>
///     When this node last had contact with the store, and the gate its role runs handlers through (ADR-0049). Two
///     thirds of the expiry after the last contact the client loop declares it lost and stops the handlers itself; from
///     then on the role, which may still hang in a store call, can no longer run one.
/// </summary>
internal sealed class StoreContact
{
    private readonly object gate = new();
    private long confirmedAt;
    private TimeSpan expiry;
    private bool handlersRunning;
    private bool lost;

    /// <summary>
    ///     A call that keeps this node live succeeded. <paramref name="startedAt" /> is the <see cref="Stopwatch" />
    ///     timestamp from before the call, which is never later than the time the store recorded.
    /// </summary>
    public void Confirm(long startedAt, TimeSpan expiryPeriod)
    {
        lock (gate)
        {
            confirmedAt = startedAt;
            expiry = expiryPeriod;
        }
    }

    /// <summary>
    ///     True, once and for all until <see cref="Reset" />, when the last contact is too long ago. Never while a
    ///     handler runs: no keep-alive is sent then, so its age says nothing about the store.
    /// </summary>
    public bool TryDeclareLost()
    {
        lock (gate)
        {
            if (!handlersRunning && expiry > TimeSpan.Zero && Stopwatch.GetElapsedTime(confirmedAt) > expiry * 2 / 3)
            {
                lost = true;
            }

            return lost;
        }
    }

    /// <summary>Runs handlers for the role.</summary>
    /// <exception cref="RebalancerException">Contact was declared lost, so the handlers are no longer the role's to run.</exception>
    public void RunHandlers(Action handlers)
    {
        lock (gate)
        {
            if (lost)
            {
                throw new RebalancerException(
                    "Contact with the store was lost; the role ends without running handlers"
                );
            }

            handlersRunning = true;
        }

        try
        {
            handlers();
        }
        finally
        {
            lock (gate)
            {
                handlersRunning = false;
                confirmedAt = Stopwatch.GetTimestamp(); // a slow handler leaves the next tick time for its keep-alive
            }
        }
    }

    /// <summary>For a new start of the client loop, after the previous role ended.</summary>
    public void Reset()
    {
        lock (gate)
        {
            lost = false;
            expiry = TimeSpan.Zero;
        }
    }
}
