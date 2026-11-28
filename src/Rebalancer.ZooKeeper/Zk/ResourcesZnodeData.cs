using System;
using System.Collections.Generic;
using System.Runtime.Serialization;

namespace Rebalancer.ZooKeeper.Zk;

[Serializable]
[DataContract(Namespace = "Rebalancer", Name = "ResourcesZnodeData")]
public class ResourcesZnodeData
{
    public ResourcesZnodeData()
    {
        Assignments = new List<ResourceAssignment>();
    }

    [DataMember(Name = "Assignments")]
    public List<ResourceAssignment> Assignments { get; set; }

    // ADR-0044: as ResourceAssignment, a znode without "Assignments" reads as an empty list, not null
    [OnDeserialized]
    private void OnDeserialized(StreamingContext context) =>
        // ReSharper disable once NullCoalescingConditionIsAlwaysNotNullAccordingToAPIContract
        Assignments ??= new List<ResourceAssignment>();
}
