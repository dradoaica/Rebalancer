using System;

namespace Rebalancer.SqlServer;

internal class ResourceGroup
{
    public string Name { get; set; } = string.Empty;
    public Guid CoordinatorId { get; set; }
    public DateTime LastCoordinatorRenewal { get; set; }
    public DateTime TimeNow { get; set; }
    public string CoordinatorServer { get; set; } = string.Empty;
    public Guid LockedByClientId { get; set; }
    public int FencingToken { get; set; }
    public int LeaseExpirySeconds { get; set; }
    public int HeartbeatSeconds { get; set; }
}
