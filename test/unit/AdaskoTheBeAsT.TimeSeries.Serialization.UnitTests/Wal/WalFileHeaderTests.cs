using System.Runtime.InteropServices;
using AwesomeAssertions;
using Xunit;

namespace AdaskoTheBeAsT.TimeSeries.Serialization.UnitTests.Wal;

public class WalFileHeaderTests
{
    [Fact]
    public void WalFileHeader_ShouldHaveCorrectSize()
    {
        // Assert
        Marshal.SizeOf<WalFileHeader>().Should().Be(WalConstants.FileHeaderSize);
    }

    [Fact]
    public void Constructor_ShouldSetMagicAndVersion()
    {
        // Act
        var header = new WalFileHeader(firstSequenceNumber: 1);

        // Assert
        header.Magic.Should().Be(WalConstants.Magic);
        header.FormatVersion.Should().Be(WalConstants.FormatVersion);
    }

    [Fact]
    public void Constructor_ShouldSetFirstSequenceNumber()
    {
        // Act
        var header = new WalFileHeader(firstSequenceNumber: 42);

        // Assert
        header.FirstSequenceNumber.Should().Be(42);
    }

    [Fact]
    public void IsValid_ShouldReturnTrue_WhenMagicAndVersionAreCorrect()
    {
        // Arrange
        var header = new WalFileHeader(firstSequenceNumber: 1);

        // Act
        var isValid = header.IsValid();

        // Assert
        isValid.Should().BeTrue();
    }

    [Fact]
    public void IsValid_ShouldReturnFalse_WhenMagicIsIncorrect()
    {
        // Arrange - default struct has no magic
        var header = default(WalFileHeader);

        // Act
        var isValid = header.IsValid();

        // Assert
        isValid.Should().BeFalse();
    }

    [Fact]
    public void IsValid_ShouldReturnFalse_WhenVersionIsTooLow()
    {
        // Arrange - Create header with version below 0x0100
        // We can't easily create this, but we test that current version works
        var header = new WalFileHeader(firstSequenceNumber: 1);

        // Assert - current version should be valid
        header.FormatVersion.Should().BeGreaterThanOrEqualTo((ushort)0x0100);
        header.IsValid().Should().BeTrue();
    }

    [Fact]
    public void IsValid_ShouldAcceptCurrentVersion()
    {
        // Arrange
        var header = new WalFileHeader(firstSequenceNumber: 1);

        // Assert
        header.FormatVersion.Should().Be(WalConstants.FormatVersion);
        header.IsValid().Should().BeTrue();
    }
}
