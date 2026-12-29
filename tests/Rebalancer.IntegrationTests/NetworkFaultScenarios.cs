using Rebalancer.Core;
using Xunit;

namespace Rebalancer.IntegrationTests;

/// <summary>
///     Backend-independent scenarios for network faults between nodes and their store, checked downstream with a
///     <see cref="ProcessingMonitor" />: no resource is ever processed by two nodes at once, and the group converges.
/// </summary>
internal static class NetworkFaultScenarios
{
    public static readonly string[] Nodes = ["n1", "n2", "n3",];

    /// <summary>
    ///     Three nodes whose links to the store are slow and lossy (see <see cref="TcpFaultProxy.Degrade" />) are stopped
    ///     and started at random. The seed is logged; set REBALANCER_RANDOMISED_SEED to replay the same sequence.
    /// </summary>
    public static async Task NodesComingAndGoingOverASlowLossyNetwork_NeverProcessAResourceTwiceAtOnce(
        string group,
        IReadOnlyCollection<string> resources,
        Func<IRebalancerProvider> createProvider,
        ClientOptions options,
        TimeSpan churn,
        TimeSpan settle,
        Action<string> log
    )
    {
        var seed = int.TryParse(Environment.GetEnvironmentVariable("REBALANCER_RANDOMISED_SEED"), out var s) ? s
            : Random.Shared.Next();
        var random = new Random(seed);
        log($"seed {seed} (replay: REBALANCER_RANDOMISED_SEED={seed}); group {group}");
        var monitor = new ProcessingMonitor();
        var clients = new Dictionary<string, RebalancerClient>();
        try
        {
            foreach (var node in Nodes)
            {
                await StartAsync(node);
            }

            await WaitUntilAsync(
                () => monitor.Converged(resources, clients.Keys.ToList()),
                "the nodes never converged over the degraded network",
                settle
            );

            var deadline = DateTime.UtcNow + churn;
            while (DateTime.UtcNow < deadline)
            {
                await Task.Delay(TimeSpan.FromSeconds(4 + random.Next(6)));
                var node = Nodes[random.Next(Nodes.Length)];
                if (clients.ContainsKey(node) && clients.Count > 1)
                {
                    log($"{DateTime.UtcNow:HH:mm:ss.fff} stop {node}");
                    await StopAsync(node);
                }
                else if (!clients.ContainsKey(node))
                {
                    log($"{DateTime.UtcNow:HH:mm:ss.fff} start {node}");
                    await StartAsync(node);
                }
            }

            foreach (var node in Nodes.Where(n => !clients.ContainsKey(n)))
            {
                await StartAsync(node);
            }

            await WaitUntilAsync(
                () => monitor.Converged(resources, clients.Keys.ToList()),
                "the nodes did not converge after the churn",
                settle
            );
            Assert.True(monitor.Overlaps.Count == 0, string.Join(Environment.NewLine, monitor.Overlaps));
        }
        finally
        {
            foreach (var node in clients.Keys.ToList())
            {
                await StopAsync(node);
            }
        }

        async Task StartAsync(string node)
        {
            var client = new RebalancerClient(createProvider());
            monitor.Attach(client, node);
            clients[node] = client;
            await client.StartAsync(group, options);
        }

        async Task StopAsync(string node)
        {
            var client = clients[node];
            clients.Remove(node);
            await client.StopAsync(TimeSpan.FromSeconds(30));
            client.Dispose();
        }
    }

    /// <summary>
    ///     ADR-0049 (PRB-0015): the link of one node of three is cut without closing its connections, so its store calls
    ///     hang. It stops its handlers before the others take over its resources; healed, it takes part again.
    /// </summary>
    public static async Task ANodeCutOffFromTheStore_StopsBeforeTheOthersTakeOver_AndRejoinsWhenHealed(
        string group,
        IReadOnlyCollection<string> resources,
        TcpFaultProxy link,
        Func<IRebalancerProvider> createProvider,
        Func<IRebalancerProvider> createProviderOverLink,
        bool cutTheCoordinator,
        TimeSpan expiry,
        TimeSpan settle,
        Action<string> log
    )
    {
        var options = new ClientOptions
        {
            AutoRecoveryOnError = true,
            RestartDelay = TimeSpan.FromSeconds(1),
        };
        var monitor = new ProcessingMonitor();
        var clients = new List<RebalancerClient>();
        try
        {
            // the first node to register is the coordinator
            foreach (var node in cutTheCoordinator ? ["cut", "n1", "n2",] : new[]
                     {
                         "n1", "cut", "n2",
                     })
            {
                var client = new RebalancerClient(node == "cut" ? createProviderOverLink() : createProvider());
                clients.Add(client);
                monitor.Attach(client, node);
                await client.StartAsync(group, options);
                await Task.Delay(TimeSpan.FromSeconds(1));
            }

            await WaitUntilAsync(
                () => monitor.Converged(resources, ["cut", "n1", "n2",]),
                "the three nodes never converged",
                settle
            );

            link.Partition();
            var cutAt = DateTime.UtcNow;
            await WaitUntilAsync(
                () => monitor.ProcessedBy("cut").Count == 0,
                "the node that was cut off kept processing",
                settle
            );
            var stoppedAfter = DateTime.UtcNow - cutAt;
            log($"the node that was cut off stopped processing after {stoppedAfter.TotalSeconds:F1} s");
            Assert.True(stoppedAfter < expiry, $"it stopped only after {stoppedAfter.TotalSeconds:F1} s");
            await WaitUntilAsync(
                () => monitor.Converged(resources, ["n1", "n2",]),
                "the other nodes did not take over",
                settle
            );

            link.Heal();
            await WaitUntilAsync(
                () => monitor.Converged(resources, ["cut", "n1", "n2",]),
                "the healed node did not take part again",
                settle
            );
            Assert.True(monitor.Overlaps.Count == 0, string.Join(Environment.NewLine, monitor.Overlaps));
        }
        finally
        {
            link.Heal();
            foreach (var client in clients)
            {
                await client.StopAsync(TimeSpan.FromSeconds(30));
                client.Dispose();
            }
        }
    }

    public static async Task WaitUntilAsync(Func<bool> condition, string failure, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, failure);
            await Task.Delay(200);
        }
    }
}
