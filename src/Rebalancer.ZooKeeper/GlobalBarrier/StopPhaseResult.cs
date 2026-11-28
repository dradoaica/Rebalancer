using Rebalancer.ZooKeeper.Zk;
using System.Collections.Generic;

namespace Rebalancer.ZooKeeper.GlobalBarrier;

public class StopPhaseResult
{
    public StopPhaseResult(RebalancingResult phaseResult)
    {
        PhaseResult = phaseResult;
    }

    public ClientsZnode ClientsZnode { get; set; } = new();
    public ResourcesZnode ResourcesZnode { get; set; } = new();
    public IList<string> FollowerIds { get; set; } = new List<string>();
    public RebalancingResult PhaseResult { get; set; }
}
