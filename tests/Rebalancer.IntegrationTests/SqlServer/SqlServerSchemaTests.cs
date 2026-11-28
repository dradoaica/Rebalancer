using Microsoft.Data.SqlClient;
using System.Data;
using Testcontainers.MsSql;
using Xunit;

namespace Rebalancer.IntegrationTests.SqlServer;

/// <summary>
///     Requires Docker. PRB-0008: a resource's group and name fit SQL Server's 900-byte key <c>QueuesPK</c>; since
///     7.0 (ADR-0048, NVARCHAR) the columns bound them (100 and 350 characters), so the key never overflows. ADR-0043:
///     <c>RBR.Clients</c> is stored by resource group. ADR-0048: any Unicode name survives, and the optional upgrade and
///     its rollback convert existing databases.
/// </summary>
public sealed class SqlServerSchemaTests
{
    private const int NameLimit = 350;

    // name, type, primary key, key columns in order
    private static readonly string[] Clustered61 =
    [
        "ConsumersPK NONCLUSTERED pk ClientId", "CX_Clients_ResourceGroup CLUSTERED - ResourceGroup,ClientId",
    ];

    private static readonly string[] Shape60 = ["ConsumersPK CLUSTERED pk ClientId",];

    // table.column type(length) of the name columns
    private static readonly string[] NameColumns70 =
    [
        "Clients.ResourceGroup nvarchar(100)", "Clients.Resources nvarchar(max)",
        "ResourceGroups.ResourceGroup nvarchar(100)", "Resources.ResourceGroup nvarchar(100)",
        "Resources.ResourceName nvarchar(350)",
    ];

    private static readonly string[] NameColumns61 =
    [
        "Clients.ResourceGroup varchar(100)", "Clients.Resources varchar(max)",
        "ResourceGroups.ResourceGroup varchar(100)", "Resources.ResourceGroup varchar(100)",
        "Resources.ResourceName varchar(1000)",
    ];

    [SkippableFact]
    public async Task AResourceName_FitsUpTo350Characters_AndALongerOneIsRejected()
    {
        Skip.IfNot(DockerSupport.IsDockerAvailable(), "Docker is not available.");
        await using var sql = new MsSqlBuilder(DockerSupport.MsSqlImage).WithPassword("Tests_pass_123!").Build();
        await sql.StartAsync();
        var cs = sql.GetConnectionString();
        await SchemaSetup.ApplyRbrSchemaAsync(cs);
        var group = new string('g', 100); // the longest group: 100 + 350 characters fill the 900-byte key
        await SchemaSetup.SeedResourceGroupAsync(cs, group, ["r1",], 300, 25);

        await InsertResourceAsync(cs, group, new string('队', NameLimit));
        var tooLong = await Assert.ThrowsAsync<SqlException>(() => InsertResourceAsync(
                cs,
                group,
                new string('b', NameLimit + 1)
            )
        );
        Assert.Equal(2628, tooLong.Number); // the value is longer than the column, not the key
    }

    // ADR-0048: names that differ only in characters outside a code page stay distinct, and read back unchanged
    [SkippableFact]
    public async Task UnicodeGroupAndResourceNames_StayDistinct_AndReadBackUnchanged()
    {
        Skip.IfNot(DockerSupport.IsDockerAvailable(), "Docker is not available.");
        await using var sql = new MsSqlBuilder(DockerSupport.MsSqlImage).WithPassword("Tests_pass_123!").Build();
        await sql.StartAsync();
        var cs = sql.GetConnectionString();
        await SchemaSetup.ApplyRbrSchemaAsync(cs);

        await SchemaSetup.SeedResourceGroupAsync(cs, "订单", ["队列-ü-1", "仓库-ü-1",], 300, 25);
        await SchemaSetup.SeedResourceGroupAsync(cs, "账单", ["队列-ü-1",], 300, 25);

        Assert.Equal(["仓库-ü-1", "队列-ü-1",], (await ResourceNamesAsync(cs, "订单")).Order(StringComparer.Ordinal));
        Assert.Equal(["队列-ü-1",], await ResourceNamesAsync(cs, "账单"));
    }

    // ADR-0048: the upgrade converts a 6.0 and a 6.1 table shape and keeps every row; the rollback restores VARCHAR
    // for ASCII names and refuses while a name would be lost
    [SkippableFact]
    public async Task TheUnicodeUpgrade_ConvertsBothEarlierShapes_AndTheRollbackRefusesALossyName()
    {
        Skip.IfNot(DockerSupport.IsDockerAvailable(), "Docker is not available.");
        await using var sql = new MsSqlBuilder(DockerSupport.MsSqlImage).WithPassword("Tests_pass_123!").Build();
        await sql.StartAsync();
        var cs = sql.GetConnectionString();
        await SchemaSetup.ApplyRbrSchemaAsync(cs);
        Assert.Equal(NameColumns70, await NameColumnTypesAsync(cs));

        // 6.1: VARCHAR names, clustered by group
        await SchemaSetup.ApplyScriptAsync(cs, "7.0-unicode-names-rollback.sql");
        Assert.Equal(NameColumns61, await NameColumnTypesAsync(cs));
        Assert.Equal(Clustered61, await ClientsIndexesAsync(cs));
        await SchemaSetup.SeedResourceGroupAsync(cs, "orders", ["r1", "r2",], 300, 25);
        await ExecuteAsync(
            cs,
            "INSERT INTO RBR.Clients (ClientId, ResourceGroup, LastKeepAlive, ClientStatus, CoordinatorStatus, Resources) VALUES (NEWID(), 'orders', GETUTCDATE(), 1, 1, 'r1,r2')"
        );
        var rows = await ClientRowsAsync(cs);

        await SchemaSetup.ApplyScriptAsync(cs, "7.0-unicode-names.sql");
        await SchemaSetup.ApplyScriptAsync(cs, "7.0-unicode-names.sql");
        Assert.Equal(NameColumns70, await NameColumnTypesAsync(cs));
        Assert.Equal(Clustered61, await ClientsIndexesAsync(cs));
        Assert.Equal(rows, await ClientRowsAsync(cs));
        Assert.Equal(["r1", "r2",], (await ResourceNamesAsync(cs, "orders")).Order());

        // 6.0: VARCHAR names, clustered by ClientId (no CX_Clients_ResourceGroup)
        await SchemaSetup.ApplyScriptAsync(cs, "7.0-unicode-names-rollback.sql");
        await SchemaSetup.ApplyScriptAsync(cs, "6.1-cluster-clients-by-resource-group-rollback.sql");
        Assert.Equal(Shape60, await ClientsIndexesAsync(cs));
        await SchemaSetup.ApplyScriptAsync(cs, "7.0-unicode-names.sql");
        Assert.Equal(NameColumns70, await NameColumnTypesAsync(cs));
        Assert.Equal(Shape60, await ClientsIndexesAsync(cs));
        Assert.Equal(rows, await ClientRowsAsync(cs));

        // the rollback refuses while a name has characters VARCHAR would turn into '?', and changes nothing
        await SchemaSetup.SeedResourceGroupAsync(cs, "订单", ["队列-1",], 300, 25);
        var refused = await Assert.ThrowsAsync<SqlException>(() =>
            SchemaSetup.ApplyScriptAsync(cs, "7.0-unicode-names-rollback.sql")
        );
        Assert.Equal(50002, refused.Number);
        Assert.Equal(NameColumns70, await NameColumnTypesAsync(cs));

        // independent review of 7.0, finding 4: a character VARCHAR stores as a look-alike (full-width 'ｉ' becomes 'i',
        // equal under a width-insensitive collation), and a name only in a client record's resource list, refuse too
        foreach (var lossy in new[]
                 {
                     "DELETE FROM RBR.Resources; DELETE FROM RBR.ResourceGroups WHERE ResourceGroup = N'订单'; " +
                     "INSERT INTO RBR.ResourceGroups (ResourceGroup, FencingToken, LeaseExpirySeconds, HeartbeatSeconds) VALUES (N'ｉnvoices', 0, 300, 25)",
                     "DELETE FROM RBR.ResourceGroups WHERE ResourceGroup = N'ｉnvoices'; " +
                     "UPDATE RBR.Clients SET Resources = N'r1,队列-1'",
                 })
        {
            await ExecuteAsync(cs, lossy);
            var refusedAgain = await Assert.ThrowsAsync<SqlException>(() =>
                SchemaSetup.ApplyScriptAsync(cs, "7.0-unicode-names-rollback.sql")
            );
            Assert.Equal(50002, refusedAgain.Number);
            Assert.Equal(NameColumns70, await NameColumnTypesAsync(cs));
        }
    }

    private static async Task<string[]> NameColumnTypesAsync(string cs)
    {
        await using var conn = new SqlConnection(cs);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
                          SELECT CONCAT(OBJECT_NAME(c.object_id), '.', c.name, ' ', t.name, '(',
                                        CASE WHEN c.max_length = -1 THEN 'max'
                                             WHEN t.name = 'nvarchar' THEN CAST(c.max_length / 2 AS varchar(10))
                                             ELSE CAST(c.max_length AS varchar(10)) END, ')')
                          FROM sys.columns c
                          JOIN sys.types t ON t.user_type_id = c.user_type_id
                          WHERE c.object_id IN (OBJECT_ID(N'RBR.Clients'), OBJECT_ID(N'RBR.ResourceGroups'),
                                                OBJECT_ID(N'RBR.Resources'))
                            AND c.name IN (N'ResourceGroup', N'ResourceName', N'Resources')
                          ORDER BY 1
                          """;
        var columns = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            columns.Add(reader.GetString(0));
        }

        return columns.ToArray();
    }

    private static async Task<List<string>> ResourceNamesAsync(string cs, string group)
    {
        await using var conn = new SqlConnection(cs);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT ResourceName FROM RBR.Resources WHERE ResourceGroup = @g";
        cmd.Parameters.Add("@g", SqlDbType.NVarChar, 100).Value = group;
        var names = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            names.Add(reader.GetString(0));
        }

        return names;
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
