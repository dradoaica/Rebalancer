using Rebalancer.Core;
using Rebalancer.LeaseCoordination.Clients;
using Rebalancer.LeaseCoordination.Leases;
using Rebalancer.SqlServer;
using Xunit;

namespace Rebalancer.UnitTests;

/// <summary>
///     PRB-0010: when the leadership task fails while the role task is still starting the handlers, the handlers are
///     stopped after they started, never before. Otherwise they keep running after the error, and a later grant raises
///     OnAssignment again without an OnUnassignment in between.
/// </summary>
public sealed class ErrorPathStopOrderTests
{
    private static readonly TimeSpan Heartbeat = TimeSpan.FromSeconds(1);

    [Fact]
    public async Task ALeaderFault_DuringAStart_StopsTheHandlersAfterTheyStarted()
    {
        var leases = new DeniedThenFailingLeases(Heartbeat);
        var clients = new GrantWithSlowActivation();
        var provider = new SqlServerProvider(
            "Server=tcp:127.0.0.1,1;Connect Timeout=1;Trust Server Certificate=true;",
            null,
            leases,
            null,
            clients
        );
        using var client = new RebalancerClient(provider);
        var events = new List<string>();
        client.OnAssignment += (_, e) =>
        {
            lock (events)
            {
                events.Add($"start:{string.Join(",", e.Resources)}");
            }
        };
        client.OnUnassignment += (_, _) =>
        {
            lock (events)
            {
                events.Add("stop");
            }
        };

        await client.StartAsync(
            "orders",
            new ClientOptions
            {
                AutoRecoveryOnError = false,
            }
        );

        // the follower saw its grant and is recording itself Active; meanwhile the lease request fails
        await clients.ActivationEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        leases.FailFromNowOn();
        await SqlServerFollowerFakes.WaitUntilAsync(
            () => leases.Failures > 0,
            "the lease request did not fail",
            TimeSpan.FromSeconds(10)
        );
        // give the error path time to run (before PRB-0010 it stopped the handlers here, before they started)
        await Task.Delay(TimeSpan.FromSeconds(1));
        clients.ReleaseActivation();

        await SqlServerFollowerFakes.WaitUntilAsync(
            () => client.GetCurrentState() == ClientState.Aborted,
            "the client did not abort",
            TimeSpan.FromSeconds(10)
        );
        await SqlServerFollowerFakes.WaitUntilAsync(
            () =>
            {
                lock (events)
                {
                    return events.Count >= 2;
                }
            },
            "the handlers were not both started and stopped",
            TimeSpan.FromSeconds(5)
        );
        // a late start would land here, after the abort
        await Task.Delay(TimeSpan.FromMilliseconds(500));

        lock (events)
        {
            Assert.Equal(["start:r1", "stop",], events);
        }
    }

    // review of the PRB-0010 fix: only the role task starts handlers, so the error path must not also wait for a lease
    // call in flight (it takes no token and may run for a connect timeout) while no keep-alive is sent
    [Fact]
    public async Task ARoleFault_StopsTheHandlers_WithoutWaitingForALeaseCallInFlight()
    {
        var leases = new DeniedThenSlowLeases(Heartbeat, TimeSpan.FromSeconds(8));
        var clients = new GrantThenFailingKeepAlive(TimeSpan.FromSeconds(1.5));
        var provider = new SqlServerProvider(
            "Server=tcp:127.0.0.1,1;Connect Timeout=1;Trust Server Certificate=true;",
            null,
            leases,
            null,
            clients
        );
        using var client = new RebalancerClient(provider);
        var stoppedAt = new TaskCompletionSource<DateTime>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.OnAssignment += (_, _) => started.TrySetResult();
        client.OnUnassignment += (_, _) => stoppedAt.TrySetResult(DateTime.UtcNow);

        await client.StartAsync(
            "orders",
            new ClientOptions
            {
                AutoRecoveryOnError = false,
            }
        );
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var faultAt = await clients.Failed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var stopped = await stoppedAt.Task.WaitAsync(TimeSpan.FromSeconds(15));

        Assert.True(leases.SlowCallInFlight, "the test needs a lease call in flight when the role task fails");
        Assert.True(
            stopped - faultAt < TimeSpan.FromSeconds(2),
            $"the handlers stopped {(stopped - faultAt).TotalSeconds:F1} s after the role task failed"
        );
    }

    // denies twice at once, then every call takes `slow` (a lease call stuck in a connect timeout)
    private sealed class DeniedThenSlowLeases(TimeSpan heartbeat, TimeSpan slow) : ILeaseService
    {
        private int calls;
        private volatile bool slowInFlight;
        public bool SlowCallInFlight => slowInFlight;

        public async Task<LeaseResponse> TryAcquireLeaseAsync(AcquireLeaseRequest request)
        {
            if (Interlocked.Increment(ref calls) > 2)
            {
                slowInFlight = true;
                await Task.Delay(slow);
            }

            return new LeaseResponse
            {
                Result = LeaseResult.Denied,
                Lease = new Lease
                {
                    ResourceGroup = request.ResourceGroup,
                    ClientId = Guid.NewGuid(),
                    FencingToken = 1,
                    // longer than the slow call, or losing contact (ADR-0049) would stop the handlers before the fault
                    ExpiryPeriod = TimeSpan.FromMinutes(1),
                    HeartbeatPeriod = heartbeat,
                },
            };
        }

        public Task<LeaseResponse> TryRenewLeaseAsync(RenewLeaseRequest request) => throw new NotSupportedException();
        public Task RelinquishLeaseAsync(RelinquishLeaseRequest request) => Task.CompletedTask;
    }

    // the first keep-alive grants r1; the second fails after `failAfter` (a store error on the role task)
    private sealed class GrantThenFailingKeepAlive(TimeSpan failAfter) : IClientService
    {
        private int keepAlives;
        private volatile int status = (int)ClientStatus.Waiting;
        public TaskCompletionSource<DateTime> Failed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task CreateClientAsync(string resourceGroup, Guid clientId) => Task.CompletedTask;
        public Task DeleteClientAsync(Guid clientId) => Task.CompletedTask;
        public Task<List<Client>> GetActiveClientsAsync(string resourceGroup) => throw new NotSupportedException();

        public async Task<Client> KeepAliveAsync(Guid clientId)
        {
            if (Interlocked.Increment(ref keepAlives) > 1)
            {
                await Task.Delay(failAfter);
                Failed.TrySetResult(DateTime.UtcNow);
                throw new InvalidOperationException("store error");
            }

            return new Client
            {
                ClientId = clientId,
                ClientStatus = (ClientStatus)status,
                CoordinatorStatus = CoordinatorStatus.ResourcesGranted,
                AssignedResources = ["r1",],
                FencingToken = 1,
            };
        }

        public Task SetClientStatusAsync(Guid clientId, ClientStatus clientStatus)
        {
            status = (int)clientStatus;
            return Task.CompletedTask;
        }

        public Task<ModifyClientResult> StopActivityAsync(int fencingToken, List<Client> clients) =>
            throw new NotSupportedException();

        public Task<ModifyClientResult> StartActivityAsync(int fencingToken, List<ClientStartRequest> requests) =>
            throw new NotSupportedException();
    }

    private sealed class DeniedThenFailingLeases(TimeSpan heartbeat) : ILeaseService
    {
        private volatile bool fail;
        private int failures;
        public int Failures => Volatile.Read(ref failures);

        public Task<LeaseResponse> TryAcquireLeaseAsync(AcquireLeaseRequest request)
        {
            if (!fail)
            {
                return Task.FromResult(
                    new LeaseResponse
                    {
                        Result = LeaseResult.Denied,
                        Lease = new Lease
                        {
                            ResourceGroup = request.ResourceGroup,
                            ClientId = Guid.NewGuid(),
                            FencingToken = 1,
                            ExpiryPeriod = TimeSpan.FromSeconds(5),
                            HeartbeatPeriod = heartbeat,
                        },
                    }
                );
            }

            Interlocked.Increment(ref failures);
            return Task.FromResult(
                new LeaseResponse
                {
                    Result = LeaseResult.Error,
                }
            );
        }

        public Task<LeaseResponse> TryRenewLeaseAsync(RenewLeaseRequest request) => throw new NotSupportedException();
        public Task RelinquishLeaseAsync(RelinquishLeaseRequest request) => Task.CompletedTask;

        public void FailFromNowOn() => fail = true;
    }

    /// <summary>Grants r1 to the follower; recording the follower Active waits until the test releases it.</summary>
    private sealed class GrantWithSlowActivation : IClientService
    {
        private readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private volatile int status = (int)ClientStatus.Waiting;

        public TaskCompletionSource ActivationEntered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task CreateClientAsync(string resourceGroup, Guid clientId) => Task.CompletedTask;
        public Task DeleteClientAsync(Guid clientId) => Task.CompletedTask;
        public Task<List<Client>> GetActiveClientsAsync(string resourceGroup) => throw new NotSupportedException();

        public Task<Client> KeepAliveAsync(Guid clientId) =>
            Task.FromResult(
                new Client
                {
                    ClientId = clientId,
                    ClientStatus = (ClientStatus)status,
                    CoordinatorStatus = CoordinatorStatus.ResourcesGranted,
                    AssignedResources = ["r1",],
                    FencingToken = 1,
                }
            );

        public async Task SetClientStatusAsync(Guid clientId, ClientStatus clientStatus)
        {
            if (clientStatus == ClientStatus.Active)
            {
                ActivationEntered.TrySetResult();
                await release.Task;
            }

            status = (int)clientStatus;
        }

        public Task<ModifyClientResult> StopActivityAsync(int fencingToken, List<Client> clients) =>
            throw new NotSupportedException();

        public Task<ModifyClientResult> StartActivityAsync(int fencingToken, List<ClientStartRequest> requests) =>
            throw new NotSupportedException();

        public void ReleaseActivation() => release.TrySetResult();
    }
}
