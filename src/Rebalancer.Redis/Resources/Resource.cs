namespace Rebalancer.Redis.Resources;

internal class Resource
{
    public string? ResourceGroup { get; set; }

    // null in an entry without a name, which the read skips
    public string? ResourceName { get; set; }
}
