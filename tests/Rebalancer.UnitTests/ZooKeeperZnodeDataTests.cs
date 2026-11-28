using Rebalancer.ZooKeeper.Zk;
using Xunit;

namespace Rebalancer.UnitTests;

/// <summary>
///     ADR-0044 (independent review of CR-0018, N1): the znode data types are annotated non-null, and DataContract
///     deserialization runs no initializers, so members missing from a znode must still read as empty, not null.
/// </summary>
public sealed class ZooKeeperZnodeDataTests
{
    [Fact]
    public void MembersMissingFromAZnode_ReadAsEmpty()
    {
        var data = JSONSerializer<ResourcesZnodeData>.DeSerialize("""{"Assignments":[{}]}""");

        var assignment = Assert.Single(data!.Assignments);
        Assert.Equal(string.Empty, assignment.Resource);
        Assert.Equal(string.Empty, assignment.ClientId);
        Assert.Empty(JSONSerializer<ResourcesZnodeData>.DeSerialize("{}")!.Assignments);
    }

    [Fact]
    public void WrittenAssignments_ReadBackUnchanged()
    {
        var written = new ResourcesZnodeData();
        written.Assignments.Add(
            new ResourceAssignment
            {
                Resource = "orders,eu",
                ClientId = "c-1",
            }
        );

        var read = JSONSerializer<ResourcesZnodeData>.DeSerialize(
            JSONSerializer<ResourcesZnodeData>.Serialize(written)
        );

        var assignment = Assert.Single(read!.Assignments);
        Assert.Equal(("orders,eu", "c-1"), (assignment.Resource, assignment.ClientId));
    }
}
