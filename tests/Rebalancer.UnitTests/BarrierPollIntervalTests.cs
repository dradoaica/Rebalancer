using Rebalancer.Core;
using Rebalancer.Core.Logging;
using Rebalancer.LeaseCoordination.Clients;
using Rebalancer.LeaseCoordination.Resources;
using Rebalancer.LeaseCoordination.Roles;
using Rebalancer.LeaseCoordination.Store;
using System.Diagnostics;
using Xunit;

namespace Rebalancer.UnitTests;

/// <summary>
///     PRB-0011: the coordinator checks its stop barrier once per tick interval of the group, so a group with a short
///     heartbeat rebalances in about one tick, not in the fixed 5 s of 6.0 and earlier.
/// </summary>
public sealed class BarrierPollIntervalTests
{
    private const string Group = "group";

    [Fact]
    public async Task ARebalance_WaitsOneTickInterval_ForAFollowerThatIsAlreadyWaiting()
    {
        var clients = new InMemoryClients();
        var self = Guid.NewGuid();
        var follower = Guid.NewGuid();
        await clients.CreateClientAsync(Group, self);
        await clients.CreateClientAsync(Group, follower); // a new record is Waiting
        clients.Ticking.Add(follower); // and its node ticks: its next keep-alive confirms the stop (PRB-0012)
        var started = new List<IList<string>>();
        var actions = new OnChangeActions();
        actions.AddOnStartAction(started.Add);

        var sw = Stopwatch.StartNew();
        await new Coordinator(
            "sqlserver",
            new NullRebalancerLogger(),
            new TwoResources(),
            clients,
            new ResourceGroupStore()
        ).ExecuteCoordinatorRoleAsync(
            self,
            new ClientEvent
            {
                ResourceGroup = Group,
                FencingToken = 1,
                KeepAliveExpiryPeriod = TimeSpan.FromMinutes(1),
                CoordinatorToken = new CoordinatorToken(),
                TickInterval = TimeSpan.FromMilliseconds(200),
            },
            actions,
            CancellationToken.None
        );
        sw.Stop();

        Assert.Single(started); // the rebalance completed and the coordinator started its own share
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2.5), $"the rebalance took {sw.Elapsed}, not about one tick");
    }

    private sealed class TwoResources : IResourceService
    {
        public Task<List<string>> GetResourcesAsync(string resourceGroup) =>
            Task.FromResult<List<string>>(["r1", "r2",]);
    }

    private sealed class InMemoryClients : IClientService
    {
        private readonly Dictionary<Guid, Client> clients = new();

        /// <summary>
        ///     PRB-0012: followers that tick between two reads of the coordinator, as running nodes do: each read finds a
        ///     keep-alive newer than the previous one.
        /// </summary>
        public HashSet<Guid> Ticking { get; } = [];

        public Task CreateClientAsync(string resourceGroup, Guid clientId)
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
            return Task.CompletedTask;
        }

        public Task DeleteClientAsync(Guid clientId) => Task.CompletedTask;

        public Task<List<Client>> GetActiveClientsAsync(string resourceGroup)
        {
            foreach (var id in Ticking)
            {
                clients[id].LastKeepAlive = DateTime.UtcNow;
            }

            return Task.FromResult(clients.Values.Where(x => x.ResourceGroup == resourceGroup).Select(Copy).ToList());
        }

        public Task<Client> KeepAliveAsync(Guid clientId)
        {
            clients[clientId].LastKeepAlive = DateTime.UtcNow;
            return Task.FromResult(Copy(clients[clientId]));
        }

        public Task SetClientStatusAsync(Guid clientId, ClientStatus clientStatus)
        {
            clients[clientId].ClientStatus = clientStatus;
            return Task.CompletedTask;
        }

        public Task<ModifyClientResult> StopActivityAsync(int fencingToken, List<Client> targets)
        {
            foreach (var client in targets.Select(x => clients[x.ClientId]))
            {
                client.CoordinatorStatus = CoordinatorStatus.StopActivity;
                client.AssignedResources = [];
            }

            return Task.FromResult(ModifyClientResult.Ok);
        }

        public Task<ModifyClientResult> StartActivityAsync(int fencingToken, List<ClientStartRequest> requests)
        {
            foreach (var request in requests)
            {
                clients[request.ClientId].CoordinatorStatus = CoordinatorStatus.ResourcesGranted;
                clients[request.ClientId].AssignedResources = request.AssignedResources.ToList();
            }

            return Task.FromResult(ModifyClientResult.Ok);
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
