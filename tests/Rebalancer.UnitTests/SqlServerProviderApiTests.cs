using Rebalancer.Core;
using Xunit;

namespace Rebalancer.UnitTests;

/// <summary>
///     SQL Server provider API coverage for <see cref="IRebalancerProvider.RecreateClientAsync" />. Redis and
///     PostgreSQL expose the same members through the shared lease-coordination implementation. The waiting overload of
///     6.x is gone in 7.0 (ADR-0045); <see cref="RebalancerClient.WaitForAssignmentAsync" /> is tested in
///     <c>RebalancerClientAsyncApiTests</c>.
/// </summary>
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
}
