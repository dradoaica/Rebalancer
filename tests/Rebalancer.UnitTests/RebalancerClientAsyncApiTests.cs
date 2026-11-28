using Rebalancer.Core;
using Rebalancer.LeaseCoordination.Clients;
using Rebalancer.LeaseCoordination.Leases;
using Rebalancer.SqlServer;
using System.Diagnostics;
using Xunit;

namespace Rebalancer.UnitTests;

/// <summary>
///     ADR-0038: the async lifecycle and handlers of <see cref="RebalancerClient" />. An async stop handler is
///     awaited before the node records its stop, as a synchronous one is.
/// </summary>
public sealed class RebalancerClientAsyncApiTests
{
    private static readonly TimeSpan Expiry = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan Heartbeat = TimeSpan.FromSeconds(1);

    public static TheoryData<string?, ClientOptions?, Type> InvalidStarts =>
        new()
        {
            {
                null, new ClientOptions(), typeof(ArgumentNullException)
            },
            {
                "", new ClientOptions(), typeof(ArgumentException)
            },
            {
                "orders", null, typeof(ArgumentNullException)
            },
            {
                "orders", new ClientOptions
                {
                    RestartDelay = TimeSpan.FromMilliseconds(-1),
                },
                typeof(ArgumentOutOfRangeException)
            },
            {
                "orders", new ClientOptions
                {
                    OnAssignmentDelay = TimeSpan.FromSeconds(-1),
                },
                typeof(ArgumentOutOfRangeException)
            },
            {
                "orders", new ClientOptions
                {
                    ClientRecordRetention = TimeSpan.FromSeconds(-1),
                },
                typeof(ArgumentOutOfRangeException)
            },
        };

    [Fact]
    public async Task AnAsyncStopHandler_CompletesBeforeTheNodeRecordsWaiting()
    {
        // granted at once, stop requested after 2 s
        var (provider, clients) = SqlServerFollowerFakes.Create(
            Expiry,
            Heartbeat,
            TimeSpan.Zero,
            TimeSpan.FromSeconds(2)
        );
        await using var client = new RebalancerClient(provider);
        TimeSpan? handlerDone = null;
        client.AddOnUnassignmentHandler(async _ =>
            {
                await Task.Delay(500, CancellationToken.None);
                handlerDone = clients.Elapsed;
            }
        );

        await client.StartAsync("orders", new ClientOptions());
        await SqlServerFollowerFakes.WaitUntilAsync(
            () => clients.StatusWrites.Count(x => x.Status == ClientStatus.Waiting) > 0,
            "the node never recorded its stop",
            TimeSpan.FromSeconds(15)
        );

        var waitingAt = clients.StatusWrites.First(x => x.Status == ClientStatus.Waiting).At;
        Assert.NotNull(handlerDone);
        Assert.True(handlerDone <= waitingAt, $"handler done at {handlerDone}, Waiting recorded at {waitingAt}");
    }

    [Fact]
    public async Task EventHandlersRunFirst_ThenAsyncHandlers_InRegistrationOrder()
    {
        var (provider, _) = SqlServerFollowerFakes.Create(Expiry, Heartbeat, TimeSpan.Zero);
        await using var client = new RebalancerClient(provider);
        var calls = new List<string>();
        client.AddOnAssignmentHandler(async (args, _) =>
            {
                await Task.Yield();
                lock (calls)
                {
                    calls.Add($"async1:{string.Join(",", args.Resources)}");
                }
            }
        );
        client.AddOnAssignmentHandler((_, _) =>
            {
                lock (calls)
                {
                    calls.Add("async2");
                }

                return Task.CompletedTask;
            }
        );
        client.OnAssignment += (_, _) =>
        {
            lock (calls)
            {
                calls.Add("event");
            }
        };

        await client.StartAsync("orders", new ClientOptions());
        await client.WaitForAssignmentAsync(new CancellationTokenSource(TimeSpan.FromSeconds(15)).Token);
        await SqlServerFollowerFakes.WaitUntilAsync(
            () =>
            {
                lock (calls)
                {
                    return calls.Count == 3;
                }
            },
            "not every handler ran",
            TimeSpan.FromSeconds(5)
        );

        lock (calls)
        {
            Assert.Equal(["event", "async1:r1", "async2",], calls);
        }
    }

    [Fact]
    public async Task AHangingAssignmentHandler_IsCancelledWhenTheClientStops()
    {
        var (provider, _) = SqlServerFollowerFakes.Create(Expiry, Heartbeat, TimeSpan.Zero);
        await using var client = new RebalancerClient(provider);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var unassigned = 0;
        client.AddOnAssignmentHandler(async (_, token) =>
            {
                entered.TrySetResult();
                await Task.Delay(Timeout.Infinite, token);
            }
        );
        // counted across threads with Interlocked, read with Volatile.Read below
        // ReSharper disable once AccessToModifiedClosure
        client.OnUnassignment += (_, _) => Interlocked.Increment(ref unassigned);

        await client.StartAsync("orders", new ClientOptions());
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
        var sw = Stopwatch.StartNew();
        await client.StopAsync(TimeSpan.FromSeconds(30));

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"the stop took {sw.Elapsed}");
        Assert.Equal(ClientState.Stopped, client.GetCurrentState());
        Assert.Equal(1, Volatile.Read(ref unassigned)); // the cancelled start is not an error, and the stop ran
    }

    [Fact]
    public async Task WaitForAssignmentAsync_ReturnsTheAssignment()
    {
        var (provider, _) = SqlServerFollowerFakes.Create(Expiry, Heartbeat, TimeSpan.FromSeconds(1));
        await using var client = new RebalancerClient(provider);
        await client.StartAsync("orders", new ClientOptions());

        var assigned = await client.WaitForAssignmentAsync(new CancellationTokenSource(TimeSpan.FromSeconds(15)).Token);

        Assert.Equal(ClientState.Assigned, assigned.ClientState);
        Assert.Equal(SqlServerFollowerFakes.GrantingClients.Resources, assigned.Resources);
    }

    [Fact]
    public async Task WaitForAssignmentAsync_ReturnsStopped_AfterAStop()
    {
        var (provider, _) = SqlServerFollowerFakes.Create(Expiry, Heartbeat, TimeSpan.FromHours(1));
        await using var client = new RebalancerClient(provider);
        await client.StartAsync("orders", new ClientOptions());
        await client.StopAsync(TimeSpan.FromSeconds(5));

        var assigned = await client.WaitForAssignmentAsync(new CancellationTokenSource(TimeSpan.FromSeconds(5)).Token);

        Assert.Equal(ClientState.Stopped, assigned.ClientState);
        Assert.Empty(assigned.Resources);
    }

    [Fact]
    public async Task WaitForAssignmentAsync_ReturnsAborted_ForAClientThatGaveUp()
    {
        var provider = new SqlServerProvider(
            "Server=tcp:127.0.0.1,1;Connect Timeout=1;Trust Server Certificate=true;",
            null,
            new FailingLeases(),
            null,
            new NoClients()
        );
        await using var client = new RebalancerClient(provider);
        await client.StartAsync(
            "orders",
            new ClientOptions
            {
                AutoRecoveryOnError = false,
            }
        );

        var assigned = await client.WaitForAssignmentAsync(new CancellationTokenSource(TimeSpan.FromSeconds(10)).Token);

        Assert.Equal(ClientState.Aborted, assigned.ClientState);
    }

    [Fact]
    public async Task WaitForAssignmentAsync_HonoursCancellation()
    {
        var (provider, _) = SqlServerFollowerFakes.Create(Expiry, Heartbeat, TimeSpan.FromHours(1));
        await using var client = new RebalancerClient(provider);
        await client.StartAsync("orders", new ClientOptions());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            client.WaitForAssignmentAsync(new CancellationTokenSource(TimeSpan.FromMilliseconds(300)).Token)
        );
    }

    [Fact]
    public async Task DisposeAsync_StopsWithinFiveSeconds_AndDisposesTheProvider()
    {
        var provider = new NeverCompletingProvider();
        var client = new RebalancerClient(provider);
        await client.StartAsync("orders", new ClientOptions());
        var sw = Stopwatch.StartNew();

        await client.DisposeAsync();

        Assert.InRange(sw.Elapsed, TimeSpan.FromSeconds(4.5), TimeSpan.FromSeconds(8));
        Assert.True(provider.Token.IsCancellationRequested);
        Assert.Equal(1, provider.DisposeCount);
        await client.DisposeAsync(); // idempotent
        Assert.Equal(1, provider.DisposeCount);
    }

    [Theory]
    [MemberData(nameof(InvalidStarts))]
    public async Task StartAsync_RejectsInvalidArguments_BeforeTheProviderStarts(
        string? group,
        ClientOptions? options,
        Type expected
    )
    {
        var provider = new NeverCompletingProvider();
        await using var client = new RebalancerClient(provider);

        var thrown = await Assert.ThrowsAnyAsync<ArgumentException>(() => client.StartAsync(group!, options!));

        Assert.IsType(expected, thrown);
        Assert.False(provider.Started);
    }

    private sealed class NeverCompletingProvider : IRebalancerProvider, IDisposable
    {
        public bool Started { get; private set; }
        public int DisposeCount { get; private set; }
        public CancellationToken Token { get; private set; }

        public void Dispose() => DisposeCount++;

        public Task StartAsync(
            string group,
            OnChangeActions onChangeActions,
            CancellationToken token,
            ClientOptions clientOptions
        )
        {
            Started = true;
            Token = token;
            return Task.CompletedTask;
        }

        public Task RecreateClientAsync() => Task.CompletedTask;
        public Task WaitForCompletionAsync() => new TaskCompletionSource().Task;

        public AssignedResources GetAssignedResources() => new()
        {
            Resources = [],
            ClientState = ClientState.PendingAssignment,
        };

        public ClientState GetState() => ClientState.PendingAssignment;
    }

    private sealed class FailingLeases : ILeaseService
    {
        public Task<LeaseResponse> TryAcquireLeaseAsync(AcquireLeaseRequest request) =>
            Task.FromResult(
                new LeaseResponse
                {
                    Result = LeaseResult.Error,
                }
            );

        public Task<LeaseResponse> TryRenewLeaseAsync(RenewLeaseRequest request) => throw new NotSupportedException();
        public Task RelinquishLeaseAsync(RelinquishLeaseRequest request) => Task.CompletedTask;
    }

    private sealed class NoClients : IClientService
    {
        public Task CreateClientAsync(string resourceGroup, Guid clientId) => Task.CompletedTask;
        public Task SetClientStatusAsync(Guid clientId, ClientStatus clientStatus) => Task.CompletedTask;
        public Task DeleteClientAsync(Guid clientId) => Task.CompletedTask;
        public Task<List<Client>> GetActiveClientsAsync(string resourceGroup) => throw new NotSupportedException();
        public Task<Client> KeepAliveAsync(Guid clientId) => throw new NotSupportedException();

        public Task<ModifyClientResult> StopActivityAsync(int fencingToken, List<Client> clients) =>
            throw new NotSupportedException();

        public Task<ModifyClientResult> StartActivityAsync(int fencingToken, List<ClientStartRequest> requests) =>
            throw new NotSupportedException();
    }
}
