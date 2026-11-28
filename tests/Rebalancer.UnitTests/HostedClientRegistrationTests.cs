using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Rebalancer.Core;
using Rebalancer.Extensions.DependencyInjection;
using Xunit;

namespace Rebalancer.UnitTests;

/// <summary>
///     ADR-0039: <c>AddRebalancerHostedClient</c> registers one client per group that starts with the host and stops,
///     its unassignment handler awaited, before the host's stop returns.
/// </summary>
public sealed class HostedClientRegistrationTests
{
    private static readonly TimeSpan Expiry = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan Heartbeat = TimeSpan.FromSeconds(1);

    [Fact]
    public async Task AHostedClient_StartsWithTheHost_AndItsStopAwaitsTheUnassignmentHandler()
    {
        var services = new ServiceCollection();
        services.AddSingleton<Recorder>();
        services.AddRebalancerHostedClient<RecordingHandler>("orders", _ => NewFollower());
        await using var sp = services.BuildServiceProvider();
        var hosted = Assert.Single(sp.GetServices<IHostedService>());
        var recorder = sp.GetRequiredService<Recorder>();

        await hosted.StartAsync(CancellationToken.None);
        await SqlServerFollowerFakes.WaitUntilAsync(
            () => recorder.Calls.Contains("assigned:r1"),
            "the hosted client was never assigned",
            TimeSpan.FromSeconds(15)
        );
        await hosted.StopAsync(CancellationToken.None);

        // the handler delays 300 ms; the host's stop returned only after it finished
        Assert.Equal(["assigned:r1", "unassigned",], recorder.Calls);
        Assert.Equal(ClientState.Stopped, sp.GetRequiredKeyedService<RebalancerClient>("orders").GetCurrentState());
    }

    [Fact]
    public async Task TwoGroups_GetTwoHostedServices_WithTheirOwnClientsAndProviders()
    {
        var created = 0;
        var services = new ServiceCollection();
        services.AddSingleton<Recorder>();
        services.AddRebalancerHostedClient<RecordingHandler>(
            "orders",
            _ =>
            {
                Interlocked.Increment(ref created);
                return NewFollower();
            }
        );
        services.AddRebalancerHostedClient<RecordingHandler>(
            "invoices",
            _ =>
            {
                Interlocked.Increment(ref created);
                return NewFollower();
            }
        );
        await using var sp = services.BuildServiceProvider();

        var hosted = sp.GetServices<IHostedService>().ToList();

        Assert.Equal(2, hosted.Count);
        Assert.NotSame(
            sp.GetRequiredKeyedService<RebalancerClient>("orders"),
            sp.GetRequiredKeyedService<RebalancerClient>("invoices")
        );
        Assert.Equal(2, created);
    }

    [Fact]
    public void TheSameGroupTwice_IsRejected()
    {
        var services = new ServiceCollection();
        services.AddRebalancerHostedClient<RecordingHandler>("orders", _ => NewFollower());

        Assert.Throws<InvalidOperationException>(() =>
            services.AddRebalancerHostedClient<RecordingHandler>("orders", _ => NewFollower())
        );
    }

    [Fact]
    public async Task WithoutAProviderFactory_TheRegisteredProviderIsUsed()
    {
        var services = new ServiceCollection();
        services.AddSingleton<Recorder>();
        services.AddRebalancerProvider(_ => NewFollower());
        services.AddRebalancerHostedClient<RecordingHandler>("orders");
        await using var sp = services.BuildServiceProvider();
        var hosted = Assert.Single(sp.GetServices<IHostedService>());

        await hosted.StartAsync(CancellationToken.None);
        await SqlServerFollowerFakes.WaitUntilAsync(
            () => sp.GetRequiredService<Recorder>().Calls.Contains("assigned:r1"),
            "the hosted client was never assigned",
            TimeSpan.FromSeconds(15)
        );
        await hosted.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task InvalidOptions_FailTheHostsStart()
    {
        var services = new ServiceCollection();
        services.AddRebalancerHostedClient<RecordingHandler>(
            "orders",
            _ => NewFollower(),
            options => options.RestartDelay = TimeSpan.FromSeconds(-1)
        );
        await using var sp = services.BuildServiceProvider();
        var hosted = Assert.Single(sp.GetServices<IHostedService>());

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => hosted.StartAsync(CancellationToken.None));
    }

    [Fact]
    public async Task TheHostedHealthCheck_ReportsTheGroupsClient_WithOneCheckInstance()
    {
        var services = new ServiceCollection();
        services.AddSingleton<Recorder>();
        services.AddRebalancerHostedClient<RecordingHandler>("orders", _ => NewFollower());
        services.AddHealthChecks().AddRebalancerHostedClient("orders");
        // AddHealthChecks adds its own hosted service (the publisher), which needs a logger
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        await using var sp = services.BuildServiceProvider();
        var registration = Assert.Single(
            sp.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations
        );
        var hosted = Assert.Single(sp.GetServices<IHostedService>().OfType<RebalancerHostedService>());

        Assert.Equal("rebalancer-orders", registration.Name);
        Assert.Same(registration.Factory(sp), registration.Factory(sp));
        var check = registration.Factory(sp);
        Assert.Equal(
            HealthStatus.Unhealthy,
            (await check.CheckHealthAsync(
                new HealthCheckContext
                {
                    Registration = registration,
                }
            )).Status
        ); // not started

        await hosted.StartAsync(CancellationToken.None);
        await SqlServerFollowerFakes.WaitUntilAsync(
            () => sp.GetRequiredService<Recorder>().Calls.Contains("assigned:r1"),
            "the hosted client was never assigned",
            TimeSpan.FromSeconds(15)
        );
        Assert.Equal(
            HealthStatus.Healthy,
            (await check.CheckHealthAsync(
                new HealthCheckContext
                {
                    Registration = registration,
                }
            )).Status
        );
        await hosted.StopAsync(CancellationToken.None);
    }

    private static IRebalancerProvider NewFollower() =>
        SqlServerFollowerFakes.Create(Expiry, Heartbeat, TimeSpan.Zero).Provider;

    internal sealed class Recorder
    {
        private readonly List<string> calls = [];

        public List<string> Calls
        {
            get
            {
                lock (calls)
                {
                    return calls.ToList();
                }
            }
        }

        public void Add(string call)
        {
            lock (calls)
            {
                calls.Add(call);
            }
        }
    }

    internal sealed class RecordingHandler(Recorder recorder) : IRebalancerHandler
    {
        public Task OnAssignmentAsync(IList<string> resources, CancellationToken token)
        {
            recorder.Add($"assigned:{string.Join(",", resources)}");
            return Task.CompletedTask;
        }

        public async Task OnUnassignmentAsync(CancellationToken token)
        {
            await Task.Delay(300, CancellationToken.None);
            recorder.Add("unassigned");
        }

        public void OnAborted(OnAbortedArgs args) => recorder.Add("aborted");
    }
}
