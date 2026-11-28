using Rebalancer.LeaseCoordination.Resources;
using Rebalancer.SqlServer.Connections;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Rebalancer.SqlServer.Resources;

internal class ResourceService : IResourceService
{
    private readonly string connectionString;
    private readonly NameColumns names;

    public ResourceService(string connectionString, NameColumns? names = null)
    {
        this.connectionString = connectionString;
        this.names = names ?? new NameColumns(connectionString);
    }

    public async Task<List<string>> GetResourcesAsync(string resourceGroup)
    {
        List<string> resources = new();
        using (var conn = await ConnectionHelper.GetOpenConnectionAsync(connectionString))
        {
            var command = conn.CreateCommand();
            command.CommandText = "SELECT ResourceName FROM [RBR].[Resources] WHERE ResourceGroup = @ResourceGroup";
            command.Parameters.Add("@ResourceGroup", await names.TypeAsync(), 100).Value = resourceGroup;
            using (var reader = await command.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                {
                    resources.Add(reader.GetString(0));
                }
            }
        }

        return resources;
    }
}
