using Rebalancer.Core;
using Rebalancer.ZooKeeper;
using Rebalancer.ZooKeeper.Zk;
using System.Collections.Concurrent;
using System.Reflection;
using Xunit;

namespace Rebalancer.UnitTests;

/// <summary>
///     PRB-0014: on a clean stop the coordinator's handlers finish before its ZooKeeper session closes, because
///     closing it frees the client's resources for the other nodes.
/// </summary>
public sealed class ZooKeeperStopOrderTests
{
    [Theory]
    [InlineData(RebalancingMode.ResourceBarrier)]
    [InlineData(RebalancingMode.GlobalBarrier)]
    public async Task ACoordinator_StopsItsHandlersBeforeItClosesTheSession(RebalancingMode mode)
    {
        var events = new ConcurrentQueue<string>();
        var zooKeeper = DispatchProxy.Create<IZooKeeperService, OnlyClient>();
        // DispatchProxy creates that type at run time
        // ReSharper disable once SuspiciousTypeConversion.Global
        ((OnlyClient)zooKeeper).Events = events;
        await using var client = new RebalancerClient(
            new ZooKeeperProvider(
                zooKeeper,
                "/rebalancer",
                TimeSpan.FromSeconds(9),
                TimeSpan.FromSeconds(5),
                TimeSpan.Zero,
                mode,
                null
            )
        );
        client.AddOnUnassignmentHandler(async _ =>
            {
                await Task.Delay(TimeSpan.FromSeconds(1));
                events.Enqueue("handler finished");
            }
        );
        await client.StartAsync("orders", new ClientOptions());
        await client.WaitForAssignmentAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));
        events.Clear();

        await client.StopAsync().WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Equal(["handler finished", "session closed",], events.Distinct());
    }

    // the coordinator stops its handlers in its event loop since 7.1; a failing one must not turn the stop into an abort
    [Fact]
    public async Task ACoordinatorWhoseStopHandlerFails_StillReportsStopped()
    {
        var zooKeeper = DispatchProxy.Create<IZooKeeperService, OnlyClient>();
        await using var client = new RebalancerClient(
            new ZooKeeperProvider(
                zooKeeper,
                "/rebalancer",
                TimeSpan.FromSeconds(9),
                TimeSpan.FromSeconds(5),
                TimeSpan.Zero,
                RebalancingMode.ResourceBarrier,
                null
            )
        );
        var aborts = 0;
        client.OnAborted += (_, _) => aborts++;
        client.OnUnassignment += (_, _) => throw new InvalidOperationException("the handler failed");
        await client.StartAsync("orders", new ClientOptions());
        await client.WaitForAssignmentAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));

        await client.StopAsync().WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Equal(ClientState.Stopped, client.GetCurrentState());
        Assert.Equal(0, aborts);
        // DispatchProxy creates that type at run time
        // ReSharper disable once SuspiciousTypeConversion.Global
        Assert.Contains("session closed", ((OnlyClient)zooKeeper).Events);
    }

    // a ZooKeeper client that gave up can be started again; its next clean stop is then not an abort
    [Fact]
    public async Task AnAbortedClientThatStartsAgain_ReportsStoppedAfterACleanStop()
    {
        await using var client = new RebalancerClient(
            new ZooKeeperProvider(
                DispatchProxy.Create<IZooKeeperService, OnlyClient>(),
                "/rebalancer",
                TimeSpan.FromSeconds(9),
                TimeSpan.FromSeconds(5),
                TimeSpan.Zero,
                RebalancingMode.ResourceBarrier,
                null
            )
        );
        var starts = 0;
        client.OnAssignment += (_, _) =>
        {
            if (starts++ == 0)
            {
                throw new InvalidOperationException("the handler failed");
            }
        };
        await client.StartAsync("orders", new ClientOptions());
        await client.BlockAsync(CancellationToken.None, TimeSpan.FromSeconds(1)).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(ClientState.Aborted, client.GetCurrentState());

        await client.StartAsync("orders", new ClientOptions());
        await client.WaitForAssignmentAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));
        await client.StopAsync().WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Equal(ClientState.Stopped, client.GetCurrentState());
    }

    /// <summary>A ZooKeeper in which this client is alone, and so the coordinator, with one resource.</summary>
    public class OnlyClient : DispatchProxy
    {
        private const string ClientPath = "/rebalancer/orders/clients/c_0000000001";
        public ConcurrentQueue<string> Events { get; set; } = new();

        protected override object Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            switch (targetMethod!.Name)
            {
                case nameof(IZooKeeperService.StartSessionAsync):
                    return Task.FromResult(true);
                case nameof(IZooKeeperService.CloseSessionAsync):
                    Events.Enqueue("session closed");
                    return Task.CompletedTask;
                case nameof(IZooKeeperService.CreateClientAsync):
                    return Task.FromResult(ClientPath);
                case nameof(IZooKeeperService.GetActiveClientsAsync):
                    return Task.FromResult(
                        new ClientsZnode
                        {
                            ClientPaths = [ClientPath,],
                        }
                    );
                case nameof(IZooKeeperService.GetResourcesAsync):
                    return Task.FromResult(
                        new ResourcesZnode
                        {
                            ResourceAssignments = new ResourcesZnodeData(),
                            Resources = ["r1",],
                        }
                    );
                case nameof(IZooKeeperService.GetStatusAsync):
                    return Task.FromResult(new StatusZnode());
                case nameof(IZooKeeperService.GetStoppedAsync):
                    return Task.FromResult(new List<string>());
                default:
                    return targetMethod.ReturnType == typeof(Task<int>) ? Task.FromResult(0) : Task.CompletedTask;
            }
        }
    }
}
