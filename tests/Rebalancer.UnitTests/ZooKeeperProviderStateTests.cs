using Rebalancer.Core;
using Rebalancer.ZooKeeper;
using Xunit;

namespace Rebalancer.UnitTests;

/// <summary>ADR-0044 (finding): the ZooKeeper provider reports its state before StartAsync, as the others do.</summary>
public sealed class ZooKeeperProviderStateTests
{
    [Fact]
    public void BeforeStart_TheProviderReportsNotStarted_AndNoResources()
    {
        var (service, _) = DiRegistrationTests.SessionRecorder.Create();
        var provider = new ZooKeeperProvider(
            service,
            "/rebalancer",
            TimeSpan.FromSeconds(10),
            TimeSpan.FromSeconds(5),
            TimeSpan.FromSeconds(1),
            RebalancingMode.GlobalBarrier,
            null
        );

        Assert.Equal(ClientState.NotStarted, provider.GetState());
        var assigned = provider.GetAssignedResources();
        Assert.Equal(ClientState.NotStarted, assigned.ClientState);
        Assert.Empty(assigned.Resources);
    }
}
