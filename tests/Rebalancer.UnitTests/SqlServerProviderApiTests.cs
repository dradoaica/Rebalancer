using Rebalancer.Core;
using Rebalancer.SqlServer;
using Xunit;

namespace Rebalancer.UnitTests;

/// <summary>
///     SQL Server provider API coverage for <see cref="IRebalancerProvider.RecreateClientAsync" /> and the waiting
///     <see cref="SqlServerProvider.GetAssignedResources(CancellationToken)" /> overload, which is not on the interface
///     (ADR-0007). Redis and PostgreSQL expose the same members through the shared lease-coordination implementation.
/// </summary>
// RBR0038 (ADR-0038): the waiting overload is obsolete in 6.1 and keeps its coverage until 7.0 removes it
#pragma warning disable RBR0038
public sealed class SqlServerProviderApiTests
{
    private static readonly TimeSpan Expiry = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan Heartbeat = TimeSpan.FromSeconds(1);

    [Fact]
    public async Task RecreateClientAsync_BeforeStart_Throws()
    {
        var (provider, _) = SqlServerFollowerFakes.Create(Expiry, Heartbeat, TimeSpan.Zero);

        await Assert.ThrowsAsync<RebalancerException>(provider.RecreateClientAsync);
    }

    [Fact]
    public async Task RecreateClientAsync_AfterStart_RegistersTheClientAgain()
    {
        var (provider, clients) = SqlServerFollowerFakes.Create(Expiry, Heartbeat, TimeSpan.Zero);
        using var client = new RebalancerClient(provider);
        await client.StartAsync("orders", new ClientOptions());
        var before = clients.Creates;

        await client.RecreateClientAsync();

        Assert.Equal(before + 1, clients.Creates);
        await client.StopAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task GetAssignedResourcesWithToken_WaitsForTheAssignment()
    {
        var (provider, _) = SqlServerFollowerFakes.Create(Expiry, Heartbeat, TimeSpan.FromSeconds(1));
        using var client = new RebalancerClient(provider);
        await client.StartAsync("orders", new ClientOptions());
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));

        var assigned = await Task.Run(() => provider.GetAssignedResources(cts.Token));

        Assert.Equal(ClientState.Assigned, assigned.ClientState);
        Assert.Equal(SqlServerFollowerFakes.GrantingClients.Resources, assigned.Resources);
        await client.StopAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task GetAssignedResourcesWithToken_ReturnsStopped_WhenCancelledBeforeAnAssignment()
    {
        var (provider, _) = SqlServerFollowerFakes.Create(Expiry, Heartbeat, TimeSpan.FromHours(1));
        using var client = new RebalancerClient(provider);
        await client.StartAsync("orders", new ClientOptions());
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));

        // cts outlives the call unless WaitAsync times out, and then the test has already failed
        // ReSharper disable once AccessToDisposedClosure
        var assigned = await Task.Run(() => provider.GetAssignedResources(cts.Token))
            .WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(ClientState.Stopped, assigned.ClientState);
        Assert.Empty(assigned.Resources);
        await client.StopAsync(TimeSpan.FromSeconds(5));
    }
}
#pragma warning restore RBR0038
