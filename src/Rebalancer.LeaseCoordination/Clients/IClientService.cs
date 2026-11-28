using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Rebalancer.LeaseCoordination.Clients;

/// <summary>
///     The client records of the lease-based backends (ADR-0029). Every time an implementation stores or returns
///     comes from the store's clock (<see cref="Client.LastKeepAlive" />, <see cref="Client.TimeNow" />), so nodes with
///     different clocks agree on who is alive. An implementation outside this library cannot signal a missing record in a
///     way the client recovers from; the built-in services re-register such a client (ADR-0014).
/// </summary>
public interface IClientService
{
    /// <summary>Registers a client of <paramref name="resourceGroup" /> as Waiting, with no resources.</summary>
    Task CreateClientAsync(string resourceGroup, Guid clientId);

    /// <summary>
    ///     The Waiting and Active clients of the group, each with the store's current time in
    ///     <see
    ///         cref="Client.TimeNow" />
    ///     , read after every write that completed before the call.
    /// </summary>
    /// <remarks>
    ///     PRB-0012: the coordinator's stop barrier compares this time with <see cref="Client.LastKeepAlive" />. An
    ///     implementation that leaves <see cref="Client.TimeNow" /> unset cannot show the barrier that a follower is still
    ///     starting its handlers; the coordinator logs a warning. ADR-0046 (7.0): the coordinator keeps resources with the
    ///     clients whose records say <see cref="CoordinatorStatus.ResourcesGranted" />, from their
    ///     <see cref="Client.AssignedResources" />; an implementation that returns an empty list there still works, without
    ///     keeping resources in place. The list must not be null.
    /// </remarks>
    Task<List<Client>> GetActiveClientsAsync(string resourceGroup);

    /// <summary>
    ///     Stamps the client's keep-alive with the store's clock and returns its record, including its granted resources
    ///     and the fencing token of that grant.
    /// </summary>
    /// <remarks>
    ///     PRB-0012: the stamp and the read must be one atomic operation, with the stamp taken no later than the read (as
    ///     the built-in services' single <c>UPDATE … OUTPUT</c> / <c>RETURNING</c> or script does). The stop barrier counts a
    ///     Waiting client as stopped only after a keep-alive stamped after the stop was recorded; a stamp written separately
    ///     from the read would let the barrier pass while the follower still acts on an earlier grant.
    /// </remarks>
    /// <exception cref="ClientNotFoundException">
    ///     The record does not exist (e.g. it expired, ADR-0014); the coordinator or
    ///     follower registers the client again with <see cref="CreateClientAsync" />.
    /// </exception>
    Task<Client> KeepAliveAsync(Guid clientId);

    /// <summary>Sets the client's own status.</summary>
    Task SetClientStatusAsync(Guid clientId, ClientStatus clientStatus);

    /// <summary>
    ///     Tells the clients to stop, only where their record's fencing token is not higher than
    ///     <paramref
    ///         name="fencingToken" />
    ///     ; <see cref="ModifyClientResult.FencingTokenViolation" /> if any is.
    /// </summary>
    Task<ModifyClientResult> StopActivityAsync(int fencingToken, List<Client> clients);

    /// <summary>
    ///     Grants each client its resources with <paramref name="fencingToken" />, all or none, only where the record's
    ///     token is not higher; <see cref="ModifyClientResult.FencingTokenViolation" /> otherwise.
    /// </summary>
    Task<ModifyClientResult> StartActivityAsync(int fencingToken, List<ClientStartRequest> clientStartRequests);

    /// <summary>
    ///     ADR-0014: deletes the records of <paramref name="resourceGroup" /> whose last keep-alive is older than
    ///     <paramref name="retention" /> by the store's clock, only while <paramref name="coordinatorClientId" /> holds the
    ///     lease with <paramref name="fencingToken" />, and never the coordinator's own record. Returns the number deleted.
    ///     The default implementation deletes nothing, so custom implementations keep their 2.x behavior.
    /// </summary>
    Task<int> DeleteExpiredClientsAsync(
        string resourceGroup,
        Guid coordinatorClientId,
        int fencingToken,
        TimeSpan retention
    ) => Task.FromResult(0);

    /// <summary>
    ///     ADR-0014: removes this client's own record on a clean stop. The default implementation marks it
    ///     <see
    ///         cref="ClientStatus.Terminated" />
    ///     , as in 2.x.
    /// </summary>
    Task DeleteClientAsync(Guid clientId) => SetClientStatusAsync(clientId, ClientStatus.Terminated);
}
