using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Rebalancer.Core;
using Rebalancer.Extensions.DependencyInjection;
using Rebalancer.SqlServer;
using Testcontainers.MsSql;
using Xunit;

namespace Rebalancer.IntegrationTests.SqlServer;

/// <summary>
///     Requires Docker. ADR-0039: a host whose hosted client stops while assigned hands its resources to another
///     host, and no resource is processed by both meanwhile (<see cref="ProcessingMonitor" />).
/// </summary>
public sealed class SqlServerHostedClientTests
{
    private static readonly string[] Resources = ["r1", "r2",];

    [SkippableFact]
    public async Task AStoppedHost_HandsItsResourcesToTheOtherHost()
    {
        Skip.IfNot(
            DockerSupport.IsDockerAvailable(),
            "Docker is not available; start Docker to run integration tests."
        );

        await using var sql = new MsSqlBuilder(DockerSupport.MsSqlImage).WithPassword("Tests_pass_123!").Build();
        await sql.StartAsync();
        var connectionString = sql.GetConnectionString();
        await SchemaSetup.ApplyRbrSchemaAsync(connectionString);
        var group = "it-sql-hosted-" + Guid.NewGuid().ToString("N");
        await SchemaSetup.SeedResourceGroupAsync(connectionString, group, Resources, 5, 1);

        var monitor = new ProcessingMonitor();
        var (hostA, handlerA) = await StartHostAsync(connectionString, group, "hostA", monitor);
        await using var _ = hostA;
        await WaitUntilAsync(() => handlerA.Current.Count == 2, "host A was never assigned both resources");

        var (hostB, handlerB) = await StartHostAsync(connectionString, group, "hostB", monitor);
        await using var __ = hostB;
        await WaitUntilAsync(
            () => handlerA.Current.Count == 1 && handlerB.Current.Count == 1,
            "the two hosts never shared the resources"
        );

        // host A shuts down while assigned: its stop waits for its unassignment handler, then B takes everything
        await hostA.GetServices<IHostedService>().Single().StopAsync(CancellationToken.None);
        Assert.Empty(handlerA.Current);
        await WaitUntilAsync(
            () => handlerB.Current.OrderBy(x => x, StringComparer.Ordinal).SequenceEqual(Resources),
            "host B never took over host A's resource"
        );

        Assert.True(monitor.Overlaps.Count == 0, string.Join(Environment.NewLine, monitor.Overlaps));
        await hostB.GetServices<IHostedService>().Single().StopAsync(CancellationToken.None);
    }

    private static async Task<(ServiceProvider Host, TrackingHandler Handler)> StartHostAsync(
        string connectionString,
        string group,
        string node,
        ProcessingMonitor monitor
    )
    {
        var handler = new TrackingHandler();
        var services = new ServiceCollection();
        services.AddSingleton(handler);
        services.AddRebalancerHostedClient<TrackingHandler>(
            group,
            _ => new SqlServerProvider(connectionString),
            options =>
            {
                options.AutoRecoveryOnError = true;
                options.RestartDelay = TimeSpan.FromSeconds(1);
            }
        );
        var host = services.BuildServiceProvider();
        monitor.Attach(host.GetRequiredKeyedService<RebalancerClient>(group), node);
        await host.GetServices<IHostedService>().Single().StartAsync(CancellationToken.None);
        return (host, handler);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string failure)
    {
        var deadline = DateTime.UtcNow.AddSeconds(90);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, failure);
            await Task.Delay(200);
        }
    }

    // a singleton, so the test can read what the host processes now
    private sealed class TrackingHandler : IRebalancerHandler
    {
        private volatile IReadOnlyList<string> current = [];
        public IReadOnlyList<string> Current => current;

        public Task OnAssignmentAsync(IList<string> resources, CancellationToken token)
        {
            current = resources.ToList();
            return Task.CompletedTask;
        }

        public async Task OnUnassignmentAsync(CancellationToken token)
        {
            await Task.Delay(200, CancellationToken.None); // a consumer that takes a moment to stop
            current = [];
        }

        public void OnAborted(OnAbortedArgs args)
        {
        }
    }
}
