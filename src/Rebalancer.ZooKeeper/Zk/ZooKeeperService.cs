using org.apache.zookeeper;
using org.apache.zookeeper.data;
using Rebalancer.Core.Logging;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Rebalancer.ZooKeeper.Zk;

public class ZooKeeperService : Watcher, IZooKeeperService
{
    private static readonly TimeSpan ConnectionLossBackoff = TimeSpan.FromMilliseconds(100);
    private readonly List<ACL> acl;
    private readonly byte[]? authData;
    private readonly string? authScheme;
    private readonly string zookeeperHosts;
    private string groupClientsPath = string.Empty;
    private string groupEpochPath = string.Empty;
    private string groupResourcesPath = string.Empty;
    private string groupStatusPath = string.Empty;
    private string groupStoppedPath = string.Empty;
    private Event.KeeperState keeperState;
    private string ownClientId;
    private bool sessionExpired;
    private CancellationToken sessionToken;
    private org.apache.zookeeper.ZooKeeper? zookeeper;

    /// <param name="zookeeperHosts">The ZooKeeper connection string.</param>
    /// <param name="acl">
    ///     ACL for every znode created. When null, CREATOR_ALL_ACL is used, which requires credentials. To keep
    ///     znodes open deliberately, pass ZooDefs.Ids.OPEN_ACL_UNSAFE without credentials (ADR-0011).
    /// </param>
    /// <param name="authScheme">Auth scheme added to every session, e.g. "digest", or null for none.</param>
    /// <param name="authData">
    ///     Auth data for <paramref name="authScheme" />, e.g. "user:password" as UTF-8. With
    ///     CREATOR_ALL_ACL every node of a resource group must use the same credentials, otherwise nodes cannot modify each
    ///     other's znodes.
    /// </param>
    /// <exception cref="ArgumentException">Neither <paramref name="acl" /> nor <paramref name="authScheme" /> is given.</exception>
    public ZooKeeperService(string zookeeperHosts, List<ACL>? acl, string? authScheme, byte[]? authData)
    {
        if (acl == null && authScheme == null)
        {
            throw new ArgumentException(
                "Either credentials (authScheme and authData) or an explicit ACL are required; pass ZooDefs.Ids.OPEN_ACL_UNSAFE " +
                "without credentials to keep znodes open deliberately (ADR-0011).",
                nameof(acl)
            );
        }

        this.zookeeperHosts = zookeeperHosts;
        this.authScheme = authScheme;
        this.authData = authData;
        this.acl = acl ?? ZooDefs.Ids.CREATOR_ALL_ACL;
        ownClientId = "-";
        sessionExpired = false;
    }

    // ADR-0044: a call without a session failed with a NullReferenceException before 7.0
    private org.apache.zookeeper.ZooKeeper Session =>
        zookeeper ??
        throw new InvalidOperationException(
            "No ZooKeeper session: StartSessionAsync was not called, or the session was closed"
        );

    public void SessionExpired() => sessionExpired = true;

    public async Task InitializeGlobalBarrierAsync(
        string clientsPath,
        string statusPath,
        string stoppedPath,
        string resourcesPath,
        string epochPath
    )
    {
        groupClientsPath = clientsPath;
        groupStatusPath = statusPath;
        groupStoppedPath = stoppedPath;
        groupResourcesPath = resourcesPath;
        groupEpochPath = epochPath;

        await EnsurePathAsync(groupClientsPath);
        await EnsurePathAsync(groupEpochPath);
        await EnsurePathAsync(groupStatusPath, BitConverter.GetBytes(0));
        await EnsurePathAsync(groupStoppedPath);
        await EnsurePathAsync(
            groupResourcesPath,
            Encoding.UTF8.GetBytes(JSONSerializer<ResourcesZnodeData>.Serialize(new ResourcesZnodeData()))
        );
    }

    public async Task InitializeResourceBarrierAsync(string clientsPath, string resourcesPath, string epochPath)
    {
        groupClientsPath = clientsPath;
        groupResourcesPath = resourcesPath;
        groupEpochPath = epochPath;

        await EnsurePathAsync(groupClientsPath);
        await EnsurePathAsync(groupEpochPath);
        await EnsurePathAsync(
            groupResourcesPath,
            Encoding.UTF8.GetBytes(JSONSerializer<ResourcesZnodeData>.Serialize(new ResourcesZnodeData()))
        );
    }

    public Event.KeeperState GetKeeperState() => keeperState;

    public async Task<bool> StartSessionAsync(TimeSpan sessionTimeout, TimeSpan connectTimeout, CancellationToken token)
    {
        sessionToken = token;
        Stopwatch sw = new();
        sw.Start();

        if (zookeeper != null)
        {
            await Session.closeAsync();
        }

        // forget the state of the previous session, otherwise a stale SyncConnected ends the wait below too early
        keeperState = Event.KeeperState.Disconnected;
        zookeeper = new org.apache.zookeeper.ZooKeeper(zookeeperHosts, (int)sessionTimeout.TotalMilliseconds, this);
        if (authScheme != null)
        {
            Session.addAuthInfo(authScheme, authData);
        }

        while (keeperState != Event.KeeperState.SyncConnected &&
               sw.Elapsed <= connectTimeout &&
               !token.IsCancellationRequested)
        {
            await WaitFor(TimeSpan.FromMilliseconds(50));
        }

        var connected = keeperState == Event.KeeperState.SyncConnected;
        sessionExpired = !connected;

        return connected;
    }

    public async Task CloseSessionAsync()
    {
        if (zookeeper != null)
        {
            await Session.closeAsync();
        }

        zookeeper = null;
    }

    /// <remarks>
    ///     PRB-0017: when the connection is lost during the create, ZooKeeper may have created the znode although the
    ///     reply never came. The retry then creates a second one, and the first would stay in the group as a client that never
    ///     answers, so it is deleted here.
    /// </remarks>
    public async Task<string> CreateClientAsync()
    {
        var previousClientId = ownClientId;
        var attempts = 0;
        var clientPath = await WithRetriesAsync(
            "create client znode",
            () =>
            {
                attempts++;
                return Session.createAsync(
                    $"{groupClientsPath}/c_",
                    Encoding.UTF8.GetBytes("0"),
                    acl,
                    CreateMode.EPHEMERAL_SEQUENTIAL
                );
            },
            "parent node"
        );
        ownClientId = clientPath.Substring(clientPath.LastIndexOf("/", StringComparison.Ordinal) + 1);
        if (attempts > 1)
        {
            await DeleteOtherClientsOfThisSessionAsync(previousClientId);
        }

        return clientPath;
    }

    public Task DeleteClientAsync(string clientPath) =>
        WithRetriesAsync("delete client znode", () => Session.deleteAsync(clientPath));

    public Task EnsurePathAsync(string znodePath, byte[]? bytesToSet = null) => WithRetriesAsync(
        $"ensure path {znodePath}",
        async () =>
        {
            if (await Session.existsAsync(znodePath) != null)
            {
                return;
            }

            try
            {
                await Session.createAsync(
                    znodePath,
                    bytesToSet ?? Encoding.UTF8.GetBytes("0"),
                    acl,
                    CreateMode.PERSISTENT
                );
            }
            catch (KeeperException.NodeExistsException)
            {
                // the node exists which is what we want
            }
        }
    );

    public Task<int> IncrementAndWatchEpochAsync(int currentEpoch, Watcher watcher) => WithRetriesAsync(
        "increment epoch",
        async () =>
        {
            var data = Encoding.UTF8.GetBytes("0");
            var stat = await Session.setDataAsync(groupEpochPath, data, currentEpoch);

            var dataRes = await Session.getDataAsync(groupEpochPath, watcher);
            if (dataRes.Stat.getVersion() == stat.getVersion())
            {
                return dataRes.Stat.getVersion();
            }

            throw new ZkStaleVersionException(
                "Between incrementing the epoch and setting a watch the epoch was incremented"
            );
        }
    );

    public Task<int> GetEpochAsync() => WithRetriesAsync(
        "get the current epoch",
        async () => (await Session.getDataAsync(groupEpochPath)).Stat.getVersion()
    );

    public Task<ClientsZnode> GetActiveClientsAsync() => WithRetriesAsync(
        "get the list of active clients",
        async () =>
        {
            var childrenResult = await Session.getChildrenAsync(groupClientsPath);
            return new ClientsZnode
            {
                Version = childrenResult.Stat.getVersion(),
                ClientPaths = childrenResult.Children.Select(x => $"{groupClientsPath}/{x}").ToList(),
            };
        },
        "clients node"
    );

    public Task<StatusZnode> GetStatusAsync() => WithRetriesAsync(
        "get the status znode",
        async () => ToStatus(await Session.getDataAsync(groupStatusPath))
    );

    public Task<int> SetStatus(StatusZnode statusZnode) => WithRetriesAsync(
        "set the status znode",
        async () =>
        {
            var data = BitConverter.GetBytes((int)statusZnode.RebalancingStatus);
            return (await Session.setDataAsync(groupStatusPath, data, statusZnode.Version)).getVersion();
        }
    );

    public Task SetFollowerAsStopped(string clientId) => WithRetriesAsync(
        $"set follower {clientId} as stopped",
        async () =>
        {
            try
            {
                await Session.createAsync(
                    $"{groupStoppedPath}/{clientId}",
                    Encoding.UTF8.GetBytes("0"),
                    acl,
                    CreateMode.EPHEMERAL
                );
            }
            catch (KeeperException.NodeExistsException)
            {
                // already recorded
            }
        },
        "stopped znode"
    );

    public Task SetFollowerAsStarted(string clientId) => WithRetriesAsync(
        $"set follower {clientId} as started",
        () => DeleteIfExistsAsync($"{groupStoppedPath}/{clientId}")
    );

    public Task<ResourcesZnode> GetResourcesAsync(Watcher? childWatcher, Watcher? dataWatcher) => WithRetriesAsync(
        "get the list of resources",
        async () =>
        {
            var dataResult = dataWatcher != null ? await Session.getDataAsync(groupResourcesPath, dataWatcher)
                : await Session.getDataAsync(groupResourcesPath);
            var childrenResult = childWatcher != null ? await Session.getChildrenAsync(groupResourcesPath, childWatcher)
                : await Session.getChildrenAsync(groupResourcesPath);

            return new ResourcesZnode
            {
                ResourceAssignments =
                    JSONSerializer<ResourcesZnodeData>.DeSerialize(Encoding.UTF8.GetString(dataResult.Data)) ??
                    new ResourcesZnodeData(),
                Resources = childrenResult.Children,
                Version = dataResult.Stat.getVersion(),
            };
        },
        "resources node"
    );

    public Task<int> SetResourcesAsync(ResourcesZnode resourcesZnode) => WithRetriesAsync(
        "set resource assignments",
        async () =>
        {
            var data = Encoding.UTF8.GetBytes(
                JSONSerializer<ResourcesZnodeData>.Serialize(resourcesZnode.ResourceAssignments)
            );
            return (await Session.setDataAsync(groupResourcesPath, data, resourcesZnode.Version)).getVersion();
        }
    );

    /// <summary>
    ///     ADR-0027: deletes the barrier of <paramref name="resource" /> only if it holds this client's id, with the
    ///     version just read, so a client never removes a barrier another client holds. No barrier, or another client's, is
    ///     not an error.
    /// </summary>
    public Task RemoveResourceBarrierAsync(string resource) => WithRetriesAsync(
        $"remove resource barrier on {resource}",
        async () =>
        {
            while (true)
            {
                var (exists, owner, version) = await GetResourceBarrierOwnerAsync(resource);
                if (!exists || !owner.Equals(ownClientId))
                {
                    return;
                }

                try
                {
                    await DeleteIfExistsAsync($"{groupResourcesPath}/{resource}/barrier", version);
                    return;
                }
                catch (KeeperException.BadVersionException)
                {
                    // the barrier was deleted and created again in between: read its owner again
                }
            }
        }
    );

    public async Task TryPutResourceBarrierAsync(string resource, CancellationToken waitToken, IRebalancerLogger logger)
    {
        var actionToPerform = $"try put resource barrier on {resource}";
        while (true)
        {
            var created = await WithRetriesAsync(
                actionToPerform,
                async () =>
                {
                    try
                    {
                        await Session.createAsync(
                            $"{groupResourcesPath}/{resource}/barrier",
                            Encoding.UTF8.GetBytes(ownClientId),
                            acl,
                            CreateMode.EPHEMERAL
                        );
                        return true;
                    }
                    catch (KeeperException.NodeExistsException)
                    {
                        return false;
                    }
                },
                "resource node"
            );
            if (created)
            {
                return;
            }

            var (exists, owner, _) = await GetResourceBarrierOwnerAsync(resource);
            if (exists && owner.Equals(ownClientId))
            {
                return;
            }

            logger.Info(ownClientId, $"Waiting for {owner} to release its barrier on {resource}");
            // wait for two seconds, will retry in next iteration
            for (var i = 0; i < 20; i++)
            {
                await WaitFor(TimeSpan.FromMilliseconds(100));
                if (waitToken.IsCancellationRequested)
                {
                    throw new ZkOperationCancelledException(
                        $"Could not {actionToPerform} as the operation was cancelled."
                    );
                }
            }
        }
    }

    public Task<List<string>> GetStoppedAsync() => WithRetriesAsync(
        "get the list of stopped clients",
        async () => (await Session.getChildrenAsync(groupStoppedPath)).Children,
        "stopped node"
    );

    public Task<int> WatchEpochAsync(Watcher watcher) => WithRetriesAsync(
        "set a watch on epoch",
        async () =>
        {
            var stat = await Session.existsAsync(groupEpochPath, watcher);

            // exists() returns null instead of throwing NoNodeException
            return stat?.getVersion() ??
                   throw new ZkInvalidOperationException(
                       "Could not set a watch on epoch as the epoch node does not exist."
                   );
        }
    );

    public Task<StatusZnode> WatchStatusAsync(Watcher watcher) => WithRetriesAsync(
        "set a watch on status",
        async () => ToStatus(await Session.getDataAsync(groupStatusPath, watcher)),
        "status node"
    );

    public Task WatchResourcesChildrenAsync(Watcher watcher) => WithRetriesAsync(
        "set a watch on resource children",
        () => Session.getChildrenAsync(groupResourcesPath, watcher),
        "resources node"
    );

    public Task<int> WatchResourcesDataAsync(Watcher watcher) => WithRetriesAsync(
        "set a watch on resource data",
        async () => (await Session.getDataAsync(groupResourcesPath, watcher)).Stat.getVersion(),
        "resources node"
    );

    public Task WatchNodesAsync(Watcher watcher) => WithRetriesAsync(
        "set a watch on clients children",
        () => Session.getChildrenAsync(groupClientsPath, watcher),
        "clients node"
    );

    public Task WatchSiblingNodeAsync(string siblingPath, Watcher watcher)
    {
        var actionToPerform = "set a watch on sibling client";
        return WithRetriesAsync(
            actionToPerform,
            async () =>
            {
                try
                {
                    await Session.getDataAsync(siblingPath, watcher);
                }
                catch (KeeperException.NoNodeException e)
                {
                    throw new ZkNoEphemeralNodeWatchException(
                        $"Could not {actionToPerform} as the client node does not exist.",
                        e
                    );
                }
            }
        );
    }

    /// <summary>
    ///     ADR 0010: when credentials are configured, reports znodes (typically created by an operator) whose ACL lets
    ///     anyone change them. Returns one message per open znode, or per znode whose ACL could not be read; never throws.
    /// </summary>
    internal async Task<List<string>> FindZnodesWritableByAnyoneAsync(IEnumerable<string> znodePaths)
    {
        List<string> findings = new();
        if (authScheme == null)
        {
            return findings;
        }

        const int anyChange =
            (int)(ZooDefs.Perms.WRITE | ZooDefs.Perms.CREATE | ZooDefs.Perms.DELETE | ZooDefs.Perms.ADMIN);
        foreach (var znodePath in znodePaths)
        {
            try
            {
                var acls = (await Session.getACLAsync(znodePath)).Acls;
                if (acls.Any(x =>
                        x.getId().getScheme() == "world" &&
                        x.getId().getId() == "anyone" &&
                        (x.getPerms() & anyChange) != 0
                    ))
                {
                    findings.Add(
                        $"ZooKeeper znode {znodePath} is writable by anyone although an ACL is configured: anyone who can " +
                        "reach the ensemble can change this resource group's assignments. Secure it with the group's " +
                        "credentials (see the ZooKeeper provider README)."
                    );
                }
            }
            catch (KeeperException.NoNodeException)
            {
                // nothing to secure
            }
            catch (Exception e)
            {
                findings.Add($"Could not verify the ACL of ZooKeeper znode {znodePath}: {e.GetType().Name}");
            }
        }

        return findings;
    }

    public override async Task process(WatchedEvent @event)
    {
        keeperState = @event.getState();
        if (keeperState == Event.KeeperState.Expired)
        {
            sessionExpired = true;
        }

        await Task.Yield();
    }

    private Task<(bool Exists, string Owner, int Version)> GetResourceBarrierOwnerAsync(string resource) =>
        WithRetriesAsync(
            "get resource barrier owner",
            async () =>
            {
                try
                {
                    var dataResult = await Session.getDataAsync($"{groupResourcesPath}/{resource}/barrier");
                    return (true, Encoding.UTF8.GetString(dataResult.Data), dataResult.Stat.getVersion());
                }
                catch (KeeperException.NoNodeException)
                {
                    return (false, string.Empty, -1);
                }
            }
        );

    // PRB-0017: the znodes a create left behind when its reply was lost; previousClientId is one this service knew
    // already. The create that succeeded came later in the same session, so the list includes every earlier one
    private Task DeleteOtherClientsOfThisSessionAsync(string previousClientId) => WithRetriesAsync(
        "delete client znodes of lost replies",
        async () =>
        {
            foreach (var child in (await Session.getChildrenAsync(groupClientsPath)).Children)
            {
                if (child == ownClientId || child == previousClientId)
                {
                    continue;
                }

                var stat = await Session.existsAsync($"{groupClientsPath}/{child}");
                if (stat != null && stat.getEphemeralOwner() == Session.getSessionId())
                {
                    await DeleteIfExistsAsync($"{groupClientsPath}/{child}");
                }
            }
        }
    );

    private async Task DeleteIfExistsAsync(string znodePath, int version = -1)
    {
        try
        {
            await Session.deleteAsync(znodePath, version);
        }
        catch (KeeperException.NoNodeException)
        {
            // gone already
        }
    }

    private static StatusZnode ToStatus(DataResult dataResult) => new()
    {
        RebalancingStatus = dataResult.Stat.getDataLength() > 0
            ? (RebalancingStatus)BitConverter.ToInt32(dataResult.Data, 0) : RebalancingStatus.NotSet,
        Version = dataResult.Stat.getVersion(),
    };

    private Task WithRetriesAsync(string actionToPerform, Func<Task> action, string requiredNode = "node") =>
        WithRetriesAsync(
            actionToPerform,
            async () =>
            {
                await action();
                return true;
            },
            requiredNode
        );

    // the one way to call ZooKeeper: tries again while the connection is lost, and reports its errors as this package's
    // exceptions (an action may throw one of those itself)
    private async Task<T> WithRetriesAsync<T>(
        string actionToPerform,
        Func<Task<T>> action,
        string requiredNode = "node"
    )
    {
        while (true)
        {
            await BlockUntilConnected(actionToPerform);

            try
            {
                return await action();
            }
            catch (KeeperException.ConnectionLossException)
            {
                await WaitFor(ConnectionLossBackoff); // back off, the next iteration will try again
            }
            catch (KeeperException.BadVersionException e)
            {
                throw new ZkStaleVersionException($"Could not {actionToPerform} due to a bad version number.", e);
            }
            catch (KeeperException.NoNodeException e)
            {
                throw new ZkInvalidOperationException(
                    $"Could not {actionToPerform} as the {requiredNode} does not exist.",
                    e
                );
            }
            catch (KeeperException.SessionExpiredException e)
            {
                throw new ZkSessionExpiredException($"Could not {actionToPerform} as the session has expired.", e);
            }
            catch (Exception e) when (e is not (ZkInvalidOperationException or ZkNoEphemeralNodeWatchException
                                          or ZkOperationCancelledException or ZkSessionExpiredException
                                          or ZkStaleVersionException))
            {
                throw new ZkInvalidOperationException($"Could not {actionToPerform} due to an unexpected error", e);
            }
        }
    }

    private async Task BlockUntilConnected(string logAction)
    {
        while (!sessionExpired &&
               !sessionToken.IsCancellationRequested &&
               keeperState != Event.KeeperState.SyncConnected)
        {
            if (keeperState == Event.KeeperState.Expired)
            {
                throw new ZkSessionExpiredException($"Could not {logAction} because the session has expired");
            }

            await WaitFor(TimeSpan.FromMilliseconds(100));
        }

        if (sessionToken.IsCancellationRequested)
        {
            throw new ZkOperationCancelledException($"Could not {logAction} because the operation was cancelled");
        }

        if (sessionExpired || keeperState == Event.KeeperState.Expired)
        {
            throw new ZkSessionExpiredException($"Could not {logAction} because the session has expired");
        }
    }

    private async Task WaitFor(TimeSpan waitPeriod)
    {
        try
        {
            await Task.Delay(waitPeriod, sessionToken);
        }
        catch (TaskCanceledException)
        {
        }
    }
}
