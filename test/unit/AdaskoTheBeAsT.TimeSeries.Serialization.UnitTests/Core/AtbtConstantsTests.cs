using AwesomeAssertions;
using Xunit;

namespace AdaskoTheBeAsT.TimeSeries.Serialization.UnitTests;

public class AtbtConstantsTests
{
    [Fact]
    public void Magic_ShouldBeATBT()
    {
        // Arrange & Act
        var magic = AtbtConstants.Magic;

        // Assert - "ATBT" in ASCII = 0x41544254
        magic.Should().Be(0x41544254);
    }

    [Fact]
    public void MagicReversed_ShouldBeTBTA()
    {
        // Arrange & Act
        var magicReversed = AtbtConstants.MagicReversed;

        // Assert - "TBTA" in ASCII = 0x54425441
        magicReversed.Should().Be(0x54425441);
    }

    [Fact]
    public void FormatVersion_ShouldBe0x0100()
    {
        // Arrange & Act
        var version = AtbtConstants.FormatVersion;

        // Assert
        version.Should().Be(0x0100);
    }

    [Fact]
    public void HeaderSize_ShouldBe64Bytes()
    {
        // Arrange & Act
        var size = AtbtConstants.HeaderSize;

        // Assert
        size.Should().Be(64);
    }

    [Fact]
    public void FooterSize_ShouldBe32Bytes()
    {
        // Arrange & Act
        var size = AtbtConstants.FooterSize;

        // Assert
        size.Should().Be(32);
    }

    [Fact]
    public void IndexEntrySize_ShouldBe12Bytes()
    {
        // Arrange & Act
        var size = AtbtConstants.IndexEntrySize;

        // Assert - DateTicks(8) + ValueOffset(4) = 12
        size.Should().Be(12);
    }

    [Fact]
    public void ValueEntrySize_ShouldBe24Bytes()
    {
        // Arrange & Act
        var size = AtbtConstants.ValueEntrySize;

        // Assert - DateTicks(8) + Value(16) = 24
        size.Should().Be(24);
    }

    [Fact]
    public void RevisionEntrySize_ShouldBe43Bytes()
    {
        // Arrange & Act
        var size = AtbtConstants.RevisionEntrySize;

        // Assert - ReleaseDate(8) + RevisionDate(8) + HasEmbargo(1) + EmbargoDate(8) + Flags(2) + Value(16) = 43
        size.Should().Be(43);
    }

    [Fact]
    public void FileExtension_ShouldBeATBT()
    {
        // Arrange & Act
        var extension = AtbtConstants.FileExtension;

        // Assert
        extension.Should().Be(".atbt");
    }
}
