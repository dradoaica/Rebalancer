using Rebalancer.Core;
using Xunit;

namespace Rebalancer.IntegrationTests;

/// <summary>
///     PRB-0013: a resource whose name contains a comma reaches its node as one resource. Two nodes share two such
///     resources, so whichever node follows reads one back from its record (the coordinator keeps its own share in
///     memory); together they hold exactly the group's resources, and no node ever holds a part of a name.
/// </summary>
internal static class ResourceNamesWithCommasScenario
{
    public static readonly string[] Resources = ["orders,eu", "orders,us",];

    public static Task RunAsync(Func<IRebalancerProvider> newProvider, string group) =>
        RunAsync(newProvider, group, Resources);

    /// <summary>ADR-0048 uses it with Unicode names.</summary>
    public static async Task RunAsync(Func<IRebalancerProvider> newProvider, string group, string[] resources)
    {
        var options = new ClientOptions
        {
            AutoRecoveryOnError = true,
            RestartDelay = TimeSpan.FromSeconds(1),
        };
        await using var client1 = new RebalancerClient(newProvider());
        await using var client2 = new RebalancerClient(newProvider());
        await client1.StartAsync(group, options);
        await client2.StartAsync(group, options);

        var deadline = DateTime.UtcNow.AddSeconds(90);
        List<string> held;
        do
        {
            await Task.Delay(500);
            held = client1.GetAssignedResources().Resources.Concat(client2.GetAssignedResources().Resources).ToList();
            var foreign = held.Except(resources).ToList();
            Assert.True(
                foreign.Count == 0,
                $"a node holds a name the group does not have: {string.Join(" | ", foreign)}"
            );
            Assert.True(
                DateTime.UtcNow < deadline,
                $"the group never settled on its resources: {string.Join(" | ", held)}"
            );
        } while (held.Count != resources.Length);

        Assert.Equal(resources.Order(StringComparer.Ordinal), held.Order(StringComparer.Ordinal));
        await client1.StopAsync(TimeSpan.FromSeconds(30));
        await client2.StopAsync(TimeSpan.FromSeconds(30));
    }
}
