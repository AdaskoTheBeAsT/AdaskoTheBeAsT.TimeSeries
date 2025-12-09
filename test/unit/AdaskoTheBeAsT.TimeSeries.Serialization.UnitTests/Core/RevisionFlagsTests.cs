using AwesomeAssertions;
using Xunit;

namespace AdaskoTheBeAsT.TimeSeries.Serialization.UnitTests;

public class RevisionFlagsTests
{
    [Fact]
    public void None_ShouldBeZero()
    {
        // Arrange & Act
        var flags = RevisionKinds.None;

        // Assert
        ((int)flags).Should().Be(0);
    }

    [Fact]
    public void ReleaseDeleted_ShouldBeBit0()
    {
        // Arrange & Act
        var flags = RevisionKinds.ReleaseDeleted;

        // Assert
        ((int)flags).Should().Be(1);
    }

    [Fact]
    public void EmbargoDateSet_ShouldBeBit1()
    {
        // Arrange & Act
        var flags = RevisionKinds.EmbargoDateSet;

        // Assert
        ((int)flags).Should().Be(2);
    }

    [Fact]
    public void CombinedFlags_ShouldWorkCorrectly()
    {
        // Arrange & Act
        var flags = RevisionKinds.ReleaseDeleted | RevisionKinds.EmbargoDateSet;

        // Assert
        flags.HasFlag(RevisionKinds.ReleaseDeleted).Should().BeTrue();
        flags.HasFlag(RevisionKinds.EmbargoDateSet).Should().BeTrue();
    }
}
