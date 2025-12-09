using System;
using System.Linq;
using AdaskoTheBeAsT.TimeSeries.Serialization.Search;
using AwesomeAssertions;
using Xunit;

namespace AdaskoTheBeAsT.TimeSeries.Serialization.UnitTests.Search;

public class SearchOperationsTests
{
    [Fact]
    public void FindFirstDateGreaterOrEqual_WithEmptySpan_ShouldReturnZero()
    {
        // Arrange
        ReadOnlySpan<IndexEntry> entries = [];

        // Act
        var result = SearchOperations.FindFirstDateGreaterOrEqual(entries, 0);

        // Assert
        result.Should().Be(0);
    }

    [Fact]
    public void FindFirstDateGreaterOrEqual_WithSingleEntry_ShouldFindCorrectly()
    {
        // Arrange
        var entry = new IndexEntry(new DateTime(2025, 1, 15, 0, 0, 0, DateTimeKind.Utc), 0);
        ReadOnlySpan<IndexEntry> entries = [entry];
        var targetTicks = new DateTime(2025, 1, 10, 0, 0, 0, DateTimeKind.Utc).Ticks;

        // Act
        var result = SearchOperations.FindFirstDateGreaterOrEqual(entries, targetTicks);

        // Assert
        result.Should().Be(0);
    }

    [Fact]
    public void FindFirstDateGreaterOrEqual_WithTargetBeforeAll_ShouldReturnZero()
    {
        // Arrange
        var baseDate = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var entries = Enumerable.Range(0, 10)
            .Select(i => new IndexEntry(baseDate.AddDays(i), i * 24))
            .ToArray();
        var targetTicks = new DateTime(2024, 12, 1, 0, 0, 0, DateTimeKind.Utc).Ticks;

        // Act
        var result = SearchOperations.FindFirstDateGreaterOrEqual(entries, targetTicks);

        // Assert
        result.Should().Be(0);
    }

    [Fact]
    public void FindFirstDateGreaterOrEqual_WithTargetAfterAll_ShouldReturnLength()
    {
        // Arrange
        var baseDate = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var entries = Enumerable.Range(0, 10)
            .Select(i => new IndexEntry(baseDate.AddDays(i), i * 24))
            .ToArray();
        var targetTicks = new DateTime(2025, 12, 1, 0, 0, 0, DateTimeKind.Utc).Ticks;

        // Act
        var result = SearchOperations.FindFirstDateGreaterOrEqual(entries, targetTicks);

        // Assert
        result.Should().Be(10);
    }

    [Fact]
    public void FindFirstDateGreaterOrEqual_WithTargetInMiddle_ShouldFindCorrectIndex()
    {
        // Arrange
        var baseDate = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var entries = Enumerable.Range(0, 10)
            .Select(i => new IndexEntry(baseDate.AddDays(i), i * 24))
            .ToArray();
        var targetTicks = new DateTime(2025, 1, 6, 0, 0, 0, DateTimeKind.Utc).Ticks; // Day 5

        // Act
        var result = SearchOperations.FindFirstDateGreaterOrEqual(entries, targetTicks);

        // Assert
        result.Should().Be(5);
    }

    [Fact]
    public void FindFirstDateGreaterOrEqual_WithExactMatch_ShouldReturnMatchIndex()
    {
        // Arrange
        var baseDate = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var entries = Enumerable.Range(0, 10)
            .Select(i => new IndexEntry(baseDate.AddDays(i), i * 24))
            .ToArray();
        var targetTicks = entries[5].DateTicks;

        // Act
        var result = SearchOperations.FindFirstDateGreaterOrEqual(entries, targetTicks);

        // Assert
        result.Should().Be(5);
    }

    [Fact]
    public void BinarySearch_WithEmptySpan_ShouldReturnZero()
    {
        // Arrange
        ReadOnlySpan<IndexEntry> entries = [];

        // Act
        var result = SearchOperations.BinarySearch(entries, 0);

        // Assert
        result.Should().Be(0);
    }

    [Fact]
    public void BinarySearch_WithTargetInMiddle_ShouldFindCorrectIndex()
    {
        // Arrange
        var baseDate = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var entries = Enumerable.Range(0, 100)
            .Select(i => new IndexEntry(baseDate.AddDays(i), i * 24))
            .ToArray();
        var targetTicks = new DateTime(2025, 2, 15, 0, 0, 0, DateTimeKind.Utc).Ticks; // Day 45

        // Act
        var result = SearchOperations.BinarySearch(entries, targetTicks);

        // Assert
        result.Should().Be(45);
    }

    [Fact]
    public void BinarySearch_ShouldFindCorrectIndex()
    {
        // Arrange
        var baseDate = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var entries = Enumerable.Range(0, 100)
            .Select(i => new IndexEntry(baseDate.AddDays(i), i * 24))
            .ToArray();

        // Test some specific cases
        // Case 1: Search for exact date - should return that index
        var targetTicks = entries[50].DateTicks;
        var result = SearchOperations.BinarySearch(entries, targetTicks);
        result.Should().Be(50, "should find the exact index");

        // Case 2: Search for date between two entries - should return next index
        var midTicks = (entries[49].DateTicks + entries[50].DateTicks) / 2;
        result = SearchOperations.BinarySearch(entries, midTicks);
        result.Should().Be(50, "should find the next index when between entries");

        // Case 3: Search for date before first - should return 0
        result = SearchOperations.BinarySearch(entries, entries[0].DateTicks - 1);
        result.Should().Be(0, "should return 0 for date before first");

        // Case 4: Search for date after last - should return length
        result = SearchOperations.BinarySearch(entries, entries[99].DateTicks + 1);
        result.Should().Be(100, "should return length for date after last");
    }
}
