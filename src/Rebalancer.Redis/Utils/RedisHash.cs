using Newtonsoft.Json;
using Rebalancer.Core;
using StackExchange.Redis;
using System;
using System.Text;
using System.Threading.Tasks;

namespace Rebalancer.Redis.Utils;

/// <summary>
///     Atomic hash access using the same key/field/value encoding as StackExchange.Redis.DataTypes RedisDictionary
///     (and the same key encoding as its RedisList), so data written by earlier versions stays readable.
/// </summary>
internal static class RedisHash
{
    private const int MaxCompareAndSetAttempts = 10;

    public static RedisKey DictionaryKey(string name) => $"Dictionary:{Constants.SCHEMA}:{name}";

    public static RedisKey ListKey(string name) => $"List:{Constants.SCHEMA}:{name}";

    /// <summary>
    ///     Key of a per-resource-group structure (ADR-0015), e.g. <c>RBR:Clients:orders</c>. The group name is escaped so
    ///     Redis ACL key patterns can target one group safely.
    /// </summary>
    public static RedisKey GroupKey(string name, string resourceGroup) =>
        $"{Constants.SCHEMA}:{name}:{EscapeKeySegment(resourceGroup)}";

    /// <summary>4.0 (ADR-0020): one hash per group holding its settings and lease, field = the encoded group name.</summary>
    public static RedisKey LeaseKey(string resourceGroup) => GroupKey("Lease", resourceGroup);

    /// <summary>4.0 (ADR-0020): one list per group holding its resource entries.</summary>
    public static RedisKey ResourcesKey(string resourceGroup) => GroupKey("Resources", resourceGroup);

    /// <summary>Percent-encodes (UTF-8) every character outside A-Z, a-z, 0-9, '-', '_', '.', '~'.</summary>
    public static string EscapeKeySegment(string value)
    {
        var sb = new StringBuilder();
        foreach (var b in Encoding.UTF8.GetBytes(value))
        {
            var c = (char)b;
            if (b < 128 && (char.IsLetterOrDigit(c) || c == '-' || c == '_' || c == '.' || c == '~'))
            {
                sb.Append(c);
            }
            else
            {
                sb.Append('%').Append(b.ToString("X2"));
            }
        }

        return sb.ToString();
    }

    public static RedisValue Encode(object value) => JsonConvert.SerializeObject(value);

    // ADR-0044: the library never stores JSON null, so one read back is a corrupt value, not a missing one
    public static T Decode<T>(RedisValue value) =>
        JsonConvert.DeserializeObject<T>((string?)value ?? "null") is { } decoded ? decoded
            : throw new JsonSerializationException(
                $"Expected a {typeof(T).Name}, found {(value.IsNull ? "no value" : "null")}"
            );

    /// <summary>
    ///     Like <see cref="Decode{T}" />, but null for a value that is not valid JSON of <typeparamref name="T" /> (e.g.
    ///     an operator's typo in a resource list), so one bad entry cannot stop a whole group.
    /// </summary>
    public static T? TryDecode<T>(RedisValue value)
        where T : class
    {
        try
        {
            return value.IsNullOrEmpty ? null : JsonConvert.DeserializeObject<T>(value.ToString());
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Redis server time, so lease and keep alive expiry do not depend on client clocks.</summary>
    public static async Task<DateTime> GetServerTimeAsync(IDatabase db)
    {
        var time = (RedisResult[])(await db.ExecuteAsync("TIME"))!;
        return DateTimeOffset.FromUnixTimeSeconds((long)time[0]).UtcDateTime.AddTicks((long)time[1] * 10);
    }

    /// <summary>
    ///     Optimistic compare-and-set of one hash field. <paramref name="decide" /> gets the current value (null when
    ///     missing) and the server time, and returns the value to write (null for no write) plus the result. If another writer
    ///     changed the field in the meantime, nothing is written and the decision is re-evaluated. The write is a script that
    ///     compares this field only (ADR-0037), so writes to other fields or keys never make it fail.
    /// </summary>
    public static async Task<TResult> CompareAndSetAsync<T, TResult>(
        IDatabase db,
        RedisKey key,
        RedisValue field,
        Func<T?, DateTime, (T? NewValue, TResult Result)> decide
    )
        where T : class
    {
        for (var attempt = 0; attempt < MaxCompareAndSetAttempts; attempt++)
        {
            var current = await db.HashGetAsync(key, field);
            var now = await GetServerTimeAsync(db);
            var (newValue, result) = decide(current.IsNull ? null : Decode<T>(current), now);
            if (newValue == null)
            {
                return result;
            }

            if (await RedisScripts.CompareAndSetFieldAsync(db, key, field, current, Encode(newValue)))
            {
                return result;
            }
        }

        throw new RebalancerException($"Could not update {key} {field} due to concurrent modifications");
    }
}
