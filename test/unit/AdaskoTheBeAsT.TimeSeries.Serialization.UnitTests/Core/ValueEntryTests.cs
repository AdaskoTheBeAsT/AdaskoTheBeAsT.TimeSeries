using System;
using System.Runtime.InteropServices;
using AwesomeAssertions;
using Xunit;

namespace AdaskoTheBeAsT.TimeSeries.Serialization.UnitTests;

public class ValueEntryTests
{
    [Fact]
    public void ValueEntry_ShouldBeBlittableWith24ByteSize()
    {
        // Arrange & Act
        var size = Marshal.SizeOf<ValueEntry>();

        // Assert
        size.Should().Be(AtbtConstants.ValueEntrySize);
    }

    [Fact]
    public void Constructor_WithDateTime_ShouldSetProperties()
    {
        // Arrange
        var expectedDate = new DateTime(2025, 1, 15, 10, 30, 0, DateTimeKind.Utc);
        const decimal expectedValue = 123.456m;

        // Act
        var entry = new ValueEntry(expectedDate, expectedValue);

        // Assert
        entry.DateTicks.Should().Be(expectedDate.Ticks);
        entry.Value.Should().Be(expectedValue);
    }

    [Fact]
    public void Constructor_WithTicks_ShouldSetProperties()
    {
        // Arrange
        var expectedDate = new DateTime(2025, 1, 15, 10, 30, 0, DateTimeKind.Utc);
        const decimal expectedValue = 123.456m;

        // Act
        var entry = new ValueEntry(expectedDate.Ticks, expectedValue);

        // Assert
        entry.DateTicks.Should().Be(expectedDate.Ticks);
        entry.Value.Should().Be(expectedValue);
    }

    [Fact]
    public void Date_Property_ShouldReturnUtcDateTime()
    {
        // Arrange
        var expectedDate = new DateTime(2025, 1, 15, 10, 30, 0, DateTimeKind.Utc);
        var entry = new ValueEntry(expectedDate, 0m);

        // Act
        var date = entry.Date;

        // Assert
        date.Should().Be(expectedDate);
        date.Kind.Should().Be(DateTimeKind.Utc);
    }

    [Fact]
    public void Value_ShouldPreservePrecision()
    {
        // Arrange
        const decimal expectedValue = 123456789.123456789012345678m;
        var entry = new ValueEntry(DateTime.UtcNow, expectedValue);

        // Act
        var value = entry.Value;

        // Assert
        value.Should().Be(expectedValue);
    }

#pragma warning disable MA0244
    [Theory]
    [InlineData(0)]
    [InlineData(-123.456)]
    [InlineData(123.456)]
    public void Value_ShouldHandleVariousDecimalValues(decimal expectedValue)
    {
        // Arrange
        var entry = new ValueEntry(DateTime.UtcNow, expectedValue);

        // Act
        var value = entry.Value;

        // Assert
        value.Should().Be(expectedValue);
    }
#pragma warning restore MA0244

    [Fact]
    public void Equals_ShouldReturnTrue_WhenEntriesAreEqual()
    {
        // Arrange
        var date = new DateTime(2025, 1, 15, 0, 0, 0, DateTimeKind.Utc);
        const decimal value = 123.456m;
        var entry1 = new ValueEntry(date, value);
        var entry2 = new ValueEntry(date, value);

        // Act & Assert
        entry1.Equals(entry2).Should().BeTrue();
        (entry1 == entry2).Should().BeTrue();
        (entry1 != entry2).Should().BeFalse();
    }

    [Fact]
    public void Equals_ShouldReturnFalse_WhenDatesAreDifferent()
    {
        // Arrange
        const decimal value = 123.456m;
        var entry1 = new ValueEntry(new DateTime(2025, 1, 15, 0, 0, 0, DateTimeKind.Utc), value);
        var entry2 = new ValueEntry(new DateTime(2025, 1, 16, 0, 0, 0, DateTimeKind.Utc), value);

        // Act & Assert
        entry1.Equals(entry2).Should().BeFalse();
    }

    [Fact]
    public void Equals_ShouldReturnFalse_WhenValuesAreDifferent()
    {
        // Arrange
        var date = new DateTime(2025, 1, 15, 0, 0, 0, DateTimeKind.Utc);
        var entry1 = new ValueEntry(date, 123.456m);
        var entry2 = new ValueEntry(date, 789.012m);

        // Act & Assert
        entry1.Equals(entry2).Should().BeFalse();
    }

    [Fact]
    public void CompareTo_ShouldCompareByDateTicks()
    {
        // Arrange
        var entry1 = new ValueEntry(new DateTime(2025, 1, 15, 0, 0, 0, DateTimeKind.Utc), 100m);
        var entry2 = new ValueEntry(new DateTime(2025, 1, 16, 0, 0, 0, DateTimeKind.Utc), 50m);
        var entry3 = new ValueEntry(new DateTime(2025, 1, 15, 0, 0, 0, DateTimeKind.Utc), 200m);

        // Act & Assert
        entry1.CompareTo(entry2).Should().BeLessThan(0);
        entry2.CompareTo(entry1).Should().BeGreaterThan(0);
        entry1.CompareTo(entry3).Should().Be(0); // Same date, different value
    }

    [Fact]
    public void ComparisonOperators_ShouldWorkCorrectly()
    {
        // Arrange
        var entry1 = new ValueEntry(new DateTime(2025, 1, 15, 0, 0, 0, DateTimeKind.Utc), 100m);
        var entry2 = new ValueEntry(new DateTime(2025, 1, 16, 0, 0, 0, DateTimeKind.Utc), 50m);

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
        const decimal value = 123.456m;
        var entry1 = new ValueEntry(date, value);
        var entry2 = new ValueEntry(date, value);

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
        const decimal value = 123.456m;
        var entry = new ValueEntry(date, value);

        // Act
        var result = entry.ToString();

        // Assert
        result.Should().Contain("ValueEntry");
        result.Should().Contain("2025-01-15");

        // Check for the value without decimal separator since it's locale-dependent
        result.Should().Match("*123*456*");
    }
}
