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

    public async Task<string> CreateClientAsync()
    {
        var actionToPerform = "create client znode";
        while (true)
        {
            await BlockUntilConnected(actionToPerform);

            try
            {
                var clientPath = await Session.createAsync(
                    $"{groupClientsPath}/c_",
                    Encoding.UTF8.GetBytes("0"),
                    acl,
                    CreateMode.EPHEMERAL_SEQUENTIAL
                );

                ownClientId = clientPath.Substring(clientPath.LastIndexOf("/", StringComparison.Ordinal) + 1);

                return clientPath;
            }
            catch (KeeperException.NoNodeException e)
            {
                throw new ZkInvalidOperationException($"Could not {actionToPerform} as parent node does not exist", e);
            }
            catch (KeeperException.ConnectionLossException)
            {
                await WaitFor(ConnectionLossBackoff); // back off, the next iteration will try again
            }
            catch (KeeperException.SessionExpiredException e)
            {
                throw new ZkSessionExpiredException($"Could not {actionToPerform} as the session has expired: ", e);
            }
            catch (Exception e)
            {
                throw new ZkInvalidOperationException($"Could not {actionToPerform} due to an unexpected error", e);
            }
        }
    }

    public async Task DeleteClientAsync(string clientPath)
    {
        var actionToPerform = "delete client znode";
        var succeeded = false;
        while (!succeeded)
        {
            await BlockUntilConnected(actionToPerform);

            try
            {
                await Session.deleteAsync(clientPath);
                succeeded = true;
            }
            catch (KeeperException.NoNodeException e)
            {
                throw new ZkInvalidOperationException($"Could not {actionToPerform} as the node does not exist.", e);
            }
            catch (KeeperException.ConnectionLossException)
            {
                await WaitFor(ConnectionLossBackoff); // back off, the next iteration will try again
            }
            catch (KeeperException.SessionExpiredException e)
            {
                throw new ZkSessionExpiredException($"Could not {actionToPerform} as the session has expired.", e);
            }
            catch (Exception e)
            {
                throw new ZkInvalidOperationException($"Could not {actionToPerform} due to an unexpected error", e);
            }
        }
    }

    public async Task EnsurePathAsync(string znodePath, byte[]? bytesToSet = null)
    {
        var actionToPerform = $"ensure path {znodePath}";
        var succeeded = false;
        while (!succeeded)
        {
            await BlockUntilConnected(actionToPerform);

            try
            {
                var znodeStat = await Session.existsAsync(znodePath);
                if (znodeStat == null)
                {
                    if (bytesToSet == null)
                    {
                        bytesToSet = Encoding.UTF8.GetBytes("0");
                    }

                    await Session.createAsync(znodePath, bytesToSet, acl, CreateMode.PERSISTENT);
                }

                succeeded = true;
            }
            catch (KeeperException.NodeExistsException)
            {
                succeeded = true; // the node exists which is what we want
            }
            catch (KeeperException.ConnectionLossException)
            {
                await WaitFor(ConnectionLossBackoff); // back off, the next iteration will try again
            }
            catch (KeeperException.SessionExpiredException e)
            {
                throw new ZkSessionExpiredException($"Could not {actionToPerform} as the session has expired.", e);
            }
            catch (Exception e)
            {
                throw new ZkInvalidOperationException($"Could not {actionToPerform} due to an unexpected error", e);
            }
        }
    }

    public async Task<int> IncrementAndWatchEpochAsync(int currentEpoch, Watcher watcher)
    {
        var actionToPerform = "increment epoch";
        while (true)
        {
            await BlockUntilConnected(actionToPerform);

            try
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
            catch (KeeperException.BadVersionException e)
            {
                throw new ZkStaleVersionException(
                    $"Could not {actionToPerform} as the current epoch was incremented already.",
                    e
                );
            }
            catch (KeeperException.NoNodeException e)
            {
                throw new ZkInvalidOperationException($"Could not {actionToPerform} as the node does not exist.", e);
            }
            catch (KeeperException.ConnectionLossException)
            {
                await WaitFor(ConnectionLossBackoff); // back off, the next iteration will try again
            }
            catch (KeeperException.SessionExpiredException e)
            {
                throw new ZkSessionExpiredException($"Could not {actionToPerform} as the session has expired: ", e);
            }
            catch (Exception e)
            {
                throw new ZkInvalidOperationException($"Could not {actionToPerform} due to an unexpected error", e);
            }
        }
    }

    public async Task<int> GetEpochAsync()
    {
        var actionToPerform = "get the current epoch";
        while (true)
        {
            await BlockUntilConnected(actionToPerform);

            try
            {
                var dataResult = await Session.getDataAsync(groupEpochPath);
                return dataResult.Stat.getVersion();
            }
            catch (KeeperException.NoNodeException e)
            {
                throw new ZkInvalidOperationException($"Could not {actionToPerform} as the node does not exist.", e);
            }
            catch (KeeperException.ConnectionLossException)
            {
                await WaitFor(ConnectionLossBackoff); // back off, the next iteration will try again
            }
            catch (KeeperException.SessionExpiredException e)
            {
                throw new ZkSessionExpiredException($"Could not {actionToPerform} as the session has expired: ", e);
            }
            catch (Exception e)
            {
                throw new ZkInvalidOperationException($"Could not {actionToPerform} due to an unexpected error", e);
            }
        }
    }

    public async Task<ClientsZnode> GetActiveClientsAsync()
    {
        var actionToPerform = "get the list of active clients";
        while (true)
        {
            await BlockUntilConnected(actionToPerform);

            try
            {
                var childrenResult = await Session.getChildrenAsync(groupClientsPath);
                var childrenPaths = childrenResult.Children.Select(x => $"{groupClientsPath}/{x}").ToList();
                return new ClientsZnode
                {
                    Version = childrenResult.Stat.getVersion(),
                    ClientPaths = childrenPaths,
                };
            }
            catch (KeeperException.NoNodeException e)
            {
                throw new ZkInvalidOperationException(
                    $"Could not {actionToPerform} as the clients node does not exist.",
                    e
                );
            }
            catch (KeeperException.ConnectionLossException)
            {
                await WaitFor(ConnectionLossBackoff); // back off, the next iteration will try again
            }
            catch (KeeperException.SessionExpiredException e)
            {
                throw new ZkSessionExpiredException($"Could not {actionToPerform} as the session has expired: ", e);
            }
            catch (Exception e)
            {
                throw new ZkInvalidOperationException($"Could not {actionToPerform} due to an unexpected error", e);
            }
        }
    }

    public async Task<StatusZnode> GetStatusAsync()
    {
        var actionToPerform = "get the status znode";
        while (true)
        {
            await BlockUntilConnected(actionToPerform);

            try
            {
                var dataResult = await Session.getDataAsync(groupStatusPath);
                var status = RebalancingStatus.NotSet;
                if (dataResult.Stat.getDataLength() > 0)
                {
                    status = (RebalancingStatus)BitConverter.ToInt32(dataResult.Data, 0);
                }

                return new StatusZnode
                {
                    RebalancingStatus = status,
                    Version = dataResult.Stat.getVersion(),
                };
            }
            catch (KeeperException.NoNodeException e)
            {
                throw new ZkInvalidOperationException($"Could not {actionToPerform} as the node does not exist.", e);
            }
            catch (KeeperException.ConnectionLossException)
            {
                await WaitFor(ConnectionLossBackoff); // back off, the next iteration will try again
            }
            catch (KeeperException.SessionExpiredException e)
            {
                throw new ZkSessionExpiredException($"Could not {actionToPerform} as the session has expired: ", e);
            }
            catch (Exception e)
            {
                throw new ZkInvalidOperationException($"Could not {actionToPerform} due to an unexpected error", e);
            }
        }
    }

    public async Task<int> SetStatus(StatusZnode statusZnode)
    {
        var actionToPerform = "set the status znode";
        while (true)
        {
            await BlockUntilConnected(actionToPerform);

            try
            {
                var data = BitConverter.GetBytes((int)statusZnode.RebalancingStatus);
                var stat = await Session.setDataAsync(groupStatusPath, data, statusZnode.Version);
                return stat.getVersion();
            }
            catch (KeeperException.BadVersionException e)
            {
                throw new ZkStaleVersionException($"Could not {actionToPerform} due to a bad version number.", e);
            }
            catch (KeeperException.NoNodeException e)
            {
                throw new ZkInvalidOperationException($"Could not {actionToPerform} as the node does not exist.", e);
            }
            catch (KeeperException.ConnectionLossException)
            {
                await WaitFor(ConnectionLossBackoff); // back off, the next iteration will try again
            }
            catch (KeeperException.SessionExpiredException e)
            {
                throw new ZkSessionExpiredException($"Could not {actionToPerform} as the session has expired: ", e);
            }
            catch (Exception e)
            {
                throw new ZkInvalidOperationException($"Could not {actionToPerform} due to an unexpected error", e);
            }
        }
    }

    public async Task SetFollowerAsStopped(string clientId)
    {
        var actionToPerform = $"set follower {clientId} as stopped";
        var succeeded = false;
        while (!succeeded)
        {
            await BlockUntilConnected(actionToPerform);

            try
            {
                await Session.createAsync(
                    $"{groupStoppedPath}/{clientId}",
                    Encoding.UTF8.GetBytes("0"),
                    acl,
                    CreateMode.EPHEMERAL
                );

                succeeded = true;
            }
            catch (KeeperException.NodeExistsException)
            {
                succeeded = true;
            }
            catch (KeeperException.NoNodeException e)
            {
                throw new ZkInvalidOperationException(
                    $"Could not {actionToPerform} as the stopped znode does not exist.",
                    e
                );
            }
            catch (KeeperException.ConnectionLossException)
            {
                await WaitFor(ConnectionLossBackoff); // back off, the next iteration will try again
            }
            catch (KeeperException.SessionExpiredException e)
            {
                throw new ZkSessionExpiredException($"Could not {actionToPerform} as the session has expired: ", e);
            }
            catch (Exception e)
            {
                throw new ZkInvalidOperationException($"Could not {actionToPerform} due to an unexpected error", e);
            }
        }
    }

    public async Task SetFollowerAsStarted(string clientId)
    {
        var actionToPerform = $"set follower {clientId} as started";
        var succeeded = false;
        while (!succeeded)
        {
            await BlockUntilConnected(actionToPerform);

            try
            {
                await Session.deleteAsync($"{groupStoppedPath}/{clientId}");
                succeeded = true;
            }
            catch (KeeperException.NoNodeException)
            {
                succeeded = true;
            }
            catch (KeeperException.ConnectionLossException)
            {
                await WaitFor(ConnectionLossBackoff); // back off, the next iteration will try again
            }
            catch (KeeperException.SessionExpiredException e)
            {
                throw new ZkSessionExpiredException($"Could not {actionToPerform} as the session has expired: ", e);
            }
            catch (Exception e)
            {
                throw new ZkInvalidOperationException($"Could not {actionToPerform} due to an unexpected error", e);
            }
        }
    }

    public async Task<ResourcesZnode> GetResourcesAsync(Watcher? childWatcher, Watcher? dataWatcher)
    {
        var actionToPerform = "get the list of resources";
        while (true)
        {
            await BlockUntilConnected(actionToPerform);

            try
            {
                DataResult dataResult;
                if (dataWatcher != null)
                {
                    dataResult = await Session.getDataAsync(groupResourcesPath, dataWatcher);
                }
                else
                {
                    dataResult = await Session.getDataAsync(groupResourcesPath);
                }

                ChildrenResult childrenResult;
                if (childWatcher != null)
                {
                    childrenResult = await Session.getChildrenAsync(groupResourcesPath, childWatcher);
                }
                else
                {
                    childrenResult = await Session.getChildrenAsync(groupResourcesPath);
                }

                var resourcesZnodeData = JSONSerializer<ResourcesZnodeData>.DeSerialize(
                    Encoding.UTF8.GetString(dataResult.Data)
                );

                if (resourcesZnodeData == null)
                {
                    resourcesZnodeData = new ResourcesZnodeData();
                }

                return new ResourcesZnode
                {
                    ResourceAssignments = resourcesZnodeData,
                    Resources = childrenResult.Children,
                    Version = dataResult.Stat.getVersion(),
                };
            }
            catch (KeeperException.NoNodeException e)
            {
                throw new ZkInvalidOperationException(
                    $"Could not {actionToPerform} as the resources node does not exist.",
                    e
                );
            }
            catch (KeeperException.ConnectionLossException)
            {
                await WaitFor(ConnectionLossBackoff); // back off, the next iteration will try again
            }
            catch (KeeperException.SessionExpiredException e)
            {
                throw new ZkSessionExpiredException($"Could not {actionToPerform} as the session has expired: ", e);
            }
            catch (Exception e)
            {
                throw new ZkInvalidOperationException($"Could not {actionToPerform} due to an unexpected error", e);
            }
        }
    }

    public async Task<int> SetResourcesAsync(ResourcesZnode resourcesZnode)
    {
        var actionToPerform = "set resource assignments";
        while (true)
        {
            await BlockUntilConnected(actionToPerform);

            try
            {
                var data = Encoding.UTF8.GetBytes(
                    JSONSerializer<ResourcesZnodeData>.Serialize(resourcesZnode.ResourceAssignments)
                );
                var stat = await Session.setDataAsync(groupResourcesPath, data, resourcesZnode.Version);
                return stat.getVersion();
            }
            catch (KeeperException.BadVersionException e)
            {
                throw new ZkStaleVersionException($"Could not {actionToPerform} due to a bad version number.", e);
            }
            catch (KeeperException.NoNodeException e)
            {
                throw new ZkInvalidOperationException($"Could not {actionToPerform} as the node does not exist.", e);
            }
            catch (KeeperException.ConnectionLossException)
            {
                await WaitFor(ConnectionLossBackoff); // back off, the next iteration will try again
            }
            catch (KeeperException.SessionExpiredException e)
            {
                throw new ZkSessionExpiredException($"Could not {actionToPerform} as the session has expired: ", e);
            }
            catch (Exception e)
            {
                throw new ZkInvalidOperationException($"Could not {actionToPerform} due to an unexpected error", e);
            }
        }
    }

    /// <summary>
    ///     ADR-0027: deletes the barrier of <paramref name="resource" /> only if it holds this client's id, with the
    ///     version just read, so a client never removes a barrier another client holds. No barrier, or another client's, is
    ///     not an error.
    /// </summary>
    public async Task RemoveResourceBarrierAsync(string resource)
    {
        var actionToPerform = $"remove resource barrier on {resource}";
        var succeeded = false;
        while (!succeeded)
        {
            await BlockUntilConnected(actionToPerform);

            try
            {
                var (exists, owner, version) = await GetResourceBarrierOwnerAsync(resource);
                if (exists && owner.Equals(ownClientId))
                {
                    await Session.deleteAsync($"{groupResourcesPath}/{resource}/barrier", version);
                }

                succeeded = true;
            }
            catch (KeeperException.NoNodeException)
            {
                succeeded = true;
            }
            catch (KeeperException.BadVersionException)
            {
                // the barrier was deleted and created again in between: read its owner again
            }
            catch (ZkSessionExpiredException)
            {
                throw;
            }
            catch (ZkInvalidOperationException)
            {
                throw;
            }
            catch (KeeperException.ConnectionLossException)
            {
                await WaitFor(ConnectionLossBackoff); // back off, the next iteration will try again
            }
            catch (KeeperException.SessionExpiredException e)
            {
                throw new ZkSessionExpiredException($"Could not {actionToPerform} as the session has expired: ", e);
            }
            catch (Exception e)
            {
                throw new ZkInvalidOperationException($"Could not {actionToPerform} due to an unexpected error", e);
            }
        }
    }

    public async Task TryPutResourceBarrierAsync(string resource, CancellationToken waitToken, IRebalancerLogger logger)
    {
        Stopwatch sw = new();
        sw.Start();
        var actionToPerform = $"try put resource barrier on {resource}";
        var succeeded = false;
        while (!succeeded)
        {
            await BlockUntilConnected(actionToPerform);

            try
            {
                await Session.createAsync(
                    $"{groupResourcesPath}/{resource}/barrier",
                    Encoding.UTF8.GetBytes(ownClientId),
                    acl,
                    CreateMode.EPHEMERAL
                );
                succeeded = true;
            }
            catch (KeeperException.NodeExistsException)
            {
                var (exists, owner, _) = await GetResourceBarrierOwnerAsync(resource);
                if (exists && owner.Equals(ownClientId))
                {
                    succeeded = true;
                }
                else
                {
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
            catch (KeeperException.NoNodeException e)
            {
                throw new ZkInvalidOperationException(
                    $"Could not {actionToPerform} as the resource node does not exist.",
                    e
                );
            }
            catch (KeeperException.ConnectionLossException)
            {
                await WaitFor(ConnectionLossBackoff); // back off, the next iteration will try again
            }
            catch (KeeperException.SessionExpiredException e)
            {
                throw new ZkSessionExpiredException($"Could not {actionToPerform} as the session has expired: ", e);
            }
            catch (Exception e)
            {
                throw new ZkInvalidOperationException($"Could not {actionToPerform} due to an unexpected error", e);
            }
        }
    }

    public async Task<List<string>> GetStoppedAsync()
    {
        var actionToPerform = "get the list of stopped clients";
        while (true)
        {
            await BlockUntilConnected(actionToPerform);

            try
            {
                var childrenResult = await Session.getChildrenAsync(groupStoppedPath);
                return childrenResult.Children;
            }
            catch (KeeperException.NoNodeException e)
            {
                throw new ZkInvalidOperationException(
                    $"Could not {actionToPerform} as the stopped node does not exist.",
                    e
                );
            }
            catch (KeeperException.ConnectionLossException)
            {
                await WaitFor(ConnectionLossBackoff); // back off, the next iteration will try again
            }
            catch (KeeperException.SessionExpiredException e)
            {
                throw new ZkSessionExpiredException($"Could not {actionToPerform} as the session has expired: ", e);
            }
            catch (Exception e)
            {
                throw new ZkInvalidOperationException($"Could not {actionToPerform} due to an unexpected error", e);
            }
        }
    }

    public async Task<int> WatchEpochAsync(Watcher watcher)
    {
        var actionToPerform = "set a watch on epoch";
        while (true)
        {
            await BlockUntilConnected(actionToPerform);

            try
            {
                var stat = await Session.existsAsync(groupEpochPath, watcher);
                if (stat == null)
                {
                    // exists() returns null instead of throwing NoNodeException
                    throw new ZkInvalidOperationException(
                        $"Could not {actionToPerform} as the epoch node does not exist."
                    );
                }

                return stat.getVersion();
            }
            catch (KeeperException.NoNodeException e)
            {
                throw new ZkInvalidOperationException(
                    $"Could not {actionToPerform} as the epoch node does not exist.",
                    e
                );
            }
            catch (KeeperException.ConnectionLossException)
            {
                await WaitFor(ConnectionLossBackoff); // back off, the next iteration will try again
            }
            catch (KeeperException.SessionExpiredException e)
            {
                throw new ZkSessionExpiredException($"Could not {actionToPerform} as the session has expired: ", e);
            }
            catch (Exception e)
            {
                throw new ZkInvalidOperationException($"Could not {actionToPerform} due to an unexpected error", e);
            }
        }
    }

    public async Task<StatusZnode> WatchStatusAsync(Watcher watcher)
    {
        var actionToPerform = "set a watch on status";
        while (true)
        {
            await BlockUntilConnected(actionToPerform);

            try
            {
                var dataResult = await Session.getDataAsync(groupStatusPath, watcher);
                var status = RebalancingStatus.NotSet;
                if (dataResult.Stat.getDataLength() > 0)
                {
                    status = (RebalancingStatus)BitConverter.ToInt32(dataResult.Data, 0);
                }

                return new StatusZnode
                {
                    RebalancingStatus = status,
                    Version = dataResult.Stat.getVersion(),
                };
            }
            catch (KeeperException.NoNodeException e)
            {
                throw new ZkInvalidOperationException(
                    $"Could not {actionToPerform} as the status node does not exist.",
                    e
                );
            }
            catch (KeeperException.ConnectionLossException)
            {
                await WaitFor(ConnectionLossBackoff); // back off, the next iteration will try again
            }
            catch (KeeperException.SessionExpiredException e)
            {
                throw new ZkSessionExpiredException($"Could not {actionToPerform} as the session has expired: ", e);
            }
            catch (Exception e)
            {
                throw new ZkInvalidOperationException($"Could not {actionToPerform} due to an unexpected error", e);
            }
        }
    }

    public async Task WatchResourcesChildrenAsync(Watcher watcher)
    {
        var actionToPerform = "set a watch on resource children";
        var succeeded = false;
        while (!succeeded)
        {
            await BlockUntilConnected(actionToPerform);

            try
            {
                await Session.getChildrenAsync(groupResourcesPath, watcher);
                succeeded = true;
            }
            catch (KeeperException.NoNodeException e)
            {
                throw new ZkInvalidOperationException(
                    $"Could not {actionToPerform} as the resources node does not exist.",
                    e
                );
            }
            catch (KeeperException.ConnectionLossException)
            {
                await WaitFor(ConnectionLossBackoff); // back off, the next iteration will try again
            }
            catch (KeeperException.SessionExpiredException e)
            {
                throw new ZkSessionExpiredException($"Could not {actionToPerform} as the session has expired: ", e);
            }
            catch (Exception e)
            {
                throw new ZkInvalidOperationException($"Could not {actionToPerform} due to an unexpected error", e);
            }
        }
    }

    public async Task<int> WatchResourcesDataAsync(Watcher watcher)
    {
        var actionToPerform = "set a watch on resource data";
        while (true)
        {
            await BlockUntilConnected(actionToPerform);

            try
            {
                var data = await Session.getDataAsync(groupResourcesPath, watcher);
                return data.Stat.getVersion();
            }
            catch (KeeperException.NoNodeException e)
            {
                throw new ZkInvalidOperationException(
                    $"Could not {actionToPerform} as the resources node does not exist.",
                    e
                );
            }
            catch (KeeperException.ConnectionLossException)
            {
                await WaitFor(ConnectionLossBackoff); // back off, the next iteration will try again
            }
            catch (KeeperException.SessionExpiredException e)
            {
                throw new ZkSessionExpiredException($"Could not {actionToPerform} as the session has expired: ", e);
            }
            catch (Exception e)
            {
                throw new ZkInvalidOperationException($"Could not {actionToPerform} due to an unexpected error", e);
            }
        }
    }

    public async Task WatchNodesAsync(Watcher watcher)
    {
        var actionToPerform = "set a watch on clients children";
        var succeeded = false;
        while (!succeeded)
        {
            await BlockUntilConnected(actionToPerform);

            try
            {
                await Session.getChildrenAsync(groupClientsPath, watcher);
                succeeded = true;
            }
            catch (KeeperException.NoNodeException e)
            {
                throw new ZkInvalidOperationException(
                    $"Could not {actionToPerform} as the clients node does not exist.",
                    e
                );
            }
            catch (KeeperException.ConnectionLossException)
            {
                await WaitFor(ConnectionLossBackoff); // back off, the next iteration will try again
            }
            catch (KeeperException.SessionExpiredException e)
            {
                throw new ZkSessionExpiredException($"Could not {actionToPerform} as the session has expired: ", e);
            }
            catch (Exception e)
            {
                throw new ZkInvalidOperationException($"Could not {actionToPerform} due to an unexpected error", e);
            }
        }
    }

    public async Task WatchSiblingNodeAsync(string siblingPath, Watcher watcher)
    {
        var actionToPerform = "set a watch on sibling client";
        var succeeded = false;
        while (!succeeded)
        {
            await BlockUntilConnected(actionToPerform);

            try
            {
                await Session.getDataAsync(siblingPath, watcher);
                succeeded = true;
            }
            catch (KeeperException.NoNodeException e)
            {
                throw new ZkNoEphemeralNodeWatchException(
                    $"Could not {actionToPerform} as the client node does not exist.",
                    e
                );
            }
            catch (KeeperException.ConnectionLossException)
            {
                await WaitFor(ConnectionLossBackoff); // back off, the next iteration will try again
            }
            catch (KeeperException.SessionExpiredException e)
            {
                throw new ZkSessionExpiredException($"Could not {actionToPerform} as the session has expired: ", e);
            }
            catch (Exception e)
            {
                throw new ZkInvalidOperationException($"Could not {actionToPerform} due to an unexpected error", e);
            }
        }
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

    private async Task<(bool Exists, string Owner, int Version)> GetResourceBarrierOwnerAsync(string resource)
    {
        var actionToPerform = "get resource barrier owner";
        while (true)
        {
            await BlockUntilConnected(actionToPerform);

            try
            {
                var dataResult = await Session.getDataAsync($"{groupResourcesPath}/{resource}/barrier");
                return (true, Encoding.UTF8.GetString(dataResult.Data), dataResult.Stat.getVersion());
            }
            catch (KeeperException.NoNodeException)
            {
                return (false, string.Empty, -1);
            }
            catch (KeeperException.ConnectionLossException)
            {
                await WaitFor(ConnectionLossBackoff); // back off, the next iteration will try again
            }
            catch (KeeperException.SessionExpiredException e)
            {
                throw new ZkSessionExpiredException($"Could not {actionToPerform} as the session has expired: ", e);
            }
            catch (Exception e)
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
