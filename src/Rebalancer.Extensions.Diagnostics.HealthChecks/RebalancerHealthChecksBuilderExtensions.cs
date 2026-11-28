using Microsoft.Extensions.Diagnostics.HealthChecks;
using Rebalancer.Core;
using Rebalancer.Extensions.Diagnostics.HealthChecks;
using System;

// ReSharper disable once CheckNamespace
namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Registers <see cref="RebalancerClientHealthCheck" /> (ADR-0023).</summary>
public static class RebalancerHealthChecksBuilderExtensions
{
    /// <summary>Adds a health check for the host's own <paramref name="client" />.</summary>
    /// <param name="builder">The health checks builder to add the check to.</param>
    /// <param name="name">The name of the health check.</param>
    /// <param name="client">The client whose state the check reports.</param>
    /// <param name="pendingThreshold">How long PendingAssignment may last before Degraded; default 2 minutes.</param>
    public static IHealthChecksBuilder AddRebalancerClient(
        this IHealthChecksBuilder builder,
        string name,
        RebalancerClient client,
        TimeSpan? pendingThreshold = null
    ) => builder.AddCheck(name, new RebalancerClientHealthCheck(client, pendingThreshold));

    /// <summary>
    ///     Adds a health check for the hosted client of <paramref name="resourceGroup" /> (ADR-0039,
    ///     <c>AddRebalancerHostedClient</c>): the keyed <see cref="RebalancerClient" /> of that group.
    /// </summary>
    /// <remarks>
    ///     One check instance per group, created on the first health check run: an <c>OnAborted</c> raised before that
    ///     run is not seen (a final abort still reports <see cref="ClientState.Aborted" />), and a pending assignment is timed
    ///     from that run.
    /// </remarks>
    /// <param name="builder">The health checks builder to add the check to.</param>
    /// <param name="resourceGroup">The resource group of the hosted client.</param>
    /// <param name="name">The name of the health check; default <c>rebalancer-{resourceGroup}</c>.</param>
    /// <param name="pendingThreshold">How long PendingAssignment may last before Degraded; default 2 minutes.</param>
    public static IHealthChecksBuilder AddRebalancerHostedClient(
        this IHealthChecksBuilder builder,
        string resourceGroup,
        string? name = null,
        TimeSpan? pendingThreshold = null
    )
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrEmpty(resourceGroup);
        // one instance per group: the check keeps state from the client's events, so the registration's factory, which
        // runs on every health check, must not create a new one
        builder.Services.AddKeyedSingleton(
            resourceGroup,
            (sp, _) => new RebalancerClientHealthCheck(
                sp.GetRequiredKeyedService<RebalancerClient>(resourceGroup),
                pendingThreshold
            )
        );
        return builder.Add(
            new HealthCheckRegistration(
                name ?? $"rebalancer-{resourceGroup}",
                sp => sp.GetRequiredKeyedService<RebalancerClientHealthCheck>(resourceGroup),
                null,
                null
            )
        );
    }
}
