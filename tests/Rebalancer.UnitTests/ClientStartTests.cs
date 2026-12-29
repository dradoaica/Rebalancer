using Rebalancer.Core;
using Xunit;

namespace Rebalancer.UnitTests;

/// <summary>
///     PRB-0016: a start that is refused changes nothing, and a start that failed can be repeated. Also the lower
///     bound of <see cref="ClientOptions.ClientRecordRetention" />.
/// </summary>
public sealed class ClientStartTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    private static InMemoryStore Store() => new(TimeSpan.FromSeconds(6), TimeSpan.FromSeconds(1), "r1");

    [Fact]
    public async Task ASecondStart_IsRefused_AndTheClientCanStillBeStopped()
    {
        await using var client = Store().Connect().CreateClient();
        var stops = 0;
        await client.StartAsync("orders", new ClientOptions());
        await client.WaitForAssignmentAsync(CancellationToken.None).WaitAsync(Limit);
        client.OnUnassignment += (_, _) => stops++;

        await Assert.ThrowsAsync<RebalancerException>(() => client.StartAsync("invoices", new ClientOptions()));
        await client.StopAsync().WaitAsync(Limit);

        Assert.Equal(1, stops);
        Assert.Equal(ClientState.Stopped, client.GetCurrentState());
    }

    [Fact]
    public async Task AStartThatFailed_CanBeRepeated()
    {
        var link = Store().Connect();
        link.FailNextCreate = true;
        await using var client = link.CreateClient();

        await Assert.ThrowsAsync<InvalidOperationException>(() => client.StartAsync("orders", new ClientOptions()));
        Assert.Equal(ClientState.NotStarted, client.GetCurrentState());

        await client.StartAsync("orders", new ClientOptions());
        var assigned = await client.WaitForAssignmentAsync(CancellationToken.None).WaitAsync(Limit);
        Assert.Equal(["r1",], assigned.Resources);
        await client.StopAsync().WaitAsync(Limit);
    }

    [Fact]
    public async Task AStoppedClient_CannotBeStartedAgain()
    {
        await using var client = Store().Connect().CreateClient();
        await client.StartAsync("orders", new ClientOptions());
        await client.StopAsync().WaitAsync(Limit);

        await Assert.ThrowsAsync<RebalancerException>(() => client.StartAsync("orders", new ClientOptions()));
    }

    // a shorter retention deleted the records of live nodes between two keep-alives
    [Theory]
    [InlineData(5, 60)]
    [InlineData(90, 90)]
    [InlineData(null, 600)]
    public void Retention_IsNeverShorterThanTheExpiry(int? seconds, int expectedSeconds)
    {
        var options = new ClientOptions
        {
            ClientRecordRetention = seconds is { } x ? TimeSpan.FromSeconds(x) : null,
        };
        Assert.Equal(
            TimeSpan.FromSeconds(expectedSeconds),
            ClientOptions.GetClientRecordRetention(options, TimeSpan.FromMinutes(1))
        );
    }
}
