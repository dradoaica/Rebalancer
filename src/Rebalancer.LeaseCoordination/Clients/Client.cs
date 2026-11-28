using System;
using System.Collections.Generic;

namespace Rebalancer.LeaseCoordination.Clients;

public class Client
{
    public Client()
    {
        AssignedResources = new List<string>();
    }

    public Guid ClientId { get; set; }
    public string ResourceGroup { get; set; } = string.Empty;
    public DateTime LastKeepAlive { get; set; }
    public DateTime TimeNow { get; set; }
    public ClientStatus ClientStatus { get; set; }
    public CoordinatorStatus CoordinatorStatus { get; set; }
    public int FencingToken { get; set; }
    public List<string> AssignedResources { get; set; }
}
