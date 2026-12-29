using Rebalancer.Core;
using Rebalancer.Core.Logging;
using Rebalancer.LeaseCoordination;
using Rebalancer.LeaseCoordination.Clients;
using Rebalancer.LeaseCoordination.Leases;
using Rebalancer.LeaseCoordination.Resources;

namespace Rebalancer.UnitTests;

/// <summary>
///     A lease-based store in memory that follows the contracts of the built-in services (guarded writes, one clock).
///     Each node gets its own <see cref="Link" />, whose calls can be made to hang as they do on a cut connection.
/// </summary>
internal sealed class InMemoryStore(TimeSpan expiry, TimeSpan heartbeat, params string[] resources)
{
    private readonly Dictionary<Guid, Client> clients = new();
    private readonly object sync = new();
    private Guid coordinatorId;
    private int fencingToken;
    private DateTime renewedAt;

    private TimeSpan Expiry => expiry;
    private string[] Resources => resources;

    public Link Connect() => new(this);

    private T Locked<T>(Func<T> action)
    {
        lock (sync)
        {
            return action();
        }
    }

    private LeaseResponse Answer(LeaseResult result) => new()
    {
        Result = result,
        Lease = new Lease
        {
            ClientId = coordinatorId,
            FencingToken = fencingToken,
            ExpiryPeriod = expiry,
            HeartbeatPeriod = heartbeat,
        },
    };

    private static Client Copy(Client x) => new()
    {
        ClientId = x.ClientId,
        ClientStatus = x.ClientStatus,
        CoordinatorStatus = x.CoordinatorStatus,
        FencingToken = x.FencingToken,
        LastKeepAlive = x.LastKeepAlive,
        AssignedResources = x.AssignedResources.ToList(),
        TimeNow = DateTime.UtcNow,
    };

    internal sealed class Link(InMemoryStore store) : IClientService, IFencedClientService, ILeaseService,
        IResourceService
    {
        private volatile TaskCompletionSource? hanging;
        private volatile bool leaseFails;

        /// <summary>The next registration fails, as when the store is down.</summary>
        public bool FailNextCreate { get; set; }

        /// <summary>That many record resets fail, as when the store is still down.</summary>
        public int FailResets { get; set; }

        /// <summary>Resets asked for.</summary>
        public int Resets { get; private set; }

        /// <summary>The next keep-alive fails.</summary>
        public bool FailNextKeepAlive { get; set; }

        /// <summary>The next keep-alive fails after 0.6 s, and the lease call made meanwhile after 2 s.</summary>
        public bool FailKeepAliveThenLease { get; set; }

        /// <summary>Called with each status this node records, before the call may hang.</summary>
        public Action<ClientStatus>? OnSetStatus { get; set; }

        private TimeSpan Expiry => store.Expiry;

        public Task CreateClientAsync(string resourceGroup, Guid clientId)
        {
            if (FailNextCreate)
            {
                FailNextCreate = false;
                throw new InvalidOperationException("the store is down");
            }

            return Call(() => store.clients[clientId] = new Client
                {
                    ClientId = clientId,
                    ClientStatus = ClientStatus.Waiting,
                    CoordinatorStatus = CoordinatorStatus.StopActivity,
                    FencingToken = 1,
                    LastKeepAlive = DateTime.UtcNow,
                }
            );
        }

        public Task<List<Client>> GetActiveClientsAsync(string resourceGroup) =>
            Call(() => store.clients.Values.Select(Copy).ToList());

        public async Task<Client> KeepAliveAsync(Guid clientId)
        {
            if (FailKeepAliveThenLease)
            {
                FailKeepAliveThenLease = false;
                leaseFails = true;
                await Task.Delay(TimeSpan.FromMilliseconds(600));
                throw new InvalidOperationException("the store is down");
            }

            return await Call(() => KeepAlive(clientId));
        }

        public Task SetClientStatusAsync(Guid clientId, ClientStatus clientStatus)
        {
            OnSetStatus?.Invoke(clientStatus);
            return Call(() => store.clients[clientId].ClientStatus = clientStatus);
        }

        public Task<ModifyClientResult> StopActivityAsync(int fencingToken, List<Client> clients) =>
            throw new NotSupportedException("the guarded overload is used");

        public Task<ModifyClientResult> StartActivityAsync(int fencingToken, List<ClientStartRequest> requests) =>
            throw new NotSupportedException("the guarded overload is used");

        public Task<int> DeleteExpiredClientsAsync(
            string resourceGroup,
            Guid coordinatorClientId,
            int fencingToken,
            TimeSpan retention
        ) => Call(() =>
            {
                var expired = store.clients.Values.Where(x =>
                        x.ClientId != coordinatorClientId && DateTime.UtcNow - x.LastKeepAlive > retention
                    )
                    .ToList();
                expired.ForEach(x => store.clients.Remove(x.ClientId));
                return expired.Count;
            }
        );

        public Task DeleteClientAsync(Guid clientId) => Call(() => store.clients.Remove(clientId));

        public Task<bool> HoldsLeaseAsync(string resourceGroup, Guid coordinatorClientId, int fencingToken) =>
            Call(() => Holds(coordinatorClientId, fencingToken));

        public Task<ModifyClientResult> StopActivityAsync(
            string resourceGroup,
            Guid coordinatorClientId,
            int fencingToken,
            List<Client> clients
        ) => Modify(
            coordinatorClientId,
            fencingToken,
            clients.ToDictionary(x => x.ClientId, _ => new List<string>()),
            CoordinatorStatus.StopActivity
        );

        public Task<ModifyClientResult> StartActivityAsync(
            string resourceGroup,
            Guid coordinatorClientId,
            int fencingToken,
            List<ClientStartRequest> clientStartRequests
        ) => Modify(
            coordinatorClientId,
            fencingToken,
            clientStartRequests.ToDictionary(x => x.ClientId, x => x.AssignedResources),
            CoordinatorStatus.ResourcesGranted
        );

        public Task ResetClientAsync(Guid clientId) => Call(() =>
            {
                Resets++;
                if (FailResets-- > 0)
                {
                    throw new InvalidOperationException("the store is down");
                }

                if (store.clients.TryGetValue(clientId, out var client))
                {
                    client.ClientStatus = ClientStatus.Waiting;
                    client.CoordinatorStatus = CoordinatorStatus.StopActivity;
                    client.AssignedResources = [];
                }

                return true;
            }
        );

        public async Task<LeaseResponse> TryAcquireLeaseAsync(AcquireLeaseRequest acquireLeaseRequest)
        {
            if (leaseFails)
            {
                leaseFails = false;
                await Task.Delay(TimeSpan.FromSeconds(2));
                throw new InvalidOperationException("the store is down");
            }

            return await Acquire(acquireLeaseRequest);
        }

        public Task<LeaseResponse> TryRenewLeaseAsync(RenewLeaseRequest renewLeaseRequest) => Call(() =>
            {
                if (!Holds(renewLeaseRequest.ClientId, renewLeaseRequest.FencingToken) ||
                    DateTime.UtcNow - store.renewedAt > Expiry)
                {
                    return store.Answer(LeaseResult.Denied);
                }

                store.renewedAt = DateTime.UtcNow;
                return store.Answer(LeaseResult.Granted);
            }
        );

        public Task RelinquishLeaseAsync(RelinquishLeaseRequest relinquishLeaseRequest) => Call(() =>
            {
                if (Holds(relinquishLeaseRequest.ClientId, relinquishLeaseRequest.FencingToken))
                {
                    store.coordinatorId = Guid.Empty;
                }

                return true;
            }
        );

        public Task<List<string>> GetResourcesAsync(string resourceGroup) => Call(() => store.Resources.ToList());

        private Client KeepAlive(Guid clientId)
        {
            if (FailNextKeepAlive)
            {
                FailNextKeepAlive = false;
                throw new InvalidOperationException("the store is down");
            }

            if (!store.clients.TryGetValue(clientId, out var client))
            {
                throw new ClientNotFoundException(clientId);
            }

            client.LastKeepAlive = DateTime.UtcNow;
            return Copy(client);
        }

        private Task<LeaseResponse> Acquire(AcquireLeaseRequest acquireLeaseRequest) => Call(() =>
            {
                if (store.coordinatorId != Guid.Empty && DateTime.UtcNow - store.renewedAt <= Expiry)
                {
                    return store.Answer(LeaseResult.Denied);
                }

                store.coordinatorId = acquireLeaseRequest.ClientId;
                store.fencingToken++;
                store.renewedAt = DateTime.UtcNow;
                return store.Answer(LeaseResult.Granted);
            }
        );

        public RebalancerClient CreateClient() => new(
            new Provider(new LeaseCoordinatedProvider("memory", new NullRebalancerLogger(), this, this, this))
        );

        /// <summary>Every call from now on hangs until <see cref="Restore" />, then is carried out late.</summary>
        public void Cut() => hanging = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Restore() => hanging?.TrySetResult();

        private bool Holds(Guid clientId, int token) => store.coordinatorId == clientId && store.fencingToken == token;

        private async Task<T> Call<T>(Func<T> action)
        {
            if (hanging is { } hang)
            {
                await hang.Task;
            }

            return store.Locked(action);
        }

        private Task<ModifyClientResult> Modify(
            Guid coordinatorClientId,
            int token,
            Dictionary<Guid, List<string>> assignments,
            CoordinatorStatus status
        ) => Call(() =>
            {
                if (!Holds(coordinatorClientId, token) || assignments.Keys.Any(x => !store.clients.ContainsKey(x)))
                {
                    return ModifyClientResult.FencingTokenViolation;
                }

                foreach (var (clientId, assigned) in assignments)
                {
                    var client = store.clients[clientId];
                    client.CoordinatorStatus = status;
                    client.AssignedResources = assigned;
                    client.FencingToken = token;
                }

                return ModifyClientResult.Ok;
            }
        );
    }

    // the loop is internal; a backend's provider delegates to it in the same way
    private sealed class Provider(LeaseCoordinatedProvider provider) : IRebalancerProvider
    {
        public Task StartAsync(string group, OnChangeActions actions, CancellationToken token, ClientOptions options) =>
            provider.StartAsync(group, actions, token, options);

        public Task RecreateClientAsync() => provider.RecreateClientAsync();
        public Task WaitForCompletionAsync() => provider.WaitForCompletionAsync();
        public AssignedResources GetAssignedResources() => provider.GetAssignedResources();
        public ClientState GetState() => provider.GetState();
    }
}
