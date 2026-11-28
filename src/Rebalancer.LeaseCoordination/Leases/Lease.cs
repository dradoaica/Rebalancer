using System;

namespace Rebalancer.LeaseCoordination.Leases;

public class Lease
{
    public string ResourceGroup { get; set; } = string.Empty;
    public Guid ClientId { get; set; }
    public int FencingToken { get; set; }
    public TimeSpan ExpiryPeriod { get; set; }
    public TimeSpan HeartbeatPeriod { get; set; }
}
