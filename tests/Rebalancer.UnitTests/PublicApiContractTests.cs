using Microsoft.Extensions.DependencyInjection;
using Rebalancer.Core;
using Rebalancer.Extensions.DependencyInjection;
using Rebalancer.LeaseCoordination.Clients;
using Rebalancer.PostgreSql;
using Rebalancer.Redis;
using Rebalancer.SqlServer;
using Rebalancer.ZooKeeper;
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

    // ADR-0045 (7.0): the blocking wait and NoProvider are gone, nothing is deprecated, and the states keep the values
    // hosts compiled against 6.x use
    [Fact]
    public void TheRemovalsOf70_AreGone_AndNothingIsDeprecated()
    {
        foreach (var provider in new[]
                 {
                     typeof(SqlServerProvider), typeof(PostgreSqlProvider), typeof(RedisProvider),
                 })
        {
            Assert.Null(provider.GetMethod("GetAssignedResources", [typeof(CancellationToken),]));
        }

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
            .Select(x => $"{x.DeclaringType!.Name}.{x}");
        Assert.Empty(deprecated);
    }

    [Fact]
    public void ClientState_KeepsItsValues_WithoutNoProvider() => Assert.Equal(
        [("NotStarted", 1), ("PendingAssignment", 2), ("Assigned", 3), ("Stopped", 4), ("Aborted", 5),],
        Enum.GetValues<ClientState>().Select(x => (x.ToString(), (int)x))
    );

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

    // ADR-0044 (7.0): every package is compiled with nullable annotations, so no public reference-typed position is
    // oblivious (NullabilityState.Unknown): parameters, results, properties, fields and events of the exported types
    [Fact]
    public void EveryPublicReferenceTypedPosition_CarriesANullableAnnotation()
    {
        var context = new NullabilityInfoContext();
        var oblivious = new List<string>();

        // a get-only property has no write state (Unknown), so only positions that can be written are checked for it
        void Check(NullabilityInfo info, string where, bool writable = true)
        {
            if (!info.Type.IsValueType &&
                (info.ReadState == NullabilityState.Unknown ||
                 (writable && info.WriteState == NullabilityState.Unknown)))
            {
                oblivious.Add(where);
            }
        }

        const BindingFlags flags = BindingFlags.Public |
                                   BindingFlags.NonPublic |
                                   BindingFlags.Instance |
                                   BindingFlags.Static |
                                   BindingFlags.DeclaredOnly;
        foreach (var type in new[]
                     {
                         typeof(RebalancerClient).Assembly, typeof(IClientService).Assembly,
                         typeof(SqlServerProvider).Assembly, typeof(PostgreSqlProvider).Assembly,
                         typeof(RedisProvider).Assembly, typeof(ZooKeeperProvider).Assembly,
                         typeof(ServiceCollectionExtensions).Assembly,
                         typeof(RebalancerHealthChecksBuilderExtensions).Assembly,
                     }.SelectMany(x => x.GetExportedTypes())
                     .Where(x => !x.IsEnum && !typeof(Delegate).IsAssignableFrom(x)))
        {
            foreach (var method in type.GetMethods(flags)
                         .Cast<MethodBase>()
                         .Concat(type.GetConstructors(flags))
                         .Where(x => (x.IsPublic || x.IsFamily || x.IsFamilyOrAssembly) && !x.IsSpecialName))
            {
                foreach (var parameter in method.GetParameters())
                {
                    Check(context.Create(parameter), $"{type.Name}.{method.Name}({parameter.Name})");
                }

                if (method is MethodInfo { ReturnType: var returnType, } info && returnType != typeof(void))
                {
                    Check(context.Create(info.ReturnParameter), $"{type.Name}.{method.Name} (result)");
                }
            }

            foreach (var property in type.GetProperties(flags).Where(x => x.GetMethod is { IsPublic: true, }))
            {
                Check(
                    context.Create(property),
                    $"{type.Name}.{property.Name}",
                    property.SetMethod is { IsPublic: true, }
                );
            }

            foreach (var field in type.GetFields(flags).Where(x => x.IsPublic && !x.IsLiteral))
            {
                Check(context.Create(field), $"{type.Name}.{field.Name}");
            }

            foreach (var evt in type.GetEvents(flags).Where(x => x.AddMethod is { IsPublic: true, }))
            {
                Check(context.Create(evt), $"{type.Name}.{evt.Name}");
            }
        }

        Assert.Empty(oblivious);
    }
}
