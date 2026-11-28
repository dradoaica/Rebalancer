using Microsoft.Data.SqlClient;
using Testcontainers.MsSql;
using Xunit;

namespace Rebalancer.IntegrationTests.SqlServer;

/// <summary>
///     Requires Docker. PRB-0008: on the shipped tables a resource's group and name together are at most 900 bytes,
///     the limit of SQL Server's clustered key <c>QueuesPK</c> (the README states it). ADR-0043: <c>RBR.Clients</c> is
///     stored by resource group.
/// </summary>
public sealed class SqlServerSchemaTests
{
    private const int KeyLimitBytes = 900;

    // name, type, primary key, key columns in order
    private static readonly string[] Clustered61 =
    [
        "ConsumersPK NONCLUSTERED pk ClientId", "CX_Clients_ResourceGroup CLUSTERED - ResourceGroup,ClientId",
    ];

    private static readonly string[] Shape60 = ["ConsumersPK CLUSTERED pk ClientId",];

    [SkippableFact]
    public async Task AResourceKey_FitsUpTo900Bytes_AndALongerOneIsRejected()
    {
        Skip.IfNot(DockerSupport.IsDockerAvailable(), "Docker is not available.");
        await using var sql = new MsSqlBuilder(DockerSupport.MsSqlImage).WithPassword("Tests_pass_123!").Build();
        await sql.StartAsync();
        var cs = sql.GetConnectionString();
        await SchemaSetup.ApplyRbrSchemaAsync(cs);
        const string group = "orders";
        await SchemaSetup.SeedResourceGroupAsync(cs, group, ["r1",], 300, 25);

        await InsertResourceAsync(cs, group, new string('a', KeyLimitBytes - group.Length));
        var tooLong = await Assert.ThrowsAsync<SqlException>(() => InsertResourceAsync(
                cs,
                group,
                new string('b', KeyLimitBytes - group.Length + 1)
            )
        );
        Assert.Equal(1946, tooLong.Number); // the index entry exceeds the maximum key length
    }

    // ADR-0043: new databases store RBR.Clients by group; the optional upgrade converts a 6.0 table (also one with the
    // pre-release ADR-0040 index), keeps every row, and can run again; the rollback restores the 6.0 shape
    [SkippableFact]
    public async Task TheClientsTable_IsClusteredByGroup_AndTheUpgradeAndRollbackKeepEveryRow()
    {
        Skip.IfNot(DockerSupport.IsDockerAvailable(), "Docker is not available.");
        await using var sql = new MsSqlBuilder(DockerSupport.MsSqlImage).WithPassword("Tests_pass_123!").Build();
        await sql.StartAsync();
        var cs = sql.GetConnectionString();
        await SchemaSetup.ApplyRbrSchemaAsync(cs);
        Assert.Equal(Clustered61, await ClientsIndexesAsync(cs));

        // the 6.0 shape, with rows, and the index of a pre-release ADR-0040 build
        await SchemaSetup.ApplyScriptAsync(cs, "6.1-cluster-clients-by-resource-group-rollback.sql");
        Assert.Equal(Shape60, await ClientsIndexesAsync(cs));
        for (var i = 0; i < 20; i++)
        {
            await ExecuteAsync(
                cs,
                $"INSERT INTO RBR.Clients (ClientId, ResourceGroup, LastKeepAlive, ClientStatus, CoordinatorStatus, Resources) VALUES (NEWID(), 'g{i % 4}', GETUTCDATE(), 1, 1, '[]')"
            );
        }

        await ExecuteAsync(cs, "CREATE NONCLUSTERED INDEX IX_Clients_ResourceGroup ON RBR.Clients (ResourceGroup)");
        var rows = await ClientRowsAsync(cs);

        await SchemaSetup.ApplyScriptAsync(cs, "6.1-cluster-clients-by-resource-group.sql");
        await SchemaSetup.ApplyScriptAsync(cs, "6.1-cluster-clients-by-resource-group.sql");

        Assert.Equal(Clustered61, await ClientsIndexesAsync(cs));
        Assert.Equal(rows, await ClientRowsAsync(cs));

        await SchemaSetup.ApplyScriptAsync(cs, "6.1-cluster-clients-by-resource-group-rollback.sql");
        await SchemaSetup.ApplyScriptAsync(cs, "6.1-cluster-clients-by-resource-group-rollback.sql");
        Assert.Equal(Shape60, await ClientsIndexesAsync(cs));
        Assert.Equal(rows, await ClientRowsAsync(cs));
    }

    private static async Task<string[]> ClientsIndexesAsync(string cs)
    {
        await using var conn = new SqlConnection(cs);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
                          SELECT i.name, i.type_desc, i.is_primary_key,
                                 STRING_AGG(c.name, ',') WITHIN GROUP (ORDER BY ic.key_ordinal)
                          FROM sys.indexes i
                          JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
                          JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
                          WHERE i.object_id = OBJECT_ID(N'RBR.Clients') AND ic.key_ordinal > 0
                          GROUP BY i.name, i.type_desc, i.is_primary_key
                          ORDER BY i.name
                          """;
        var indexes = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            indexes.Add(
                $"{reader.GetString(0)} {reader.GetString(1)} {(reader.GetBoolean(2) ? "pk" : "-")} {reader.GetString(3)}"
            );
        }

        return indexes.ToArray();
    }

    private static async Task<List<string>> ClientRowsAsync(string cs)
    {
        await using var conn = new SqlConnection(cs);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT CONCAT(ClientId, '|', ResourceGroup) FROM RBR.Clients ORDER BY ClientId";
        var rows = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add(reader.GetString(0));
        }

        return rows;
    }

    private static async Task ExecuteAsync(string cs, string statement)
    {
        await using var conn = new SqlConnection(cs);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = statement;
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task InsertResourceAsync(string cs, string group, string resourceName)
    {
        await using var conn = new SqlConnection(cs);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT INTO RBR.Resources (ResourceGroup, ResourceName) VALUES (@g, @r)";
        cmd.Parameters.AddWithValue("@g", group);
        cmd.Parameters.AddWithValue("@r", resourceName);
        await cmd.ExecuteNonQueryAsync();
    }
}
