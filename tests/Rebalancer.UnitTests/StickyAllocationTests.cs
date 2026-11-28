using Rebalancer.LeaseCoordination.Roles;
using Xunit;

namespace Rebalancer.UnitTests;

/// <summary>
///     ADR-0046 (option A): the coordinator's allocation is an even split (the specs' "any even split") that moves as
///     few resources as possible from the clients that held them.
/// </summary>
public sealed class StickyAllocationTests
{
    private static readonly Guid[] Ids = Enumerable.Range(1, 6).Select(i => new Guid(i, 0, 0, new byte[8])).ToArray();

    private static List<string> Names(int count) => Enumerable.Range(1, count).Select(i => $"r{i:00}").ToList();

    [Fact]
    public void EveryResourceIsAssignedOnce_AndSizesDifferByAtMostOne_ForManyRandomCases()
    {
        var random = new Random(4600);
        for (var run = 0; run < 2000; run++)
        {
            var resources = Names(random.Next(0, 20));
            var clients = Ids.Take(random.Next(1, Ids.Length + 1)).ToList();
            // arbitrary earlier holdings: unknown resources, overlaps, clients that held nothing
            var held = clients.ToDictionary(x => x, _ => Names(25).Where(_ => random.Next(4) == 0).ToList());

            var allocation = StickyAllocation.Allocate(resources, clients, held);

            Assert.Equal(resources.Order(), allocation.Values.SelectMany(x => x).Order());
            var sizes = allocation.Values.Select(x => x.Count).ToList();
            Assert.True(sizes.Max() - sizes.Min() <= 1, $"run {run}: sizes {string.Join(",", sizes)}");
        }
    }

    [Fact]
    public void ABalancedGroupWithoutChanges_KeepsEveryResourceWhereItIs()
    {
        var resources = Names(9);
        var clients = Ids.Take(3).ToList();
        var held = new Dictionary<Guid, List<string>>
        {
            [clients[0]] = ["r02", "r05", "r09",],
            [clients[1]] = ["r01", "r04", "r07",],
            [clients[2]] = ["r03", "r06", "r08",],
        };

        var allocation = StickyAllocation.Allocate(resources, clients, held);

        foreach (var client in clients)
        {
            Assert.Equal(held[client], allocation[client]);
        }
    }

    [Fact]
    public void ANodeJoining_TakesOnlyItsShare()
    {
        var resources = Names(9);
        var clients = Ids.Take(3).ToList();
        var held = new Dictionary<Guid, List<string>>
        {
            [clients[0]] = ["r01", "r02", "r03",],
            [clients[1]] = ["r04", "r05", "r06",],
            [clients[2]] = ["r07", "r08", "r09",],
        };
        var joined = clients.Append(Ids[3]).ToList();

        var allocation = StickyAllocation.Allocate(resources, joined, held);

        // 9 over 4: 3, 2, 2, 2; the newcomer gets 2, and only 2 resources change owner
        Assert.Equal(2, allocation[Ids[3]].Count);
        Assert.Equal(7, clients.Sum(c => allocation[c].Intersect(held[c]).Count()));
    }

    [Fact]
    public void ANodeLeaving_HandsOverOnlyItsOwnResources()
    {
        var resources = Names(8);
        var clients = Ids.Take(4).ToList();
        var held = new Dictionary<Guid, List<string>>
        {
            [clients[0]] = ["r01", "r02",],
            [clients[1]] = ["r03", "r04",],
            [clients[2]] = ["r05", "r06",],
            [clients[3]] = ["r07", "r08",],
        };
        var remaining = clients.Take(3).ToList();

        var allocation = StickyAllocation.Allocate(resources, remaining, held);

        foreach (var client in remaining)
        {
            Assert.Subset(allocation[client].ToHashSet(), held[client].ToHashSet());
        }

        Assert.Equal(["r07", "r08",], remaining.SelectMany(c => allocation[c].Except(held[c])).Order());
    }

    [Fact]
    public void AResourceListedByTwoRecords_StaysWithOneClient()
    {
        var allocation = StickyAllocation.Allocate(
            ["r01", "r02",],
            [Ids[0], Ids[1],],
            new Dictionary<Guid, List<string>>
            {
                [Ids[0]] = ["r01",],
                [Ids[1]] = ["r01",],
            }
        );

        Assert.Equal(["r01",], allocation[Ids[0]]);
        Assert.Equal(["r02",], allocation[Ids[1]]);
    }

    // independent review of 7.0, finding 6: a resource listed twice is given to one client only
    [Fact]
    public void AResourceListedTwice_IsGivenToOneClient()
    {
        var allocation = StickyAllocation.Allocate(
            ["a", "b", "b", "c",],
            [Ids[0], Ids[1],],
            new Dictionary<Guid, List<string>>()
        );

        var all = allocation.Values.SelectMany(x => x).ToList();
        Assert.Equal(["a", "b", "c",], all.Order(StringComparer.Ordinal));
        Assert.True(Math.Abs(allocation[Ids[0]].Count - allocation[Ids[1]].Count) <= 1);
    }
}
