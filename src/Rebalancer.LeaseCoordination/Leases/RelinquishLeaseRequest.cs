using System;

namespace Rebalancer.LeaseCoordination.Leases;

public class RelinquishLeaseRequest
{
    public Guid ClientId { get; set; }
    public string ResourceGroup { get; set; } = string.Empty;
    public int FencingToken { get; set; }
}
