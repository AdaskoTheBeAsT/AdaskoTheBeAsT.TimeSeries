using AwesomeAssertions;
using Xunit;

namespace AdaskoTheBeAsT.TimeSeries.Serialization.UnitTests;

public class AtbtFlagsTests
{
    [Fact]
    public void None_ShouldBeZero()
    {
        // Arrange & Act
        const AtbtFeatures flags = AtbtFeatures.None;

        // Assert
        ((int)flags).Should().Be(0);
    }

    [Fact]
    public void HasRevisions_ShouldBeBit0()
    {
        // Arrange & Act
        const AtbtFeatures flags = AtbtFeatures.HasRevisions;

        // Assert
        ((int)flags).Should().Be(1);
    }

    [Fact]
    public void CompressedValues_ShouldBeBit1()
    {
        // Arrange & Act
        const AtbtFeatures flags = AtbtFeatures.CompressedValues;

        // Assert
        ((int)flags).Should().Be(2);
    }

    [Fact]
    public void HasIndex_ShouldBeBit2()
    {
        // Arrange & Act
        const AtbtFeatures flags = AtbtFeatures.HasIndex;

        // Assert
        ((int)flags).Should().Be(4);
    }

    [Fact]
    public void IsSorted_ShouldBeBit3()
    {
        // Arrange & Act
        const AtbtFeatures flags = AtbtFeatures.IsSorted;

        // Assert
        ((int)flags).Should().Be(8);
    }

    [Fact]
    public void IsAppendOnly_ShouldBeBit4()
    {
        // Arrange & Act
        const AtbtFeatures flags = AtbtFeatures.IsAppendOnly;

        // Assert
        ((int)flags).Should().Be(16);
    }

    [Fact]
    public void CombinedFlags_ShouldWorkCorrectly()
    {
        // Arrange & Act
        const AtbtFeatures flags = AtbtFeatures.HasIndex | AtbtFeatures.IsSorted | AtbtFeatures.IsAppendOnly;

        // Assert
        flags.HasFlag(AtbtFeatures.HasIndex).Should().BeTrue();
        flags.HasFlag(AtbtFeatures.IsSorted).Should().BeTrue();
        flags.HasFlag(AtbtFeatures.IsAppendOnly).Should().BeTrue();
        flags.HasFlag(AtbtFeatures.HasRevisions).Should().BeFalse();
        flags.HasFlag(AtbtFeatures.CompressedValues).Should().BeFalse();
    }
}
