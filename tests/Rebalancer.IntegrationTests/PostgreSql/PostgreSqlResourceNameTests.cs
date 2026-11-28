using Rebalancer.PostgreSql;
using Xunit;

namespace Rebalancer.IntegrationTests.PostgreSql;

/// <summary>Requires Docker. PRB-0013 on PostgreSQL: a resource name with a comma survives the client record.</summary>
public sealed class PostgreSqlResourceNameTests
{
    [SkippableFact]
    public async Task AResourceNameWithAComma_ReachesItsNodeWhole()
    {
        await using var pg = await PostgreSqlSchema.StartAsync();
        var cs = pg.GetConnectionString();
        var group = "it-pg-names-" + Guid.NewGuid().ToString("N");
        await PostgreSqlSchema.SeedResourceGroupAsync(cs, group, ResourceNamesWithCommasScenario.Resources, 5, 1);

        await ResourceNamesWithCommasScenario.RunAsync(() => new PostgreSqlProvider(cs), group);
    }
}
