using System;
using System.Runtime.InteropServices;
using AwesomeAssertions;
using Xunit;

namespace AdaskoTheBeAsT.TimeSeries.Serialization.UnitTests;

public class AtbtFooterTests
{
    [Fact]
    public void Footer_ShouldBeBlittableWith32ByteSize()
    {
        // Arrange & Act
        var size = Marshal.SizeOf<AtbtFooter>();

        // Assert
        size.Should().Be(AtbtConstants.FooterSize);
    }

    [Fact]
    public void Constructor_ShouldSetObservationCount()
    {
        // Arrange
        const long expectedCount = 1000;

        // Act
        var footer = new AtbtFooter(
            observationCount: expectedCount,
            dataChecksum: 0,
            headerChecksum: 0);

        // Assert
        footer.ObservationCount.Should().Be(expectedCount);
    }

    [Fact]
    public void Constructor_ShouldSetDataChecksum()
    {
        // Arrange
        const ulong expectedChecksum = 0xDEADBEEFCAFEBABE;

        // Act
        var footer = new AtbtFooter(
            observationCount: 0,
            dataChecksum: expectedChecksum,
            headerChecksum: 0);

        // Assert
        footer.DataChecksum.Should().Be(expectedChecksum);
    }

    [Fact]
    public void Constructor_ShouldSetHeaderChecksum()
    {
        // Arrange
        const uint expectedChecksum = 0xDEADBEEF;

        // Act
        var footer = new AtbtFooter(
            observationCount: 0,
            dataChecksum: 0,
            headerChecksum: expectedChecksum);

        // Assert
        footer.HeaderChecksum.Should().Be(expectedChecksum);
    }

    [Fact]
    public void Constructor_ShouldSetMagicReversed()
    {
        // Arrange & Act
        var footer = new AtbtFooter(
            observationCount: 0,
            dataChecksum: 0,
            headerChecksum: 0);

        // Assert
        footer.MagicReversed.Should().Be(AtbtConstants.MagicReversed);
    }

    [Fact]
    public void Constructor_ShouldSetLastModifiedTimestamp()
    {
        // Arrange
        var before = DateTime.UtcNow;

        // Act
        var footer = new AtbtFooter(
            observationCount: 0,
            dataChecksum: 0,
            headerChecksum: 0);

        var after = DateTime.UtcNow;

        // Assert
        footer.LastModified.Should().BeOnOrAfter(before);
        footer.LastModified.Should().BeOnOrBefore(after);
    }

    [Fact]
    public void IsValid_ShouldReturnTrue_WhenMagicReversedIsCorrect()
    {
        // Arrange
        var footer = new AtbtFooter(
            observationCount: 0,
            dataChecksum: 0,
            headerChecksum: 0);

        // Act
        var isValid = footer.IsValid();

        // Assert
        isValid.Should().BeTrue();
    }

    [Fact]
    public void IsValid_ShouldReturnFalse_WhenMagicReversedIsIncorrect()
    {
        // Arrange - Create a default struct with no magic
        var footer = default(AtbtFooter);

        // Act
        var isValid = footer.IsValid();

        // Assert
        isValid.Should().BeFalse();
    }

    [Fact]
    public void LastModified_ShouldReturnUtcDateTime()
    {
        // Arrange
        var footer = new AtbtFooter(
            observationCount: 0,
            dataChecksum: 0,
            headerChecksum: 0);

        // Act
        var lastModified = footer.LastModified;

        // Assert
        lastModified.Kind.Should().Be(DateTimeKind.Utc);
    }
}
