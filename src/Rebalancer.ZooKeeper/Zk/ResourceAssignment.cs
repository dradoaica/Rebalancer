using System;
using System.Runtime.Serialization;

namespace Rebalancer.ZooKeeper.Zk;

[Serializable]
[DataContract(Namespace = "Rebalancer", Name = "ResourceAssignment")]
public class ResourceAssignment
{
    [DataMember(Name = "r")]
    public string Resource { get; set; } = string.Empty;

    [DataMember(Name = "c")]
    public string ClientId { get; set; } = string.Empty;

    // ADR-0044: DataContract deserialization runs no initializers, so a znode without "r" or "c" (never written by the
    // library) would leave them null; they read as empty instead, as their annotations say
    [OnDeserialized]
    private void OnDeserialized(StreamingContext context)
    {
        // ReSharper disable NullCoalescingConditionIsAlwaysNotNullAccordingToAPIContract
        Resource ??= string.Empty;
        ClientId ??= string.Empty;
        // ReSharper restore NullCoalescingConditionIsAlwaysNotNullAccordingToAPIContract
    }
}
