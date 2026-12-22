using System;
using System.Runtime.InteropServices;
using AwesomeAssertions;
using Xunit;

namespace AdaskoTheBeAsT.TimeSeries.Serialization.UnitTests;

public class AtbtHeaderTests
{
    [Fact]
    public void Header_ShouldBeBlittableWith64ByteSize()
    {
        // Arrange & Act
        var size = Marshal.SizeOf<AtbtHeader>();

        // Assert
        size.Should().Be(AtbtConstants.HeaderSize);
    }

    [Fact]
    public void Constructor_ShouldSetMagicAndVersion()
    {
        // Arrange & Act
        var header = new AtbtHeader(
            flags: AtbtFeatures.HasIndex,
            metadataOffset: 64,
            indexOffset: 128,
            valuesOffset: 256,
            footerOffset: 1024,
            metadataLength: 64);

        // Assert
        header.Magic.Should().Be(AtbtConstants.Magic);
        header.FormatVersion.Should().Be(AtbtConstants.FormatVersion);
    }

    [Fact]
    public void Constructor_ShouldSetFlags()
    {
        // Arrange
        const AtbtFeatures expectedFlags = AtbtFeatures.HasIndex | AtbtFeatures.IsSorted;

        // Act
        var header = new AtbtHeader(
            flags: expectedFlags,
            metadataOffset: 64,
            indexOffset: 128,
            valuesOffset: 256,
            footerOffset: 1024,
            metadataLength: 64);

        // Assert
        header.Flags.Should().Be(expectedFlags);
    }

    [Fact]
    public void Constructor_ShouldSetOffsets()
    {
        // Arrange
        const long metadataOffset = 64;
        const long indexOffset = 128;
        const long valuesOffset = 256;
        const long footerOffset = 1024;
        const int metadataLength = 64;

        // Act
        var header = new AtbtHeader(
            flags: AtbtFeatures.None,
            metadataOffset: metadataOffset,
            indexOffset: indexOffset,
            valuesOffset: valuesOffset,
            footerOffset: footerOffset,
            metadataLength: metadataLength);

        // Assert
        header.MetadataOffset.Should().Be(metadataOffset);
        header.IndexOffset.Should().Be(indexOffset);
        header.ValuesOffset.Should().Be(valuesOffset);
        header.FooterOffset.Should().Be(footerOffset);
        header.MetadataLength.Should().Be(metadataLength);
    }

    [Fact]
    public void Constructor_ShouldSetDefaultEntrySizes()
    {
        // Arrange & Act
        var header = new AtbtHeader(
            flags: AtbtFeatures.None,
            metadataOffset: 64,
            indexOffset: 128,
            valuesOffset: 256,
            footerOffset: 1024,
            metadataLength: 64);

        // Assert
        header.IndexEntrySize.Should().Be(AtbtConstants.IndexEntrySize);
        header.ValueEntrySize.Should().Be(AtbtConstants.ValueEntrySize);
    }

    [Fact]
    public void Constructor_ShouldSetCustomEntrySizes()
    {
        // Arrange
        const int customIndexSize = 16;
        const int customValueSize = 32;

        // Act
        var header = new AtbtHeader(
            flags: AtbtFeatures.None,
            metadataOffset: 64,
            indexOffset: 128,
            valuesOffset: 256,
            footerOffset: 1024,
            metadataLength: 64,
            indexEntrySize: customIndexSize,
            valueEntrySize: customValueSize);

        // Assert
        header.IndexEntrySize.Should().Be(customIndexSize);
        header.ValueEntrySize.Should().Be(customValueSize);
    }

    [Fact]
    public void Constructor_ShouldSetCreatedTimestamp()
    {
        // Arrange
        var before = DateTime.UtcNow.Ticks;

        // Act
        var header = new AtbtHeader(
            flags: AtbtFeatures.None,
            metadataOffset: 64,
            indexOffset: 128,
            valuesOffset: 256,
            footerOffset: 1024,
            metadataLength: 64);

        var after = DateTime.UtcNow.Ticks;

        // Assert
        header.CreatedTimestamp.Should().BeGreaterThanOrEqualTo(before);
        header.CreatedTimestamp.Should().BeLessThanOrEqualTo(after);
    }

    [Fact]
    public void IsValid_ShouldReturnTrue_WhenMagicAndVersionAreCorrect()
    {
        // Arrange
        var header = new AtbtHeader(
            flags: AtbtFeatures.None,
            metadataOffset: 64,
            indexOffset: 128,
            valuesOffset: 256,
            footerOffset: 1024,
            metadataLength: 64);

        // Act
        var isValid = header.IsValid();

        // Assert
        isValid.Should().BeTrue();
    }

    [Fact]
    public void IsValid_ShouldReturnFalse_WhenMagicIsIncorrect()
    {
        // Arrange - Create a default struct with no magic
        var header = default(AtbtHeader);

        // Act
        var isValid = header.IsValid();

        // Assert
        isValid.Should().BeFalse();
    }

    [Fact]
    public void IsValid_ShouldAcceptCurrentVersion()
    {
        // Arrange
        var header = new AtbtHeader(
            flags: AtbtFeatures.None,
            metadataOffset: 64,
            indexOffset: 128,
            valuesOffset: 256,
            footerOffset: 1024,
            metadataLength: 64);

        // Assert
        header.FormatVersion.Should().Be(AtbtConstants.FormatVersion);
        header.IsValid().Should().BeTrue();
    }

    [Fact]
    public void IsValid_ShouldRejectVersionBelowMinimum()
    {
        // Arrange - default struct has version 0
        var header = default(AtbtHeader);

        // Assert - version 0 should be rejected
        header.FormatVersion.Should().Be(0);
        header.IsValid().Should().BeFalse();
    }

    [Fact]
    public void Constructor_ShouldSetRevisionsOffset()
    {
        // Arrange
        const int revisionsOffset = 2048;

        // Act
        var header = new AtbtHeader(
            flags: AtbtFeatures.HasRevisions,
            metadataOffset: 64,
            indexOffset: 128,
            valuesOffset: 256,
            footerOffset: 1024,
            metadataLength: 64,
            revisionsOffset: revisionsOffset);

        // Assert
        header.RevisionsOffset.Should().Be(revisionsOffset);
    }

    [Fact]
    public void Constructor_ShouldDefaultRevisionsOffsetToZero()
    {
        // Act
        var header = new AtbtHeader(
            flags: AtbtFeatures.None,
            metadataOffset: 64,
            indexOffset: 128,
            valuesOffset: 256,
            footerOffset: 1024,
            metadataLength: 64);

        // Assert
        header.RevisionsOffset.Should().Be(0);
    }
}
