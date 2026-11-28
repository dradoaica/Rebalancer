using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Rebalancer.Core;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Rebalancer.Extensions.DependencyInjection;

/// <summary>A <see cref="RebalancerClient" /> whose lifetime is the host's (ADR-0039).</summary>
public static class HostedRebalancerServiceCollectionExtensions
{
    /// <summary>
    ///     Registers a client for <paramref name="resourceGroup" /> that starts with the host and stops, its unassignment
    ///     handler included, before the host exits: a keyed singleton <see cref="RebalancerClient" /> (key: the resource
    ///     group), an <see cref="IHostedService" /> that runs it, and <typeparamref name="THandler" /> (scoped, unless already
    ///     registered) for its assignments.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="resourceGroup">The resource group; one hosted client per group.</param>
    /// <param name="provider">
    ///     Creates the client's provider; when null, one <see cref="IRebalancerProvider" /> is resolved
    ///     from the container (e.g. registered by AddRebalancerSqlServer). The client owns and disposes it (ADR-0016).
    /// </param>
    /// <param name="configure">Sets the client's options; validated when the host starts (ADR-0038).</param>
    /// <exception cref="InvalidOperationException">A hosted client for the group is already registered.</exception>
    public static IServiceCollection AddRebalancerHostedClient<THandler>(
        this IServiceCollection services,
        string resourceGroup,
        Func<IServiceProvider, IRebalancerProvider>? provider = null,
        Action<ClientOptions>? configure = null
    )
        where THandler : class, IRebalancerHandler
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrEmpty(resourceGroup);
        if (services.Any(x => x.IsKeyedService &&
                              x.ServiceType == typeof(RebalancerClient) &&
                              Equals(x.ServiceKey, resourceGroup)
            ))
        {
            throw new InvalidOperationException(
                $"A hosted Rebalancer client for the resource group '{resourceGroup}' is already registered."
            );
        }

        services.TryAddScoped<THandler>();
        services.AddKeyedSingleton(resourceGroup, (sp, _) => CreateClient<THandler>(sp, provider));
        // not AddHostedService: with a factory it keeps one registration per implementation type, so a second group's
        // service would be dropped
        services.AddSingleton<IHostedService>(sp => new RebalancerHostedService(
                sp.GetRequiredKeyedService<RebalancerClient>(resourceGroup),
                resourceGroup,
                configure
            )
        );
        return services;
    }

    private static RebalancerClient CreateClient<THandler>(
        IServiceProvider services,
        Func<IServiceProvider, IRebalancerProvider>? provider
    )
        where THandler : class, IRebalancerHandler
    {
        var client = new RebalancerClient(
            provider?.Invoke(services) ?? services.GetRequiredService<IRebalancerProvider>()
        );
        client.AddOnAssignmentHandler(async (args, token) =>
            {
                await using var scope = services.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<THandler>().OnAssignmentAsync(args.Resources, token);
            }
        );
        client.AddOnUnassignmentHandler(async token =>
            {
                await using var scope = services.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<THandler>().OnUnassignmentAsync(token);
            }
        );
        // the provider raises OnAborted synchronously and logs what it throws
        client.OnAborted += (_, args) =>
        {
            var scope = services.CreateAsyncScope();
            try
            {
                scope.ServiceProvider.GetRequiredService<THandler>().OnAborted(args);
            }
            finally
            {
                scope.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        };
        return client;
    }
}

/// <summary>Starts a hosted client with the host and stops it within the host's shutdown timeout (ADR-0039).</summary>
internal sealed class RebalancerHostedService : IHostedService
{
    private readonly Action<ClientOptions>? configure;

    public RebalancerHostedService(RebalancerClient client, string resourceGroup, Action<ClientOptions>? configure)
    {
        Client = client;
        ResourceGroup = resourceGroup;
        this.configure = configure;
    }

    public RebalancerClient Client { get; }
    public string ResourceGroup { get; }

    // does not wait for an assignment: the host starts, and the client is assigned when its group rebalances
    public Task StartAsync(CancellationToken cancellationToken)
    {
        var options = new ClientOptions();
        configure?.Invoke(options);
        return Client.StartAsync(ResourceGroup, options);
    }

    // the host cancels the token when its shutdown timeout elapses; until then the stop waits for the handlers
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await Client.StopAsync(Timeout.InfiniteTimeSpan, cancellationToken);
        await Client.DisposeAsync();
    }
}
