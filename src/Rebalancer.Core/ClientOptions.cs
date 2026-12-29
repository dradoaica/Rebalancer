using System;

namespace Rebalancer.Core;

/// <summary>Options that control how the client behaves</summary>
public class ClientOptions
{
    /// <summary>If an internal error happens, whether or not to try to recover from it.</summary>
    public bool AutoRecoveryOnError { get; set; }

    /// <summary>The time delay to use when recovering from an error</summary>
    public TimeSpan RestartDelay { get; set; }

    /// <summary>
    ///     Adds a delay before invoking the OnAssignment event handler. This can be useful when it is hard to guarantee
    ///     that a previous assignment has been fully unassigned. An example is RabbitMQ. In the case of a network partition
    ///     and the client has been unable to explicitly close the connection. The broker will not detect that the connection
    ///     is broken until the keep alive timeout has been reached, which is 60 seconds by default. Rebalancing may be
    ///     triggered after only 20 seconds. In this case the broker holds onto the in-flight messages of the dead connection,
    ///     while sending new messages to the new connection. Once the original connection has finally been detected as broken,
    ///     the in-slight messages are redelivered to the new connection, making message delivery out-of-order. This problem
    ///     can be avoided by adding an OnAssignmentDelay that is longer than the keep alive timeout.
    /// </summary>
    /// <remarks>
    ///     The delay runs once per assignment, from the moment the node sees it until its OnAssignment handlers run; the
    ///     node keeps sending keep-alives and answering stop requests meanwhile. A stop within the delay cancels the pending
    ///     start, and a different assignment starts the delay again (PRB-0007). Until then the client reports
    ///     PendingAssignment.
    /// </remarks>
    public TimeSpan OnAssignmentDelay { get; set; }

    /// <summary>
    ///     How long a client record may go without a keep-alive before the coordinator deletes it (ADR-0014). A node
    ///     whose record was deleted stops its local activity and registers again. When null, 10 times the keep-alive expiry
    ///     period of the resource group is used. A shorter time than the expiry period counts as the expiry period: before
    ///     that a node is still live.
    /// </summary>
    public TimeSpan? ClientRecordRetention { get; set; }

    // ADR-0038: Task.Delay treats -1 ms as infinite, so a negative delay would hang or fail far from its cause
    internal static void Validate(ClientOptions clientOptions)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(clientOptions.RestartDelay, TimeSpan.Zero, nameof(RestartDelay));
        ArgumentOutOfRangeException.ThrowIfLessThan(
            clientOptions.OnAssignmentDelay,
            TimeSpan.Zero,
            nameof(OnAssignmentDelay)
        );
        if (clientOptions.ClientRecordRetention is { } retention)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(retention, TimeSpan.Zero, nameof(ClientRecordRetention));
        }
    }

    /// <summary>
    ///     The effective retention: <see cref="ClientRecordRetention" />, but at least one keep-alive expiry period, or
    ///     10 expiry periods when it is null.
    /// </summary>
    public static TimeSpan GetClientRecordRetention(ClientOptions? clientOptions, TimeSpan keepAliveExpiryPeriod)
    {
        var retention = clientOptions?.ClientRecordRetention ?? TimeSpan.FromTicks(keepAliveExpiryPeriod.Ticks * 10);
        return retention > keepAliveExpiryPeriod ? retention : keepAliveExpiryPeriod;
    }
}
