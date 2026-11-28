using System;

namespace Rebalancer.LeaseCoordination.Roles;

internal class ClientEvent
{
    public EventType EventType { get; set; }
    public int FencingToken { get; set; }
    public string ResourceGroup { get; set; } = string.Empty;
    public TimeSpan KeepAliveExpiryPeriod { get; set; }
    public TimeSpan ClientRecordRetention { get; set; }
    public TimeSpan OnAssignmentDelay { get; set; }

    /// <summary>Time between two ticks of a node of the group (heartbeat / 2.5); zero when unknown (PRB-0011).</summary>
    public TimeSpan TickInterval { get; set; }

    // the coordinator's only; null on a follower's event
    public CoordinatorToken? CoordinatorToken { get; set; }
}
