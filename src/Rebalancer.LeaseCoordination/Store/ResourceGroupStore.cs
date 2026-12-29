using System.Collections.Generic;

namespace Rebalancer.LeaseCoordination.Store;

internal class ResourceGroupStore
{
    private readonly object ResourceLockObj = new();
    private List<string> resources;

    public ResourceGroupStore()
    {
        resources = new List<string>();
        AssignmentStatus = AssignmentStatus.AssignmentInProgress;
    }

    public AssignmentStatus AssignmentStatus { get; set; }

    /// <summary>Shared, like this store, by the client loop and both roles (ADR-0049).</summary>
    public StoreContact Contact { get; } = new();

    public GetResourcesResponse GetResources()
    {
        lock (ResourceLockObj)
        {
            if (AssignmentStatus == AssignmentStatus.ResourcesAssigned)
            {
                return new GetResourcesResponse
                {
                    Resources = new List<string>(resources),
                    AssignmentStatus = AssignmentStatus,
                };
            }

            return new GetResourcesResponse
            {
                Resources = new List<string>(),
                AssignmentStatus = AssignmentStatus,
            };
        }
    }

    public void SetResources(SetResourcesRequest request)
    {
        lock (ResourceLockObj)
        {
            resources = new List<string>(request.Resources);
            AssignmentStatus = request.AssignmentStatus;
        }
    }
}
