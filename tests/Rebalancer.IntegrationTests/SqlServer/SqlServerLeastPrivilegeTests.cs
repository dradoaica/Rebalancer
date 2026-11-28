using Microsoft.Data.SqlClient;
using Rebalancer.SqlServer;
using Rebalancer.SqlServer.Connections;
using System.Data;
using Testcontainers.MsSql;
using Xunit;

namespace Rebalancer.IntegrationTests.SqlServer;

/// <summary>
///     Requires Docker. A database installed from the shipped <c>db/sqlserver/</c> scripts works, and
///     <c>db/sqlserver/RebalancerLeastPrivilege.sql</c> grants everything a node needs (TM-0002 follow-up): two nodes
///     whose login holds only that role coordinate, survive a paused follower, and delete their records on a clean stop
///     (ADR-0014).
/// </summary>
public sealed class SqlServerLeastPrivilegeTests
{
    [SkippableFact]
    public async Task NodesWithOnlyTheRebalancerRole_CoordinateAndCleanUp()
    {
        Skip.IfNot(DockerSupport.IsDockerAvailable(), "Docker is not available.");
        await using var sql = new MsSqlBuilder(DockerSupport.MsSqlImage).WithPassword("Tests_pass_123!").Build();
        await sql.StartAsync();
        var adminConnectionString = sql.GetConnectionString();
        await SchemaSetup.ApplyRbrSchemaAsync(adminConnectionString);
        await SchemaSetup.ApplyScriptAsync(adminConnectionString, "RebalancerLeastPrivilege.sql");
        var group = "it-sql-role-" + Guid.NewGuid().ToString("N");
        await SchemaSetup.SeedResourceGroupAsync(adminConnectionString, group, PausedNodeScenarios.Resources, 5, 1);

        const string password = "Node_pass_123!";
        await ExecAsync(
            adminConnectionString,
            $"""
             CREATE LOGIN [rebalancer_node_login] WITH PASSWORD = '{password}', CHECK_POLICY = OFF;
             CREATE USER [rebalancer_node_user] FOR LOGIN [rebalancer_node_login];
             ALTER ROLE [rebalancer_node] ADD MEMBER [rebalancer_node_user];
             """
        );
        var nodeConnectionString = new SqlConnectionStringBuilder(adminConnectionString)
        {
            UserID = "rebalancer_node_login",
            Password = password,
        }.ConnectionString;

        // ADR-0048 (independent review of CR-0018, finding 3): the node's login can read the name columns' type, and the
        // parameters follow it, NVarChar on the 7.0 tables
        Assert.Equal(SqlDbType.NVarChar, await new NameColumns(nodeConnectionString).TypeAsync());

        await PausedNodeScenarios.FollowerPausedPastExpiry_StopsAtFirstTickAfterResume(
            group,
            () => new SqlServerProvider(nodeConnectionString),
            pause => PausableSqlServerServices.CreateProvider(nodeConnectionString, pause)
        );

        // both nodes stopped cleanly, which needs DELETE on RBR.Clients
        Assert.Equal(0, await CountClientsAsync(adminConnectionString, group));

        // and nothing beyond that: creating groups and resources stays with an operator
        foreach (var insert in new[]
                 {
                     "INSERT INTO RBR.ResourceGroups (ResourceGroup, FencingToken, LeaseExpirySeconds, " +
                     "HeartbeatSeconds) VALUES ('x', 0, 5, 1)",
                     $"INSERT INTO RBR.Resources (ResourceGroup, ResourceName) VALUES ('{group}', 'x')",
                 })
        {
            var denied = await Assert.ThrowsAsync<SqlException>(() => ExecAsync(nodeConnectionString, insert));
            Assert.Equal(229, denied.Number); // the permission was denied on the object
        }

        // and VarChar on a database with 6.x tables (here: rolled back), so its index seeks stay seeks
        await SchemaSetup.ApplyScriptAsync(adminConnectionString, "7.0-unicode-names-rollback.sql");
        Assert.Equal(SqlDbType.VarChar, await new NameColumns(nodeConnectionString).TypeAsync());
    }

    private static async Task ExecAsync(string connectionString, string commandText)
    {
        await using var conn = new SqlConnection(connectionString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = commandText;
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<int> CountClientsAsync(string connectionString, string group)
    {
        await using var conn = new SqlConnection(connectionString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM RBR.Clients WHERE ResourceGroup = @g";
        cmd.Parameters.AddWithValue("@g", group);
        return (int)(await cmd.ExecuteScalarAsync())!;
    }
}
