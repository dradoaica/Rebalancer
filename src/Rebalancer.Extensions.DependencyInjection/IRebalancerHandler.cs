using Rebalancer.Core;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Rebalancer.Extensions.DependencyInjection;

/// <summary>
///     What a hosted client (
///     <see cref="HostedRebalancerServiceCollectionExtensions.AddRebalancerHostedClient{THandler}" />, ADR-0039) does with
///     its assignments. Resolved from the container in a new scope for each call.
/// </summary>
public interface IRebalancerHandler
{
    /// <summary>
    ///     Starts processing <paramref name="resources" /> (possibly none). <paramref name="token" /> is cancelled when
    ///     the client begins to stop (ADR-0038).
    /// </summary>
    Task OnAssignmentAsync(IList<string> resources, CancellationToken token);

    /// <summary>
    ///     Stops processing every resource of the last assignment. The node confirms its stop only after this completes,
    ///     so the resources are not reassigned while it runs. <paramref name="token" /> is cancelled when the host's shutdown
    ///     timeout elapses during a stop.
    /// </summary>
    Task OnUnassignmentAsync(CancellationToken token);

    /// <summary>The provider reported an error (see <see cref="RebalancerClient.OnAborted" /> for what follows).</summary>
    void OnAborted(OnAbortedArgs args);
}
