using Microsoft.Extensions.DependencyInjection;
using Rebalancer.Core;
using Rebalancer.Extensions.DependencyInjection;
using Rebalancer.LeaseCoordination.Clients;
using Rebalancer.PostgreSql;
using Rebalancer.Redis;
using Rebalancer.SqlServer;
using System.Reflection;
using Xunit;

namespace Rebalancer.UnitTests;

/// <summary>
///     Contract of 6.0 (ADR-0034): the types that no public signature used, deprecated in 5.2 (warning RBR0034), are
///     internal; <see cref="ClientNotFoundException" /> stays public, so a custom <see cref="IClientService" /> can report
///     a missing record and the client registers again. 6.1 (ADR-0038, ADR-0039): the additions, and the only
///     deprecations.
/// </summary>
public sealed class PublicApiContractTests
{
    private static readonly Type[] RemovedFromPublicApi =
    [
        typeof(IClientService).Assembly.GetType("Rebalancer.LeaseCoordination.Roles.ClientEvent")!,
        typeof(IClientService).Assembly.GetType("Rebalancer.LeaseCoordination.Roles.CoordinatorToken")!,
        typeof(IClientService).Assembly.GetType("Rebalancer.LeaseCoordination.Roles.EventType")!,
        typeof(IClientService).Assembly.GetType("Rebalancer.LeaseCoordination.Store.AssignmentStatus")!,
        typeof(RedisProvider).Assembly.GetType("Rebalancer.Redis.ResourceGroup")!,
        typeof(RedisProvider).Assembly.GetType("Rebalancer.Redis.Resources.Resource")!,
        typeof(RedisProvider).Assembly.GetType("Rebalancer.Redis.Utils.Constants")!,
        typeof(SqlServerProvider).Assembly.GetType("Rebalancer.SqlServer.Connections.ConnectionHelper")!,
    ];

    public static TheoryData<Type> RemovedFromPublicApiTypes => new(RemovedFromPublicApi);

    [Theory]
    [MemberData(nameof(RemovedFromPublicApiTypes))]
    public void TheTypesDeprecatedIn52_AreInternal(Type type)
    {
        Assert.False(type.IsPublic);
        Assert.Null(type.GetCustomAttribute<ObsoleteAttribute>());
    }

    [Fact]
    public void ClientNotFoundException_IsPublic_AndConstructibleByACustomClientService()
    {
        Assert.True(typeof(ClientNotFoundException).IsPublic);
        Assert.NotNull(typeof(ClientNotFoundException).GetConstructor([typeof(Guid),]));
        Assert.Null(typeof(ClientNotFoundException).GetCustomAttribute<ObsoleteAttribute>());
    }

    // ADR-0038 / ADR-0039 (6.1): the additions stay; removing or changing one is a breaking change for 7.0 only
    [Fact]
    public void TheAdditionsOf61_ArePublic()
    {
        var client = typeof(RebalancerClient);
        Assert.True(typeof(IAsyncDisposable).IsAssignableFrom(client));
        Assert.Equal(typeof(ValueTask), client.GetMethod("DisposeAsync", Type.EmptyTypes)?.ReturnType);
        Assert.Equal(
            typeof(Task<AssignedResources>),
            client.GetMethod("WaitForAssignmentAsync", [typeof(CancellationToken),])?.ReturnType
        );
        Assert.NotNull(
            client.GetMethod("AddOnAssignmentHandler", [typeof(Func<OnAssignmentArgs, CancellationToken, Task>),])
        );
        Assert.NotNull(client.GetMethod("AddOnUnassignmentHandler", [typeof(Func<CancellationToken, Task>),]));

        var hosted = typeof(HostedRebalancerServiceCollectionExtensions).GetMethod("AddRebalancerHostedClient");
        Assert.NotNull(hosted);
        Assert.Equal(
            [
                typeof(IServiceCollection), typeof(string), typeof(Func<IServiceProvider, IRebalancerProvider>),
                typeof(Action<ClientOptions>),
            ],
            hosted.GetParameters().Select(x => x.ParameterType)
        );
        Assert.Equal(
            ["OnAborted", "OnAssignmentAsync", "OnUnassignmentAsync",],
            typeof(IRebalancerHandler).GetMethods().Select(x => x.Name).Order()
        );
        Assert.NotNull(
            typeof(RebalancerHealthChecksBuilderExtensions).GetMethod(
                "AddRebalancerHostedClient",
                [typeof(IHealthChecksBuilder), typeof(string), typeof(string), typeof(TimeSpan?),]
            )
        );
    }

    // ADR-0038 (6.1): the blocking overload is deprecated with RBR0038, and nothing else in these packages is
    [Fact]
    public void OnlyTheBlockingWaitOverloads_AreDeprecated_WithRbr0038()
    {
        var deprecated = new[]
            {
                typeof(IClientService).Assembly, typeof(RedisProvider).Assembly, typeof(SqlServerProvider).Assembly,
                typeof(PostgreSqlProvider).Assembly, typeof(RebalancerClient).Assembly,
            }.SelectMany(x => x.GetExportedTypes())
            .SelectMany(x => x.GetMembers(
                    BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly
                )
            )
            .Where(x => x.GetCustomAttribute<ObsoleteAttribute>() != null)
            .Select(x => $"{x.DeclaringType!.Name}.{x}")
            .Order()
            .ToList();

        Assert.Equal(
            [
                "PostgreSqlProvider.Rebalancer.Core.AssignedResources GetAssignedResources(System.Threading.CancellationToken)",
                "RedisProvider.Rebalancer.Core.AssignedResources GetAssignedResources(System.Threading.CancellationToken)",
                "SqlServerProvider.Rebalancer.Core.AssignedResources GetAssignedResources(System.Threading.CancellationToken)",
            ],
            deprecated
        );
        Assert.All(
            new[]
            {
                typeof(SqlServerProvider), typeof(PostgreSqlProvider), typeof(RedisProvider),
            },
            x => Assert.Equal(
                "RBR0038",
                x.GetMethod("GetAssignedResources", [typeof(CancellationToken),])!
                    .GetCustomAttribute<ObsoleteAttribute>()!.DiagnosticId
            )
        );
    }

    [Fact]
    public void NoPublicTypeOfTheLeaseBasedPackages_IsDeprecated()
    {
        var deprecated = new[]
            {
                typeof(IClientService).Assembly, typeof(RedisProvider).Assembly, typeof(SqlServerProvider).Assembly,
            }.SelectMany(x => x.GetExportedTypes())
            .Where(x => x.GetCustomAttribute<ObsoleteAttribute>() != null);
        Assert.Empty(deprecated);
    }
}
