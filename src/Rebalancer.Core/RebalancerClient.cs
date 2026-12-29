using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Rebalancer.Core;

/// <summary>Creates a Rebalancer client node that participates in a resource group</summary>
public class RebalancerClient : IDisposable, IAsyncDisposable
{
    // how long Dispose and DisposeAsync wait for the stop handlers of a client that was not stopped first
    private static readonly TimeSpan DisposeStopTimeout = TimeSpan.FromSeconds(5);

    // ADR-0038: async handlers, run after the events' handlers, in registration order
    private readonly List<Func<OnAssignmentArgs, CancellationToken, Task>> assignmentHandlers = new();
    private readonly object handlersLock = new();
    private readonly IRebalancerProvider rebalancerProvider;
    private readonly object startLock = new();

    // ADR-0038: cancelled when a stop gives up waiting (StopAsync's timeout, Dispose's 5 s), for the unassignment
    // handlers still running
    private readonly CancellationTokenSource stopGaveUp = new();
    private readonly List<Func<CancellationToken, Task>> unassignmentHandlers = new();

    // telemetry (ADR-0022): set by StartAsync; unassignedSince is a Stopwatch timestamp, 0 while assigned
    private string backend = string.Empty;

    // cancelled when a stop begins: tells the provider to stop, and is the assignment handlers' token (ADR-0038)
    private CancellationTokenSource? cts;
    private string currentResourceGroup = string.Empty;

    private bool disposed;
    private bool starting;
    private bool stopped;
    private long unassignedSince;

    /// <summary>Uses the supplied provider, created directly or by the dependency injection extensions (ADR-0013).</summary>
    /// <param name="rebalancerProvider">Non-null coordination backend.</param>
    public RebalancerClient(IRebalancerProvider rebalancerProvider)
    {
        this.rebalancerProvider = rebalancerProvider ?? throw new ArgumentNullException(nameof(rebalancerProvider));
    }

    /// <summary>
    ///     The same as <see cref="Dispose" /> without blocking a thread (ADR-0038): a client that was not stopped is
    ///     stopped with the same 5 second bound, then the provider is disposed. Call <see cref="StopAsync(TimeSpan)" /> first
    ///     to allow a longer stop.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        if (disposed)
        {
            return;
        }

        if (!stopped && cts is { } source)
        {
            source.Cancel(); // signals provider to stop
            try
            {
                await WaitForStopAsync(DisposeStopTimeout, CancellationToken.None);
            }
            catch (Exception)
            {
                // a faulted provider must not make DisposeAsync throw, as Dispose
            }
        }

        // a host's own provider may implement IAsyncDisposable, though none in this solution does
        // ReSharper disable once SuspiciousTypeConversion.Global
        if (rebalancerProvider is IAsyncDisposable asyncDisposable)
        {
            await asyncDisposable.DisposeAsync();
        }
        else
        {
            (rebalancerProvider as IDisposable)?.Dispose();
        }

        stopped = true;
        disposed = true;
    }

    /// <summary>
    ///     If StopAsync has not previously been called it initiates a shutdown of the node, but leaves only 5 seconds for
    ///     shutdown, which includes invoking your <see cref="OnUnassignment" /> event handlers. For more control, use the
    ///     StopAsync method where you can specify a longer and safer shutdown timeout.
    /// </summary>
    /// <remarks>
    ///     The client owns its provider: if the provider implements <see cref="IDisposable" /> (e.g. RedisProvider, which
    ///     holds a connection), it is disposed here, also when StopAsync was called first. Do not share one provider instance
    ///     between clients (ADR-0016).
    /// </remarks>
    public void Dispose()
    {
        if (!disposed)
        {
            if (!stopped && cts is { } source)
            {
                source.Cancel(); // signals provider to stop
                var completionTask = Task.Run(async () => await rebalancerProvider.WaitForCompletionAsync());
                try
                {
                    if (!completionTask.Wait(DisposeStopTimeout))
                    {
                        stopGaveUp.Cancel();
                    }
                }
                catch (AggregateException)
                {
                    // a faulted provider must not make Dispose throw
                }
            }

            // stopping first and disposing later (e.g. StopAsync inside a using block) must still release the provider
            (rebalancerProvider as IDisposable)?.Dispose();
            stopped = true;
            disposed = true;
        }
    }

    /// <summary>Called when a rebalancing is triggered</summary>
    public event EventHandler? OnUnassignment;

    /// <summary>Called once the node has been assigned new resources</summary>
    public event EventHandler<OnAssignmentArgs>? OnAssignment;

    /// <summary>Called when the provider reports an error.</summary>
    /// <remarks>
    ///     Whether the client still takes part afterwards depends on the backend and on
    ///     <see cref="ClientOptions.AutoRecoveryOnError" />:
    ///     <list type="bullet">
    ///         <item>
    ///             ZooKeeper raises it only when the client gives up; the client no longer takes part, and
    ///             <see cref="GetCurrentState" /> returns <see cref="ClientState.Aborted" />.
    ///         </item>
    ///         <item>
    ///             SQL Server, PostgreSQL and Redis raise it for every error. With auto-recovery the client restarts after
    ///             <see cref="ClientOptions.RestartDelay" /> and takes part again (<see cref="OnAssignment" /> follows);
    ///             without it the client gives up and, since 4.2.0, reports <see cref="ClientState.Aborted" />.
    ///         </item>
    ///     </list>
    ///     To know whether the client still takes part, check <see cref="GetCurrentState" /> rather than this event.
    /// </remarks>
    public event EventHandler<OnAbortedArgs>? OnAborted;

    /// <summary>
    ///     Adds an async handler that runs, and is awaited, after the <see cref="OnAssignment" /> handlers (ADR-0038).
    ///     Its token is cancelled when the client begins to stop, so a start that hangs lets the stop proceed.
    /// </summary>
    /// <remarks>
    ///     The provider waits for the handler on its own thread-pool thread, as it waits for event handlers. An exception
    ///     is treated as one from an event handler: SQL Server, PostgreSQL and Redis restart the client per
    ///     <see cref="ClientOptions.AutoRecoveryOnError" />; ZooKeeper terminates it.
    /// </remarks>
    public void AddOnAssignmentHandler(Func<OnAssignmentArgs, CancellationToken, Task> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        lock (handlersLock)
        {
            assignmentHandlers.Add(handler);
        }
    }

    /// <summary>
    ///     Adds an async handler that runs after the <see cref="OnUnassignment" /> handlers (ADR-0038). It is awaited
    ///     before the node confirms its stop, so the coordinator never reassigns a resource it still processes. Its token is
    ///     cancelled when a stop gives up waiting (the timeout of <see cref="StopAsync(TimeSpan)" />, or the 5 seconds of
    ///     <see cref="Dispose" />).
    /// </summary>
    public void AddOnUnassignmentHandler(Func<CancellationToken, Task> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        lock (handlersLock)
        {
            unassignmentHandlers.Add(handler);
        }
    }

    /// <summary>Starts the node</summary>
    /// <param name="resourceGroup">The id of the resource group</param>
    /// <param name="clientOptions">Recovery and assignment-delay options of this node</param>
    /// <exception cref="ArgumentNullException"><paramref name="resourceGroup" /> or <paramref name="clientOptions" /> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="resourceGroup" /> is empty.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    ///     A delay or the retention of <paramref name="clientOptions" /> is
    ///     negative.
    /// </exception>
    /// <exception cref="RebalancerException">
    ///     The client is already started, was stopped, or gave up after an error (
    ///     <see cref="ClientState.Aborted" />; ZooKeeper can start again then). After a start that failed (e.g. the store was
    ///     down) it can be called again.
    /// </exception>
    public async Task StartAsync(string resourceGroup, ClientOptions clientOptions)
    {
        // ADR-0038: fail here, not later on a background thread
        ArgumentException.ThrowIfNullOrEmpty(resourceGroup);
        ArgumentNullException.ThrowIfNull(clientOptions);
        ClientOptions.Validate(clientOptions);

        // PRB-0016: refused before anything changes, or a later stop would signal a token the provider does not watch
        CancellationTokenSource source = new();
        lock (startLock)
        {
            if (stopped || disposed)
            {
                throw new RebalancerException("The client was stopped; create a new client to start again");
            }

            if (starting || (cts != null && GetCurrentState() != ClientState.Aborted))
            {
                throw new RebalancerException("The client was already started");
            }

            starting = true;
            cts = source;
        }

        backend = RebalancerTelemetry.BackendOf(rebalancerProvider);
        currentResourceGroup = resourceGroup;
        OnChangeActions onChangeActions = new();
        onChangeActions.AddOnStartAction(StartActivity);
        onChangeActions.AddOnStopAction(StopActivity);
        onChangeActions.AddOnAbortAction(Abort);
        try
        {
            await rebalancerProvider.StartAsync(resourceGroup, onChangeActions, source.Token, clientOptions);
        }
        catch
        {
            cts = null; // PRB-0016: nothing was started, so the host may try again
            throw;
        }
        finally
        {
            starting = false;
        }
    }

    public async Task RecreateClientAsync() => await rebalancerProvider.RecreateClientAsync();

    /// <summary>Blocks until the cancellation token is cancelled or the client stops or aborts.</summary>
    /// <param name="token">
    ///     A CancellationToken that once cancelled will cause the client to stop participating in the resource
    ///     group and terminate.
    /// </param>
    /// <param name="maxStopTime">
    ///     If the cancellation token is cancelled, the maximum time to allow the client to safely
    ///     shutdown.
    /// </param>
    /// <returns></returns>
    public async Task BlockAsync(CancellationToken token, TimeSpan maxStopTime)
    {
        while (!token.IsCancellationRequested)
        {
            switch (GetCurrentState())
            {
                case ClientState.PendingAssignment:
                case ClientState.Assigned:
                    await Task.Delay(100);
                    break;
                default:
                    return;
            }
        }

        await StopAsync(maxStopTime);
    }

    /// <summary>
    ///     Waits, without blocking a thread, until the client is assigned (resources or none), or has stopped or aborted,
    ///     and returns that assignment (ADR-0038; the states of ADR-0007). It replaced the providers' blocking
    ///     <c>GetAssignedResources(CancellationToken)</c>, removed in 7.0 (ADR-0045).
    /// </summary>
    /// <exception cref="OperationCanceledException"><paramref name="token" /> was cancelled first.</exception>
    public async Task<AssignedResources> WaitForAssignmentAsync(CancellationToken token)
    {
        while (true)
        {
            // the state first: a provider that has not started may not report resources yet (ZooKeeper)
            if (GetCurrentState() is ClientState.Assigned or ClientState.Aborted or ClientState.Stopped)
            {
                var assigned = GetAssignedResources();
                if (assigned.ClientState is ClientState.Assigned or ClientState.Aborted or ClientState.Stopped)
                {
                    return assigned;
                }
            }

            await Task.Delay(100, token);
        }
    }

    /// <summary>
    ///     Returns the current state of the client and any assigned resources. If the client is pending assignment or not
    ///     in an active state then the resources collection will be empty.
    /// </summary>
    /// <returns>The assigned resources and state of the client</returns>
    public AssignedResources GetAssignedResources() => rebalancerProvider.GetAssignedResources();

    /// <summary>Get the current state of the client</summary>
    /// <returns>The state of the client</returns>
    public ClientState GetCurrentState() => rebalancerProvider.GetState();

    /// <summary>
    ///     Shuts down the client context, including invoking the <see cref="OnUnassignment" /> event handlers. It will
    ///     block until all handlers have finished executing.
    /// </summary>
    /// <returns></returns>
    public async Task StopAsync()
    {
        if (!stopped)
        {
            if (cts is { } source)
            {
                source.Cancel(); // signals provider to stop
                await rebalancerProvider.WaitForCompletionAsync();
            }

            stopped = true;
        }
    }

    /// <summary>
    ///     Shuts down the client context, including invoking the <see cref="OnUnassignment" /> event handlers. It will
    ///     block until all handlers have finished executing or the timeout has been reached.
    /// </summary>
    /// <returns></returns>
    public Task StopAsync(TimeSpan timeout) => StopAsync(timeout, CancellationToken.None);

    /// <summary>
    ///     Shuts down the client context, including invoking the <see cref="OnUnassignment" /> event handlers. It will
    ///     block until all handlers have finished executing, the timeout has been reached, or the cancellation token has been
    ///     cancelled.
    /// </summary>
    /// <returns></returns>
    public async Task StopAsync(TimeSpan timeout, CancellationToken token)
    {
        if (!stopped)
        {
            if (cts is { } source)
            {
                source.Cancel(); // signals provider to stop
                await WaitForStopAsync(timeout, token);
            }

            stopped = true;
        }
    }

    // waits for the provider to complete, until the timeout or the token; then cancels the token of the unassignment
    // handlers still running (ADR-0038). A provider fault propagates if the provider completed in time.
    private async Task WaitForStopAsync(TimeSpan timeout, CancellationToken token)
    {
        var completionTask = rebalancerProvider.WaitForCompletionAsync();
        if (await Task.WhenAny(completionTask, Task.Delay(timeout, token)) == completionTask)
        {
            await completionTask;
        }
        else
        {
            stopGaveUp.Cancel();
        }
    }

    private void StopActivity()
    {
        RebalancerTelemetry.RecordUnassignment(backend, currentResourceGroup);
        Interlocked.CompareExchange(ref unassignedSince, Stopwatch.GetTimestamp(), 0);
        RaiseOnUnassignment(EventArgs.Empty);

        // ADR-0038: awaited here, on the provider's thread, so the node confirms its stop only after they finish
        foreach (var handler in Snapshot(unassignmentHandlers))
        {
            RunToCompletion(() => handler(stopGaveUp.Token), stopGaveUp.Token);
        }
    }

    protected virtual void RaiseOnUnassignment(EventArgs e) => OnUnassignment?.Invoke(this, e);

    private void Abort(string message, Exception? ex) => RaiseOnAbort(new OnAbortedArgs(message, ex));

    protected virtual void RaiseOnAbort(OnAbortedArgs e) => OnAborted?.Invoke(this, e);

    private void StartActivity(IList<string> resources)
    {
        RebalancerTelemetry.RecordAssignment(backend, currentResourceGroup);
        var since = Interlocked.Exchange(ref unassignedSince, 0);
        if (since != 0)
        {
            RebalancerTelemetry.RecordUnassignedDuration(
                backend,
                currentResourceGroup,
                TimeSpan.FromSeconds((Stopwatch.GetTimestamp() - since) / (double)Stopwatch.Frequency)
            );
        }

        var args = new OnAssignmentArgs(resources);
        RaiseOnAssignments(args);

        // ADR-0038: awaited on the provider's thread, as the event handlers are
        var token = cts!.Token; // StartAsync creates it before it registers this callback
        foreach (var handler in Snapshot(assignmentHandlers))
        {
            RunToCompletion(() => handler(args, token), token);
        }
    }

    protected virtual void RaiseOnAssignments(OnAssignmentArgs e) => OnAssignment?.Invoke(this, e);

    // waits for an async handler on the provider's thread; a handler that gave up because its own token was cancelled
    // did what the token asked, so that is not an error (any other exception propagates as an event handler's would)
    private static void RunToCompletion(Func<Task> handler, CancellationToken token)
    {
        try
        {
            handler().GetAwaiter().GetResult();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
    }

    private List<T> Snapshot<T>(List<T> handlers)
    {
        lock (handlersLock)
        {
            return handlers.ToList();
        }
    }
}
