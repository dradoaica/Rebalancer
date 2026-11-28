namespace Rebalancer.Core;

/// <summary>Describes the current state of the client</summary>
public enum ClientState
{
    // ADR-0045 (7.0): NoProvider (0) was removed; the other values are explicit and unchanged, because enum values are
    // compiled into callers, so a host built against 6.x reads the same states. 0 is no longer a named state.

    /// <summary>Created but not started</summary>
    NotStarted = 1,

    /// <summary>Started and wait for an assignment of resources</summary>
    PendingAssignment = 2,

    /// <summary>The client has started and has been assigned resources</summary>
    Assigned = 3,

    /// <summary>The client has been stopped in a controlled way.</summary>
    Stopped = 4,

    /// <summary>The client aborted due to an unrecoverable error. It is no longer participating in the resource group.</summary>
    Aborted = 5,
}
