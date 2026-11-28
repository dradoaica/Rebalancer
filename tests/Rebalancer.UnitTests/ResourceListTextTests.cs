using Rebalancer.LeaseCoordination.Clients;
using Xunit;

namespace Rebalancer.UnitTests;

/// <summary>
///     PRB-0013: the text form of the assigned resources in the SQL Server and PostgreSQL client records keeps every
///     name, and stays 6.x's comma form whenever that form is exact, so 6.x nodes in a mixed group read it unchanged.
/// </summary>
public sealed class ResourceListTextTests
{
    public static TheoryData<string[]> Lists =>
        new()
        {
            Array.Empty<string>(),
            new[]
            {
                "r1",
            },
            new[]
            {
                "r1", "r2", "r3",
            },
            new[]
            {
                "orders,eu", "plain",
            },
            new[]
            {
                ",", "a,,b",
            },
            new[]
            {
                "[x", "y",
            },
            new[]
            {
                "[\"a\"]",
            },
            new[]
            {
                "队列-ü-1", "仓库",
            },
            new[]
            {
                "with \"quotes\"", "back\\slash",
            },
        };

    [Theory]
    [MemberData(nameof(Lists))]
    public void EveryList_RoundTrips_Exactly(string[] resources) =>
        Assert.Equal(resources, ResourceListText.Decode(ResourceListText.Encode(resources)));

    [Fact]
    public void AListWithoutCommas_IsWrittenAs6xWritesIt() =>
        Assert.Equal("r1,r2,[x", ResourceListText.Encode(["r1", "r2", "[x",]));

    [Fact]
    public void WhatA6xNodeWrote_ReadsAs6xReadIt()
    {
        Assert.Equal(["r1", "r2",], ResourceListText.Decode("r1,r2"));
        Assert.Equal(["[x", "y",], ResourceListText.Decode("[x,y")); // not JSON: read as commas
        Assert.Empty(ResourceListText.Decode(""));
    }

    [Fact]
    public void ANameWithAComma_IsWrittenAsJson() =>
        Assert.Equal("[\"orders,eu\",\"plain\"]", ResourceListText.Encode(["orders,eu", "plain",]));
}
