using Rebalancer.Core;
using Rebalancer.LeaseCoordination.Clients;
using Xunit;

namespace Rebalancer.UnitTests;

/// <summary>
///     ADR-0049 (PRB-0015): a node whose store calls hang stops its handlers within two thirds of the expiry, before
///     another node can take over; nothing that is merely slow triggers it.
/// </summary>
public sealed class StoreContactTests
{
    private static readonly TimeSpan Expiry = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan Heartbeat = TimeSpan.FromSeconds(1);

    private static readonly ClientOptions Options = new()
    {
        AutoRecoveryOnError = true,
        RestartDelay = TimeSpan.FromMilliseconds(100),
    };

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ANodeWhoseCallsHang_StopsBeforeTheOtherTakesOver_AndTakesPartAgain(bool cutTheCoordinator)
    {
        var store = new InMemoryStore(Expiry, Heartbeat, "r1", "r2");
        var links = new[]
        {
            store.Connect(), store.Connect(),
        };
        var nodes = links.Select(x => new Node(x)).ToArray();
        await nodes[0].Client.StartAsync("orders", Options);
        await Until(() => nodes[0].Held.Count == 2);
        await nodes[1].Client.StartAsync("orders", Options);
        await Until(() => nodes.All(x => x.Held.Count == 1));
        var (cut, other) = cutTheCoordinator ? (0, 1) : (1, 0);

        links[cut].Cut();
        var overlaps = 0;
        await Until(() =>
            {
                overlaps += nodes[0].Held.Intersect(nodes[1].Held).Count();
                return nodes[other].Held.Count == 2;
            }
        );
        Assert.Equal(0, overlaps);
        Assert.Empty(nodes[cut].Held);
        Assert.Equal(1, nodes[cut].Errors);

        links[cut].Restore();
        await Until(() => nodes.All(x => x.Held.Count == 1));
        Assert.Empty(nodes[0].Held.Intersect(nodes[1].Held));
        await Task.WhenAll(nodes.Select(x => x.Client.StopAsync(TimeSpan.FromSeconds(10))));
    }

    // PRB-0012: the write left behind (here the follower's Active) must land before the record is reset, not after
    [Fact]
    public async Task AWriteLeftBehind_DoesNotLandOnTheNewRegistration()
    {
        var store = new InMemoryStore(Expiry, Heartbeat, "r1", "r2");
        var first = new Node(store.Connect());
        await first.Client.StartAsync("orders", Options);
        await Until(() => first.Held.Count == 2);

        var link = store.Connect();
        var second = new Node(link);
        var starts = 0;
        second.Client.OnAssignment += (_, _) => starts++;
        link.OnSetStatus = status =>
        {
            if (status == ClientStatus.Active)
            {
                link.OnSetStatus = null;
                link.Cut();
            }
        };
        await second.Client.StartAsync("orders", Options);
        await Until(() => second.Errors == 1);
        Assert.Equal(0, starts); // the role that hung may not start handlers any more

        link.Restore();
        await Until(() => second.Held.Count == 1 && first.Held.Count == 1);
        Assert.Equal(1, starts);
        await first.Client.StopAsync(TimeSpan.FromSeconds(10));
        await second.Client.StopAsync(TimeSpan.FromSeconds(10));
    }

    // PRB-0015: with its old record (Active, resources granted) the follower would never be assigned again
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFollowerThatRestarts_AlwaysResetsItsRecord(bool leaseCallFailsLater)
    {
        var store = new InMemoryStore(TimeSpan.FromSeconds(30), Heartbeat, "r1", "r2");
        var first = new Node(store.Connect());
        await first.Client.StartAsync("orders", Options);
        await Until(() => first.Held.Count == 2);
        var link = store.Connect();
        var second = new Node(link);
        await second.Client.StartAsync("orders", Options);
        await Until(() => second.Held.Count == 1 && first.Held.Count == 1);

        if (leaseCallFailsLater)
        {
            link.FailKeepAliveThenLease = true;
            await Until(() => link.Resets == 1);
        }
        else
        {
            link.FailResets = 2;
            link.FailNextKeepAlive = true;
            await Until(() => link.Resets == 3);
        }

        await Until(() => second.Held.Count == 1 && first.Held.Count == 1);
        await first.Client.StopAsync(TimeSpan.FromSeconds(10));
        await second.Client.StopAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task ASlowStartHandler_IsNotTakenForALostStore()
    {
        var node = new Node(new InMemoryStore(TimeSpan.FromSeconds(2), Heartbeat, "r1").Connect());
        node.Client.OnAssignment += (_, _) => Thread.Sleep(TimeSpan.FromSeconds(4));

        await node.Client.StartAsync("orders", Options);
        await Task.Delay(TimeSpan.FromSeconds(8));

        Assert.Equal(0, node.Errors);
        Assert.Equal(["r1",], node.Held);
        await node.Client.StopAsync(TimeSpan.FromSeconds(10));
    }

    // the coordinator sends no keep-alive while it waits for a slow follower to stop, and starts its own share after
    [Fact]
    public async Task ALongStopBarrier_IsNotTakenForALostStore()
    {
        var store = new InMemoryStore(TimeSpan.FromSeconds(8), Heartbeat, "r1", "r2", "r3");
        var first = new Node(store.Connect());
        await first.Client.StartAsync("orders", Options);
        await Until(() => first.Held.Count == 3);
        var second = new Node(store.Connect());
        second.Client.OnUnassignment += (_, _) => Thread.Sleep(TimeSpan.FromSeconds(6.5));
        await second.Client.StartAsync("orders", Options);
        await Until(() => second.Held.Count > 0);

        var third = new Node(store.Connect());
        await third.Client.StartAsync("orders", Options);
        await Until(() => first.Held.Count == 1 && second.Held.Count == 1 && third.Held.Count == 1);

        Assert.Equal(0, first.Errors + second.Errors + third.Errors);
        await Task.WhenAll(
            new[]
            {
                first, second, third,
            }.Select(x => x.Client.StopAsync(TimeSpan.FromSeconds(20)))
        );
    }

    [Fact]
    public async Task StopAsync_WhileTheStoreHangs_StopsTheHandlersWithinTheExpiry()
    {
        var link = new InMemoryStore(TimeSpan.FromSeconds(3), Heartbeat, "r1").Connect();
        var node = new Node(link);
        await node.Client.StartAsync("orders", Options);
        await Until(() => node.Held.Count == 1);

        link.Cut();
        await Task.Delay(TimeSpan.FromSeconds(1)); // a keep-alive hangs
        var stop = node.Client.StopAsync();
        await Task.Delay(TimeSpan.FromSeconds(2.5));

        Assert.Empty(node.Held);
        link.Restore();
        await stop.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(ClientState.Stopped, node.Client.GetCurrentState());
    }

    private static async Task Until(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(40);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "the expected state was not reached in 40 s");
            await Task.Delay(20);
        }
    }

    private sealed class Node
    {
        private volatile IReadOnlyList<string> held = [];

        public Node(InMemoryStore.Link link)
        {
            Client = link.CreateClient();
            Client.OnAssignment += (_, e) => held = e.Resources.ToList();
            Client.OnUnassignment += (_, _) => held = [];
            Client.OnAborted += (_, _) => Errors++;
        }

        public RebalancerClient Client { get; }
        public int Errors { get; private set; }
        public IReadOnlyList<string> Held => held;
    }
}
