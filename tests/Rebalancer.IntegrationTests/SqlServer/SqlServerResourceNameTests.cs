using Rebalancer.SqlServer;
using Testcontainers.MsSql;
using Xunit;

namespace Rebalancer.IntegrationTests.SqlServer;

/// <summary>
///     Requires Docker. PRB-0013 on SQL Server: a resource name with a comma survives the client record. ADR-0048:
///     Unicode names survive too.
/// </summary>
public sealed class SqlServerResourceNameTests
{
    [SkippableFact]
    public async Task AResourceNameWithAComma_ReachesItsNodeWhole()
    {
        Skip.IfNot(DockerSupport.IsDockerAvailable(), "Docker is not available.");
        await using var sql = new MsSqlBuilder(DockerSupport.MsSqlImage).WithPassword("Tests_pass_123!").Build();
        await sql.StartAsync();
        var cs = sql.GetConnectionString();
        await SchemaSetup.ApplyRbrSchemaAsync(cs);
        var group = "it-sql-names-" + Guid.NewGuid().ToString("N");
        await SchemaSetup.SeedResourceGroupAsync(cs, group, ResourceNamesWithCommasScenario.Resources, 5, 1);

        await ResourceNamesWithCommasScenario.RunAsync(() => new SqlServerProvider(cs), group);
    }

    // ADR-0048: a Unicode group's Unicode resources reach their nodes unchanged
    [SkippableFact]
    public async Task UnicodeGroupAndResourceNames_ReachTheirNodesUnchanged()
    {
        Skip.IfNot(DockerSupport.IsDockerAvailable(), "Docker is not available.");
        await using var sql = new MsSqlBuilder(DockerSupport.MsSqlImage).WithPassword("Tests_pass_123!").Build();
        await sql.StartAsync();
        var cs = sql.GetConnectionString();
        await SchemaSetup.ApplyRbrSchemaAsync(cs);
        string[] resources = ["队列-ü-1", "仓库-ü-1",];
        var group = "订单-" + Guid.NewGuid().ToString("N");
        await SchemaSetup.SeedResourceGroupAsync(cs, group, resources, 5, 1);

        await ResourceNamesWithCommasScenario.RunAsync(() => new SqlServerProvider(cs), group, resources);
    }
}
