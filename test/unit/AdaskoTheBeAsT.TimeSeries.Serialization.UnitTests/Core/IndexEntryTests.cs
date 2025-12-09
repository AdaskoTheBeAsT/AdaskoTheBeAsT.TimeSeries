using System;
using System.Runtime.InteropServices;
using AwesomeAssertions;
using Xunit;

namespace AdaskoTheBeAsT.TimeSeries.Serialization.UnitTests;

public class IndexEntryTests
{
    [Fact]
    public void IndexEntry_ShouldBeBlittableWith12ByteSize()
    {
        // Arrange & Act
        var size = Marshal.SizeOf<IndexEntry>();

        // Assert
        size.Should().Be(AtbtConstants.IndexEntrySize);
    }

    [Fact]
    public void Constructor_WithDateTime_ShouldSetDateTicks()
    {
        // Arrange
        var expectedDate = new DateTime(2025, 1, 15, 10, 30, 0, DateTimeKind.Utc);
        const int expectedOffset = 1234;

        // Act
        var entry = new IndexEntry(expectedDate, expectedOffset);

        // Assert
        entry.DateTicks.Should().Be(expectedDate.Ticks);
        entry.ValueOffset.Should().Be(expectedOffset);
    }

    [Fact]
    public void Constructor_WithTicks_ShouldSetDateTicks()
    {
        // Arrange
        var expectedDate = new DateTime(2025, 1, 15, 10, 30, 0, DateTimeKind.Utc);
        const int expectedOffset = 1234;

        // Act
        var entry = new IndexEntry(expectedDate.Ticks, expectedOffset);

        // Assert
        entry.DateTicks.Should().Be(expectedDate.Ticks);
        entry.ValueOffset.Should().Be(expectedOffset);
    }

    [Fact]
    public void Date_Property_ShouldReturnUtcDateTime()
    {
        // Arrange
        var expectedDate = new DateTime(2025, 1, 15, 10, 30, 0, DateTimeKind.Utc);
        var entry = new IndexEntry(expectedDate, 0);

        // Act
        var date = entry.Date;

        // Assert
        date.Should().Be(expectedDate);
        date.Kind.Should().Be(DateTimeKind.Utc);
    }

    [Fact]
    public void Equals_ShouldReturnTrue_WhenEntriesAreEqual()
    {
        // Arrange
        var date = new DateTime(2025, 1, 15, 0, 0, 0, DateTimeKind.Utc);
        var entry1 = new IndexEntry(date, 100);
        var entry2 = new IndexEntry(date, 100);

        // Act & Assert
        entry1.Equals(entry2).Should().BeTrue();
        (entry1 == entry2).Should().BeTrue();
        (entry1 != entry2).Should().BeFalse();
    }

    [Fact]
    public void Equals_ShouldReturnFalse_WhenDatesAreDifferent()
    {
        // Arrange
        var entry1 = new IndexEntry(new DateTime(2025, 1, 15, 0, 0, 0, DateTimeKind.Utc), 100);
        var entry2 = new IndexEntry(new DateTime(2025, 1, 16, 0, 0, 0, DateTimeKind.Utc), 100);

        // Act & Assert
        entry1.Equals(entry2).Should().BeFalse();
        (entry1 == entry2).Should().BeFalse();
        (entry1 != entry2).Should().BeTrue();
    }

    [Fact]
    public void Equals_ShouldReturnFalse_WhenOffsetsAreDifferent()
    {
        // Arrange
        var date = new DateTime(2025, 1, 15, 0, 0, 0, DateTimeKind.Utc);
        var entry1 = new IndexEntry(date, 100);
        var entry2 = new IndexEntry(date, 200);

        // Act & Assert
        entry1.Equals(entry2).Should().BeFalse();
    }

    [Fact]
    public void CompareTo_ShouldCompareByDateTicks()
    {
        // Arrange
        var entry1 = new IndexEntry(new DateTime(2025, 1, 15, 0, 0, 0, DateTimeKind.Utc), 0);
        var entry2 = new IndexEntry(new DateTime(2025, 1, 16, 0, 0, 0, DateTimeKind.Utc), 0);
        var entry3 = new IndexEntry(new DateTime(2025, 1, 15, 0, 0, 0, DateTimeKind.Utc), 0);

        // Act & Assert
        entry1.CompareTo(entry2).Should().BeLessThan(0);
        entry2.CompareTo(entry1).Should().BeGreaterThan(0);
        entry1.CompareTo(entry3).Should().Be(0);
    }

    [Fact]
    public void ComparisonOperators_ShouldWorkCorrectly()
    {
        // Arrange
        var entry1 = new IndexEntry(new DateTime(2025, 1, 15, 0, 0, 0, DateTimeKind.Utc), 0);
        var entry2 = new IndexEntry(new DateTime(2025, 1, 16, 0, 0, 0, DateTimeKind.Utc), 0);

        // Act & Assert
        (entry1 < entry2).Should().BeTrue();
        (entry1 <= entry2).Should().BeTrue();
        (entry2 > entry1).Should().BeTrue();
        (entry2 >= entry1).Should().BeTrue();
    }

    [Fact]
    public void GetHashCode_ShouldBeDeterministic()
    {
        // Arrange
        var date = new DateTime(2025, 1, 15, 0, 0, 0, DateTimeKind.Utc);
        var entry1 = new IndexEntry(date, 100);
        var entry2 = new IndexEntry(date, 100);

        // Act
        var hash1 = entry1.GetHashCode();
        var hash2 = entry2.GetHashCode();

        // Assert
        hash1.Should().Be(hash2);
    }

    [Fact]
    public void ToString_ShouldReturnFormattedString()
    {
        // Arrange
        var date = new DateTime(2025, 1, 15, 10, 30, 0, DateTimeKind.Utc);
        var entry = new IndexEntry(date, 1234);

        // Act
        var result = entry.ToString();

        // Assert
        result.Should().Contain("IndexEntry");
        result.Should().Contain("2025-01-15");
        result.Should().Contain("1234");
    }
}
