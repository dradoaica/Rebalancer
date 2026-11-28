using Rebalancer.Core;
using Rebalancer.Core.Logging;
using Rebalancer.LeaseCoordination.Clients;
using Rebalancer.LeaseCoordination.Resources;
using Rebalancer.LeaseCoordination.Roles;
using Rebalancer.LeaseCoordination.Store;
using Xunit;

namespace Rebalancer.UnitTests;

/// <summary>
///     PRB-0012: a follower reads its grant in the keep-alive and records <c>Active</c> later. If the coordinator
///     requests a stop and checks its barrier in between, the record still says <c>Waiting</c>; the barrier must not pass
///     on that, or the coordinator regrants resources the follower is about to start. It passes only on a keep-alive
///     written after the stop request, which the follower sends only once that slow tick is over.
/// </summary>
public sealed class SlowActivationBarrierTests
{
    private const string Group = "group";
    private static readonly TimeSpan TickInterval = TimeSpan.FromMilliseconds(200);

    [Fact]
    public async Task AFollowerSlowToRecordActive_IsNotRegrantedItsResources()
    {
        var clients = new SharedClients();
        var resources = new SettableResources(["r1", "r2",]);
        var coordinatorId = Guid.NewGuid();
        var followerId = Guid.NewGuid();
        await clients.CreateClientAsync(Group, coordinatorId);
        await clients.CreateClientAsync(Group, followerId);
        var timeline = new Timeline();
        var coordinator = new Coordinator(
            "sqlserver",
            new NullRebalancerLogger(),
            resources,
            clients,
            new ResourceGroupStore()
        );
        var follower = new Follower(new NullRebalancerLogger(), clients, new ResourceGroupStore());

        // the follower ticks on its own, as a separate node would
        using var stopFollower = new CancellationTokenSource();
        var followerLoop = Task.Run(async () =>
            {
                var actions = timeline.ActionsOf("follower");
                // the loop is awaited before stopFollower is disposed
                // ReSharper disable once AccessToDisposedClosure
                while (!stopFollower.IsCancellationRequested)
                {
                    await follower.ExecuteFollowerRoleAsync(
                        followerId,
                        FollowerEvent(),
                        actions,
                        CancellationToken.None
                    );
                    await Task.Delay(TickInterval / 2);
                }
            }
        );
        var coordinatorActions = timeline.ActionsOf("coordinator");

        // 1. coordinator r1, follower r2
        await coordinator.ExecuteCoordinatorRoleAsync(coordinatorId, CoordinatorEvent(), coordinatorActions, default);
        await timeline.WaitForAsync("follower", "r2");

        // 2. coordinator r2, follower r3; the follower is slow to record Active for r3
        clients.SlowNextActivation(followerId, TimeSpan.FromMilliseconds(700));
        resources.Set(["r2", "r3",]);
        await coordinator.ExecuteCoordinatorRoleAsync(coordinatorId, CoordinatorEvent(), coordinatorActions, default);
        await clients.SlowActivationEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));

        // 3. while the follower is still recording Active for r3: coordinator r3, follower r4
        resources.Set(["r3", "r4",]);
        await coordinator.ExecuteCoordinatorRoleAsync(coordinatorId, CoordinatorEvent(), coordinatorActions, default);
        var settled = await timeline.WaitUntilAsync(
            () => timeline.Holds("follower", "r4") || timeline.Overlaps.Count > 0,
            TimeSpan.FromSeconds(10)
        );

        await stopFollower.CancelAsync();
        await followerLoop;
        Assert.True(timeline.Overlaps.Count == 0, string.Join(Environment.NewLine, timeline.Overlaps));
        Assert.True(settled && timeline.Holds("follower", "r4"), "the follower never moved to r4");
    }

    private static ClientEvent CoordinatorEvent() =>
        new()
        {
            EventType = EventType.Coordinator,
            ResourceGroup = Group,
            FencingToken = 1,
            KeepAliveExpiryPeriod = TimeSpan.FromMinutes(1),
            ClientRecordRetention = TimeSpan.FromMinutes(10),
            CoordinatorToken = new CoordinatorToken(),
            TickInterval = TickInterval,
        };

    private static ClientEvent FollowerEvent() =>
        new()
        {
            EventType = EventType.Follower,
            ResourceGroup = Group,
            KeepAliveExpiryPeriod = TimeSpan.FromMinutes(1),
            TickInterval = TickInterval,
        };

    /// <summary>What each node processes; an overlap is a resource two nodes process at once.</summary>
    private sealed class Timeline
    {
        private readonly Dictionary<string, HashSet<string>> held = new();
        private readonly List<string> overlaps = [];
        private readonly object sync = new();

        public List<string> Overlaps
        {
            get
            {
                lock (sync)
                {
                    return overlaps.ToList();
                }
            }
        }

        public OnChangeActions ActionsOf(string node)
        {
            var actions = new OnChangeActions();
            actions.AddOnStartAction(resources =>
                {
                    lock (sync)
                    {
                        foreach (var (other, set) in held.Where(x => x.Key != node))
                        {
                            foreach (var r in resources.Where(set.Contains))
                            {
                                overlaps.Add($"{node} started {r} while {other} processes it");
                            }
                        }

                        held[node] = resources.ToHashSet();
                    }
                }
            );
            actions.AddOnStopAction(() =>
                {
                    lock (sync)
                    {
                        held[node] = [];
                    }
                }
            );
            return actions;
        }

        public bool Holds(string node, string resource)
        {
            lock (sync)
            {
                return held.TryGetValue(node, out var set) && set.Contains(resource);
            }
        }

        public async Task<bool> WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
        {
            var deadline = DateTime.UtcNow + timeout;
            while (!condition())
            {
                if (DateTime.UtcNow > deadline)
                {
                    return false;
                }

                await Task.Delay(20);
            }

            return true;
        }

        public async Task WaitForAsync(string node, string resource)
        {
            var deadline = DateTime.UtcNow.AddSeconds(15);
            while (true)
            {
                lock (sync)
                {
                    if (held.TryGetValue(node, out var set) && set.Contains(resource))
                    {
                        return;
                    }
                }

                Assert.True(DateTime.UtcNow < deadline, $"{node} never started {resource}");
                await Task.Delay(20);
            }
        }
    }

    private sealed class SettableResources(List<string> initial) : IResourceService
    {
        private volatile List<string> resources = initial;
        public Task<List<string>> GetResourcesAsync(string resourceGroup) => Task.FromResult(resources.ToList());
        public void Set(List<string> next) => resources = next;
    }

    /// <summary>One client table both nodes use, with the per-call semantics of the SQL Server client service.</summary>
    private sealed class SharedClients : IClientService
    {
        private readonly Dictionary<Guid, Client> clients = new();
        private readonly object sync = new();
        private Guid slowClient;
        private TimeSpan slowFor;

        public TaskCompletionSource SlowActivationEntered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task CreateClientAsync(string resourceGroup, Guid clientId)
        {
            lock (sync)
            {
                clients[clientId] = new Client
                {
                    ClientId = clientId,
                    ResourceGroup = resourceGroup,
                    LastKeepAlive = DateTime.UtcNow,
                    ClientStatus = ClientStatus.Waiting,
                    CoordinatorStatus = CoordinatorStatus.StopActivity,
                    FencingToken = 1,
                };
            }

            return Task.CompletedTask;
        }

        public Task DeleteClientAsync(Guid clientId) => Task.CompletedTask;

        public Task<List<Client>> GetActiveClientsAsync(string resourceGroup)
        {
            lock (sync)
            {
                return Task.FromResult(
                    clients.Values.Where(x => x.ResourceGroup == resourceGroup).Select(Copy).ToList()
                );
            }
        }

        public Task<Client> KeepAliveAsync(Guid clientId)
        {
            lock (sync)
            {
                clients[clientId].LastKeepAlive = DateTime.UtcNow;
                return Task.FromResult(Copy(clients[clientId]));
            }
        }

        public async Task SetClientStatusAsync(Guid clientId, ClientStatus clientStatus)
        {
            TimeSpan delay;
            lock (sync)
            {
                delay = clientStatus == ClientStatus.Active && clientId == slowClient ? slowFor : TimeSpan.Zero;
                if (delay > TimeSpan.Zero)
                {
                    slowClient = Guid.Empty;
                }
            }

            if (delay > TimeSpan.Zero)
            {
                SlowActivationEntered.TrySetResult();
                await Task.Delay(delay); // the write lands late, unconditionally, as the real services' UPDATE does
            }

            lock (sync)
            {
                clients[clientId].ClientStatus = clientStatus;
            }
        }

        public Task<ModifyClientResult> StopActivityAsync(int fencingToken, List<Client> targets)
        {
            lock (sync)
            {
                foreach (var client in targets.Select(x => clients[x.ClientId]))
                {
                    client.CoordinatorStatus = CoordinatorStatus.StopActivity;
                    client.AssignedResources = [];
                }
            }

            return Task.FromResult(ModifyClientResult.Ok);
        }

        public Task<ModifyClientResult> StartActivityAsync(int fencingToken, List<ClientStartRequest> requests)
        {
            lock (sync)
            {
                foreach (var request in requests)
                {
                    clients[request.ClientId].CoordinatorStatus = CoordinatorStatus.ResourcesGranted;
                    clients[request.ClientId].AssignedResources = request.AssignedResources.ToList();
                }
            }

            return Task.FromResult(ModifyClientResult.Ok);
        }

        public void SlowNextActivation(Guid clientId, TimeSpan duration)
        {
            lock (sync)
            {
                slowClient = clientId;
                slowFor = duration;
            }
        }

        private static Client Copy(Client x) =>
            new()
            {
                ClientId = x.ClientId,
                ResourceGroup = x.ResourceGroup,
                LastKeepAlive = x.LastKeepAlive,
                TimeNow = DateTime.UtcNow,
                ClientStatus = x.ClientStatus,
                CoordinatorStatus = x.CoordinatorStatus,
                FencingToken = x.FencingToken,
                AssignedResources = x.AssignedResources.ToList(),
            };
    }
}
