using Newtonsoft.Json;
using Rebalancer.LeaseCoordination.Clients;
using StackExchange.Redis;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Rebalancer.Redis.Clients;

/// <summary>
///     ADR-0047 (7.0): a client record in the group's hash <c>RBR:Clients:{group}</c> as one field per attribute,
///     <c>{id}:keepalive</c> (UTC ticks of the server clock), <c>{id}:status</c>, <c>{id}:coordinator</c>,
///     <c>{id}:token</c> and <c>{id}:resources</c> (a JSON array of strings, written and read by .NET only). A 6.x record
///     is one field named after the JSON-encoded client id (it starts with <c>"</c>) holding the whole record as JSON; 7.0
///     reads such records only to refuse a group in which one is live and to expire old ones.
/// </summary>
internal static class RedisClientRecord
{
    public const string KeepAlive = "keepalive";
    public const string Status = "status";
    public const string Coordinator = "coordinator";
    public const string Token = "token";
    public const string Resources = "resources";
    public static readonly string[] Attributes = [KeepAlive, Status, Coordinator, Token, Resources,];

    public static RedisValue Field(Guid clientId, string attribute) => $"{clientId:D}:{attribute}";

    public static HashEntry[] NewRecord(Guid clientId, DateTime now) =>
    [
        new(Field(clientId, KeepAlive), now.Ticks),
        new(Field(clientId, Status), (int)ClientStatus.Waiting),
        new(Field(clientId, Coordinator), (int)CoordinatorStatus.StopActivity),
        new(Field(clientId, Token), 1),
        new(Field(clientId, Resources), EncodeResources([])),
    ];

    public static RedisValue[] AllFields(Guid clientId) => Attributes.Select(x => Field(clientId, x)).ToArray();

    public static string EncodeResources(IEnumerable<string> resources) =>
        JsonConvert.SerializeObject(resources.ToList());

    public static bool IsLegacy(RedisValue field) => ((string?)field ?? string.Empty).StartsWith('"');

    /// <summary>A record from its five values, in <see cref="Attributes" /> order (as the keep-alive script returns them).</summary>
    public static Client FromValues(Guid clientId, string resourceGroup, IReadOnlyList<RedisValue> values) =>
        new()
        {
            ClientId = clientId,
            ResourceGroup = resourceGroup,
            LastKeepAlive =
                new DateTime(
                    long.Parse((string?)values[0] ?? string.Empty, CultureInfo.InvariantCulture),
                    DateTimeKind.Utc
                ),
            ClientStatus = (ClientStatus)(int)values[1],
            CoordinatorStatus = (CoordinatorStatus)(int)values[2],
            FencingToken = (int)values[3],
            AssignedResources = JsonConvert.DeserializeObject<List<string>>((string?)values[4] ?? "[]") ?? [],
        };

    /// <summary>
    ///     Splits a group hash into its 7.0 records (only those with all five fields) and its 6.x entries. A record with
    ///     missing fields can only be one written by hand; it is left out, as a record that does not exist.
    /// </summary>
    public static (List<(Client Client, RedisValue KeepAlive)> Records, List<HashEntry> Legacy) Parse(
        IEnumerable<HashEntry> entries,
        string resourceGroup
    )
    {
        var legacy = new List<HashEntry>();
        var byClient = new Dictionary<Guid, Dictionary<string, RedisValue>>();
        foreach (var entry in entries)
        {
            if (IsLegacy(entry.Name))
            {
                legacy.Add(entry);
                continue;
            }

            var name = (string?)entry.Name ?? string.Empty;
            var separator = name.IndexOf(':');
            if (separator < 0 || !Guid.TryParse(name[..separator], out var clientId))
            {
                continue;
            }

            if (!byClient.TryGetValue(clientId, out var attributes))
            {
                byClient[clientId] = attributes = new Dictionary<string, RedisValue>();
            }

            attributes[name[(separator + 1)..]] = entry.Value;
        }

        var records = byClient.Where(x => Attributes.All(x.Value.ContainsKey))
            .Select(x => (FromValues(x.Key, resourceGroup, Attributes.Select(a => x.Value[a]).ToList()),
                x.Value[KeepAlive])
            )
            .ToList();
        return (records, legacy);
    }
}
