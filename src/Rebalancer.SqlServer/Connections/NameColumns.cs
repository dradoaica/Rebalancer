using System.Data;
using System.Threading;
using System.Threading.Tasks;

namespace Rebalancer.SqlServer.Connections;

/// <summary>
///     ADR-0048: the type of the group and resource name columns, so the parameters match them. 7.0's tables have
///     <c>NVARCHAR</c> names; a database not converted by <c>7.0-unicode-names.sql</c> still has <c>VARCHAR</c> ones, and
///     an <c>NVARCHAR</c> parameter against those makes SQL Server convert the column, which (under a SQL collation such
///     as the default <c>SQL_Latin1_General_CP1_CI_AS</c>) turns the index seeks into scans (independent review of
///     CR-0018, finding 3: 3 → 84 logical reads for a group read, 2 → 362 for a lease row, 2,000 groups). Read once per
///     provider, on first use; a node started before the conversion keeps <c>VarChar</c> parameters until it restarts.
/// </summary>
internal sealed class NameColumns(string connectionString)
{
    // 0: not read yet; otherwise the SqlDbType + 1
    private int known;

    /// <summary><see cref="SqlDbType.VarChar" /> for 6.x tables, otherwise <see cref="SqlDbType.NVarChar" />.</summary>
    public async Task<SqlDbType> TypeAsync()
    {
        var read = Volatile.Read(ref known);
        if (read != 0)
        {
            return (SqlDbType)(read - 1);
        }

        await using var conn = await ConnectionHelper.GetOpenConnectionAsync(connectionString);
        await using var command = conn.CreateCommand();
        // metadata of a table the login has a permission on, which the nodes' role has (TM-0002)
        command.CommandText = @"SELECT TYPE_NAME(c.user_type_id)
FROM sys.columns c
WHERE c.object_id = OBJECT_ID(N'RBR.ResourceGroups') AND c.name = N'ResourceGroup'";
        // not visible or not found: NVarChar, which is correct on either schema (only slower on the 6.x one)
        var type = await command.ExecuteScalarAsync() as string == "varchar" ? SqlDbType.VarChar : SqlDbType.NVarChar;
        Volatile.Write(ref known, (int)type + 1);
        return type;
    }
}
