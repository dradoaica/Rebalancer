using System;
using System.Collections.Generic;
using System.Linq;

namespace Rebalancer.LeaseCoordination.Roles;

/// <summary>
///     ADR-0046 (option A): an even split of the group's resources over its clients (sizes differ by at most one)
///     that keeps as many resources as possible with the client that held them. The stop-the-world rebalance is unchanged;
///     only the choice of allocation is, which the specs leave open ("any even split", <c>docs/tlaplus/README.md</c>).
/// </summary>
internal static class StickyAllocation
{
    /// <param name="resources">The group's resources now, in the order unassigned ones are handed out; duplicates count once.</param>
    /// <param name="clients">The clients to assign to, the coordinator first; ties go to the earlier client.</param>
    /// <param name="held">What each client held before this rebalance; clients and resources not listed held nothing.</param>
    public static Dictionary<Guid, List<string>> Allocate(
        IReadOnlyList<string> resources,
        IReadOnlyList<Guid> clients,
        IReadOnlyDictionary<Guid, List<string>> held
    )
    {
        // a resource listed twice (e.g. a Redis list entry added twice) is still one resource, given to one client
        resources = resources.Distinct(StringComparer.Ordinal).ToList();
        var present = new HashSet<string>(resources, StringComparer.Ordinal);

        // what each client may keep: its earlier resources that still exist, each claimed by one client only (records
        // of two clients can both list a resource, e.g. after a partial grant; the earlier client keeps it)
        var claimed = new HashSet<string>(StringComparer.Ordinal);
        var keepable = new Dictionary<Guid, List<string>>();
        foreach (var client in clients)
        {
            var mine = held.TryGetValue(client, out var earlier) ? earlier : [];
            keepable[client] = mine.Where(present.Contains)
                .Distinct()
                .OrderBy(x => x, StringComparer.Ordinal)
                .Where(claimed.Add)
                .ToList();
        }

        // quotas: everyone gets the floor; the remainder goes to the clients that can keep the most, so fewer move
        var floor = resources.Count / clients.Count;
        var remainder = resources.Count % clients.Count;
        var quota = clients.ToDictionary(x => x, _ => floor);
        foreach (var client in clients.Select((id, index) => (id, index))
                     .OrderByDescending(x => keepable[x.id].Count)
                     .ThenBy(x => x.index)
                     .Take(remainder))
        {
            quota[client.id]++;
        }

        var allocation = clients.ToDictionary(x => x, x => keepable[x].Take(quota[x]).ToList());
        var assigned = new HashSet<string>(allocation.Values.SelectMany(x => x), StringComparer.Ordinal);
        var free = new Queue<string>(resources.Where(x => !assigned.Contains(x)));
        foreach (var client in clients)
        {
            while (allocation[client].Count < quota[client] && free.Count > 0)
            {
                allocation[client].Add(free.Dequeue());
            }

            allocation[client].Sort(StringComparer.Ordinal);
        }

        return allocation;
    }
}
