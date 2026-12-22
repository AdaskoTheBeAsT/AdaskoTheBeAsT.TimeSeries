using System;
using AwesomeAssertions;
using Xunit;

namespace AdaskoTheBeAsT.TimeSeries.Serialization.UnitTests;

public class RevisionEntryTests
{
    [Fact]
    public void Constructor_ShouldSetAllProperties()
    {
        // Arrange
        var releaseDate = new DateTime(2025, 1, 15, 10, 0, 0, DateTimeKind.Utc);
        var revisionDate = new DateTime(2025, 1, 16, 12, 0, 0, DateTimeKind.Utc);
        DateTime? embargoDate = new DateTime(2025, 2, 1, 0, 0, 0, DateTimeKind.Utc);
        const RevisionKinds flags = RevisionKinds.EmbargoDateSet;
        const decimal value = 123.456m;

        // Act
        var entry = new RevisionEntry(releaseDate, revisionDate, embargoDate, flags, value);

        // Assert
        entry.ReleaseDate.Should().Be(releaseDate);
        entry.RevisionDate.Should().Be(revisionDate);
        entry.EmbargoDate.Should().Be(embargoDate);
        entry.Flags.Should().Be(flags);
        entry.Value.Should().Be(value);
    }

    [Fact]
    public void Constructor_WithNullEmbargoDate_ShouldSetHasEmbargoDateToZero()
    {
        // Arrange & Act
        var entry = new RevisionEntry(
            DateTime.UtcNow,
            DateTime.UtcNow,
            embargoDate: null,
            RevisionKinds.None,
            100m);

        // Assert
        entry.HasEmbargoDate.Should().Be(0);
        entry.EmbargoDate.Should().BeNull();
    }

    [Fact]
    public void Constructor_WithEmbargoDate_ShouldSetHasEmbargoDateToOne()
    {
        // Arrange & Act
        var entry = new RevisionEntry(
            DateTime.UtcNow,
            DateTime.UtcNow,
            embargoDate: DateTime.UtcNow.AddMonths(1),
            RevisionKinds.EmbargoDateSet,
            100m);

        // Assert
        entry.HasEmbargoDate.Should().Be(1);
        entry.EmbargoDate.Should().NotBeNull();
    }

    [Fact]
    public void IsDeleted_ShouldReturnTrue_WhenReleaseDeletedFlagSet()
    {
        // Arrange
        var entry = new RevisionEntry(
            DateTime.UtcNow,
            DateTime.UtcNow,
            embargoDate: null,
            RevisionKinds.ReleaseDeleted,
            100m);

        // Act & Assert
        entry.IsDeleted.Should().BeTrue();
    }

    [Fact]
    public void IsDeleted_ShouldReturnFalse_WhenReleaseDeletedFlagNotSet()
    {
        // Arrange
        var entry = new RevisionEntry(
            DateTime.UtcNow,
            DateTime.UtcNow,
            embargoDate: null,
            RevisionKinds.None,
            100m);

        // Act & Assert
        entry.IsDeleted.Should().BeFalse();
    }

    [Fact]
    public void IsEmbargoed_ShouldReturnTrue_WhenEmbargoDateIsInFuture()
    {
        // Arrange
        var futureDate = DateTime.UtcNow.AddMonths(1);
        var entry = new RevisionEntry(
            DateTime.UtcNow,
            DateTime.UtcNow,
            embargoDate: futureDate,
            RevisionKinds.EmbargoDateSet,
            100m);

        // Act & Assert
        entry.IsEmbargoed.Should().BeTrue();
    }

    [Fact]
    public void IsEmbargoed_ShouldReturnFalse_WhenEmbargoDateIsInPast()
    {
        // Arrange
        var pastDate = DateTime.UtcNow.AddMonths(-1);
        var entry = new RevisionEntry(
            DateTime.UtcNow,
            DateTime.UtcNow,
            embargoDate: pastDate,
            RevisionKinds.EmbargoDateSet,
            100m);

        // Act & Assert
        entry.IsEmbargoed.Should().BeFalse();
    }

    [Fact]
    public void IsEmbargoed_ShouldReturnFalse_WhenEmbargoDateFlagNotSet()
    {
        // Arrange
        var futureDate = DateTime.UtcNow.AddMonths(1);
        var entry = new RevisionEntry(
            DateTime.UtcNow,
            DateTime.UtcNow,
            embargoDate: futureDate,
            RevisionKinds.None, // Flag not set
            100m);

        // Act & Assert
        entry.IsEmbargoed.Should().BeFalse();
    }

    [Fact]
    public void Equals_ShouldReturnTrue_WhenEntriesAreEqual()
    {
        // Arrange
        var releaseDate = new DateTime(2025, 1, 15, 0, 0, 0, DateTimeKind.Utc);
        var revisionDate = new DateTime(2025, 1, 16, 0, 0, 0, DateTimeKind.Utc);
        DateTime? embargoDate = new DateTime(2025, 2, 1, 0, 0, 0, DateTimeKind.Utc);
        const RevisionKinds flags = RevisionKinds.EmbargoDateSet;
        const decimal value = 123.456m;

        var entry1 = new RevisionEntry(releaseDate, revisionDate, embargoDate, flags, value);
        var entry2 = new RevisionEntry(releaseDate, revisionDate, embargoDate, flags, value);

        // Act & Assert
        entry1.Equals(entry2).Should().BeTrue();
        (entry1 == entry2).Should().BeTrue();
        (entry1 != entry2).Should().BeFalse();
    }

    [Fact]
    public void Equals_ShouldReturnFalse_WhenValuesAreDifferent()
    {
        // Arrange
        var releaseDate = new DateTime(2025, 1, 15, 0, 0, 0, DateTimeKind.Utc);
        var revisionDate = new DateTime(2025, 1, 16, 0, 0, 0, DateTimeKind.Utc);

        var entry1 = new RevisionEntry(releaseDate, revisionDate, embargoDate: null, RevisionKinds.None, 100m);
        var entry2 = new RevisionEntry(releaseDate, revisionDate, embargoDate: null, RevisionKinds.None, 200m);

        // Act & Assert
        entry1.Equals(entry2).Should().BeFalse();
    }

    [Fact]
    public void GetHashCode_ShouldBeDeterministic()
    {
        // Arrange
        var releaseDate = new DateTime(2025, 1, 15, 0, 0, 0, DateTimeKind.Utc);
        var revisionDate = new DateTime(2025, 1, 16, 0, 0, 0, DateTimeKind.Utc);
        const decimal value = 123.456m;

        var entry1 = new RevisionEntry(releaseDate, revisionDate, embargoDate: null, RevisionKinds.None, value);
        var entry2 = new RevisionEntry(releaseDate, revisionDate, embargoDate: null, RevisionKinds.None, value);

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
        var releaseDate = new DateTime(2025, 1, 15, 10, 30, 0, DateTimeKind.Utc);
        var revisionDate = new DateTime(2025, 1, 16, 12, 0, 0, DateTimeKind.Utc);
        const decimal value = 123.456m;

        var entry = new RevisionEntry(releaseDate, revisionDate, embargoDate: null, RevisionKinds.None, value);

        // Act
        var result = entry.ToString();

        // Assert
        result.Should().Contain("RevisionEntry");
        result.Should().Contain("2025-01-15");

        // Check for the value without decimal separator since it's locale-dependent
        result.Should().Match("*123*456*");
    }

    [Fact]
    public void EqualsIgnoringRevisionDate_ShouldReturnTrue_WhenOnlyRevisionDateDiffers()
    {
        // Arrange
        var releaseDate = new DateTime(2025, 1, 15, 0, 0, 0, DateTimeKind.Utc);
        var revisionDate1 = new DateTime(2025, 1, 16, 10, 0, 0, DateTimeKind.Utc);
        var revisionDate2 = new DateTime(2025, 1, 16, 14, 0, 0, DateTimeKind.Utc);
        DateTime? embargoDate = new DateTime(2025, 2, 1, 0, 0, 0, DateTimeKind.Utc);
        const RevisionKinds flags = RevisionKinds.EmbargoDateSet;
        const decimal value = 123.456m;

        var entry1 = new RevisionEntry(releaseDate, revisionDate1, embargoDate, flags, value);
        var entry2 = new RevisionEntry(releaseDate, revisionDate2, embargoDate, flags, value);

        // Act & Assert
        entry1.EqualsIgnoringRevisionDate(entry2).Should().BeTrue();
    }

    [Fact]
    public void EqualsIgnoringRevisionDate_ShouldReturnFalse_WhenValuesDiffer()
    {
        // Arrange
        var releaseDate = new DateTime(2025, 1, 15, 0, 0, 0, DateTimeKind.Utc);
        var revisionDate = new DateTime(2025, 1, 16, 10, 0, 0, DateTimeKind.Utc);

        var entry1 = new RevisionEntry(releaseDate, revisionDate, embargoDate: null, RevisionKinds.None, 100m);
        var entry2 = new RevisionEntry(releaseDate, revisionDate, embargoDate: null, RevisionKinds.None, 200m);

        // Act & Assert
        entry1.EqualsIgnoringRevisionDate(entry2).Should().BeFalse();
    }

    [Fact]
    public void EqualsIgnoringRevisionDate_ShouldReturnFalse_WhenReleaseDatesDiffer()
    {
        // Arrange
        var releaseDate1 = new DateTime(2025, 1, 15, 0, 0, 0, DateTimeKind.Utc);
        var releaseDate2 = new DateTime(2025, 1, 16, 0, 0, 0, DateTimeKind.Utc);
        var revisionDate = new DateTime(2025, 1, 17, 10, 0, 0, DateTimeKind.Utc);

        var entry1 = new RevisionEntry(releaseDate1, revisionDate, embargoDate: null, RevisionKinds.None, 100m);
        var entry2 = new RevisionEntry(releaseDate2, revisionDate, embargoDate: null, RevisionKinds.None, 100m);

        // Act & Assert
        entry1.EqualsIgnoringRevisionDate(entry2).Should().BeFalse();
    }

    [Fact]
    public void EqualsIgnoringRevisionDate_ShouldReturnFalse_WhenFlagsDiffer()
    {
        // Arrange
        var releaseDate = new DateTime(2025, 1, 15, 0, 0, 0, DateTimeKind.Utc);
        var revisionDate = new DateTime(2025, 1, 16, 10, 0, 0, DateTimeKind.Utc);

        var entry1 = new RevisionEntry(releaseDate, revisionDate, embargoDate: null, RevisionKinds.None, 100m);
        var entry2 = new RevisionEntry(releaseDate, revisionDate, embargoDate: null, RevisionKinds.ReleaseDeleted, 100m);

        // Act & Assert
        entry1.EqualsIgnoringRevisionDate(entry2).Should().BeFalse();
    }
}
