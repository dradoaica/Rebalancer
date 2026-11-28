using StackExchange.Redis;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Rebalancer.Redis.Utils;

/// <summary>
///     ADR-0037: the conditional writes as server-side scripts. A script checks its condition and writes in one
///     atomic step, so a write to another field or key cannot abort it (unlike <c>WATCH</c>, which covers a whole key,
///     PRB-0009). ADR-0047 (7.0): a client record is one hash field per attribute (
///     <see cref="Clients.RedisClientRecord" />), so the record scripts read and write single fields and never encode or
///     decode a record; only the lease record is still JSON, which <c>holds_lease</c> decodes to read two values.
///     StackExchange.Redis sends <c>EVAL</c> the first time and <c>EVALSHA</c> afterwards; its <c>SCRIPT LOAD</c> is
///     denied to the per-group ACL user and not needed.
/// </summary>
internal static class RedisScripts
{
    // returns 1 if written, 0 if the field no longer holds the expected value (ARGV[2] = "1": expected missing)
    private const string CompareAndSetFieldScript = @"
local current = redis.call('HGET', KEYS[1], ARGV[1])
if ARGV[2] == '1' then
  if current then return 0 end
elseif current ~= ARGV[3] then
  return 0
end
redis.call('HSET', KEYS[1], ARGV[1], ARGV[4])
return 1";

    // the ADR-0026 lease guard (holder and token, not the whole value), and the fields of one client record
    private const string Helpers = @"
local function holds_lease(lease_key, group_field, coordinator, token)
  local lease = redis.call('HGET', lease_key, group_field)
  if not lease then return false end
  local group = cjson.decode(lease)
  return group['CoordinatorId'] == coordinator and group['FencingToken'] == token
end
local function f(id, attribute) return id .. ':' .. attribute end";

    // KEYS[1] clients hash; ARGV[1] client id, ARGV[2] the keep-alive (ticks). Returns the record's keepalive, status,
    // coordinator, token and resources, or nil if the record does not exist
    private const string KeepAliveScript = Helpers +
                                           @"
local id = ARGV[1]
if redis.call('HEXISTS', KEYS[1], f(id, 'token')) == 0 then return false end
redis.call('HSET', KEYS[1], f(id, 'keepalive'), ARGV[2])
return redis.call('HMGET', KEYS[1], f(id, 'keepalive'), f(id, 'status'), f(id, 'coordinator'), f(id, 'token'),
  f(id, 'resources'))";

    // KEYS[1] clients hash; ARGV[1] client id, ARGV[2] the status. Returns 1, or 0 if the record does not exist
    private const string SetStatusScript = Helpers +
                                           @"
local id = ARGV[1]
if redis.call('HEXISTS', KEYS[1], f(id, 'token')) == 0 then return 0 end
redis.call('HSET', KEYS[1], f(id, 'status'), ARGV[2])
return 1";

    // KEYS[1] clients hash, KEYS[2] lease hash (not read if ARGV[2] is empty); ARGV[1] client id, ARGV[2] lease field,
    // ARGV[3] coordinator id, ARGV[4] fencing token, ARGV[5] coordinator status, ARGV[6] resources. Writes them and the
    // token if the record exists, has not seen a newer token, and (given ARGV[2]) the lease names the coordinator with
    // that token; the node's own keep-alive and status are not touched. Returns 1 written, 0 fenced out or missing
    private const string GrantOrStopScript = Helpers +
                                             @"
local id, token = ARGV[1], tonumber(ARGV[4])
if ARGV[2] ~= '' and not holds_lease(KEYS[2], ARGV[2], ARGV[3], token) then return 0 end
local stored = redis.call('HGET', KEYS[1], f(id, 'token'))
if not stored then return 0 end
if tonumber(stored) > token then return 0 end
redis.call('HSET', KEYS[1], f(id, 'coordinator'), ARGV[5], f(id, 'resources'), ARGV[6], f(id, 'token'), ARGV[4])
return 1";

    // KEYS[1] clients hash; ARGV[1] client id, ARGV[2] status, ARGV[3] coordinator status, ARGV[4] resources. PRB-0005:
    // the record as a new registration writes it, keeping its token and keep-alive. Returns 1, or 0 if missing
    private const string ResetScript = Helpers +
                                       @"
local id = ARGV[1]
if redis.call('HEXISTS', KEYS[1], f(id, 'token')) == 0 then return 0 end
redis.call('HSET', KEYS[1], f(id, 'status'), ARGV[2], f(id, 'coordinator'), ARGV[3], f(id, 'resources'), ARGV[4])
return 1";

    // KEYS[1] clients hash, KEYS[2] lease hash; ARGV[1] lease field, ARGV[2] coordinator id, ARGV[3] fencing token,
    // then client id / expected keep-alive pairs. Deletes every field of the records whose keep-alive is unchanged,
    // while the lease is held; returns the number of records deleted
    private const string DeleteExpiredScript = Helpers +
                                               @"
if not holds_lease(KEYS[2], ARGV[1], ARGV[2], tonumber(ARGV[3])) then return 0 end
local deleted = 0
for i = 4, #ARGV, 2 do
  local id = ARGV[i]
  if redis.call('HGET', KEYS[1], f(id, 'keepalive')) == ARGV[i + 1] then
    redis.call('HDEL', KEYS[1], f(id, 'keepalive'), f(id, 'status'), f(id, 'coordinator'), f(id, 'token'),
      f(id, 'resources'))
    deleted = deleted + 1
  end
end
return deleted";

    // ADR-0047: as DeleteExpiredScript, for 6.x records (one JSON value per field): field / expected value pairs
    private const string DeleteLegacyScript = Helpers +
                                              @"
if not holds_lease(KEYS[2], ARGV[1], ARGV[2], tonumber(ARGV[3])) then return 0 end
local deleted = 0
for i = 4, #ARGV, 2 do
  if redis.call('HGET', KEYS[1], ARGV[i]) == ARGV[i + 1] then
    deleted = deleted + redis.call('HDEL', KEYS[1], ARGV[i])
  end
end
return deleted";

    /// <summary>Writes <paramref name="newValue" /> if the field still holds <paramref name="expected" /> (null: missing).</summary>
    public static async Task<bool> CompareAndSetFieldAsync(
        IDatabase db,
        RedisKey key,
        RedisValue field,
        RedisValue expected,
        RedisValue newValue
    ) =>
        (int)await db.ScriptEvaluateAsync(
            CompareAndSetFieldScript,
            [key,],
            [field, expected.IsNull ? "1" : "0", expected.IsNull ? RedisValue.EmptyString : expected, newValue,]
        ) ==
        1;

    /// <summary>Stamps the record's keep-alive; returns its five attributes, or null if the record does not exist.</summary>
    public static async Task<RedisValue[]?> KeepAliveAsync(IDatabase db, RedisKey clients, Guid clientId, long ticks)
    {
        var result = await db.ScriptEvaluateAsync(KeepAliveScript, [clients,], [clientId.ToString("D"), ticks,]);
        return result.IsNull ? null : (RedisValue[])result!;
    }

    /// <summary>Sets the record's client status; false if it does not exist.</summary>
    public static async Task<bool> SetStatusAsync(IDatabase db, RedisKey clients, Guid clientId, int status) =>
        (int)await db.ScriptEvaluateAsync(SetStatusScript, [clients,], [clientId.ToString("D"), status,]) == 1;

    /// <summary>
    ///     Writes a grant or a stop (<paramref name="coordinatorStatus" />, <paramref name="resources" />, the token) if
    ///     the record exists, has not seen a newer token than <paramref name="fencingToken" />, and (given
    ///     <paramref name="groupField" />) the lease still names <paramref name="coordinatorId" /> with that token.
    /// </summary>
    public static async Task<bool> GrantOrStopAsync(
        IDatabase db,
        RedisKey clients,
        RedisKey lease,
        Guid clientId,
        string? groupField,
        Guid coordinatorId,
        int fencingToken,
        int coordinatorStatus,
        string resources
    ) =>
        (int)await db.ScriptEvaluateAsync(
            GrantOrStopScript,
            [clients, lease,],
            [
                clientId.ToString("D"), groupField ?? string.Empty, coordinatorId.ToString(), fencingToken,
                coordinatorStatus, resources,
            ]
        ) ==
        1;

    /// <summary>Resets the record as a new registration writes it, keeping its token and keep-alive.</summary>
    public static async Task<bool> ResetAsync(
        IDatabase db,
        RedisKey clients,
        Guid clientId,
        int status,
        int coordinatorStatus,
        string resources
    ) =>
        (int)await db.ScriptEvaluateAsync(
            ResetScript,
            [clients,],
            [clientId.ToString("D"), status, coordinatorStatus, resources,]
        ) ==
        1;

    /// <summary>Deletes the records whose keep-alive still holds the given value, while the lease is held.</summary>
    public static Task<int> DeleteUnchangedWhileHoldingLeaseAsync(
        IDatabase db,
        RedisKey clients,
        RedisKey lease,
        RedisValue groupField,
        Guid coordinatorId,
        int fencingToken,
        IReadOnlyList<(Guid ClientId, RedisValue KeepAlive)> records
    )
    {
        var values = new List<RedisValue>
        {
            groupField,
            coordinatorId.ToString(),
            fencingToken,
        };
        foreach (var (clientId, keepAlive) in records)
        {
            values.Add(clientId.ToString("D"));
            values.Add(keepAlive);
        }

        return EvaluateCountAsync(db, DeleteExpiredScript, clients, lease, values);
    }

    /// <summary>ADR-0047: deletes 6.x records (field and JSON value) still holding their value, while the lease is held.</summary>
    public static Task<int> DeleteLegacyUnchangedWhileHoldingLeaseAsync(
        IDatabase db,
        RedisKey clients,
        RedisKey lease,
        RedisValue groupField,
        Guid coordinatorId,
        int fencingToken,
        IReadOnlyList<HashEntry> entries
    )
    {
        var values = new List<RedisValue>
        {
            groupField,
            coordinatorId.ToString(),
            fencingToken,
        };
        foreach (var entry in entries)
        {
            values.Add(entry.Name);
            values.Add(entry.Value);
        }

        return EvaluateCountAsync(db, DeleteLegacyScript, clients, lease, values);
    }

    private static async Task<int> EvaluateCountAsync(
        IDatabase db,
        string script,
        RedisKey clients,
        RedisKey lease,
        List<RedisValue> values
    ) =>
        (int)await db.ScriptEvaluateAsync(script, [clients, lease,], values.ToArray());
}
