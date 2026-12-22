using System;
using System.Threading.Tasks;
using AwesomeAssertions;
using Xunit;

namespace AdaskoTheBeAsT.TimeSeries.Serialization.UnitTests.Wal;

public sealed class MemTableTests : IDisposable
{
    private static readonly DateTime BaseDate = new(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private readonly MemTable _memTable;

    public MemTableTests()
    {
        _memTable = new MemTable();
    }

    public void Dispose()
    {
        _memTable.Dispose();
    }

    [Fact]
    public void AddValue_ShouldStoreValue()
    {
        // Act
        _memTable.AddValue(0, BaseDate, 123.45m, sequenceNumber: 1);

        // Assert
        _memTable.TryGetLatestValue(0, out var value).Should().BeTrue();
        value.Should().Be(123.45m);
    }

    [Fact]
    public void AddValue_ShouldUpdateExistingValue()
    {
        // Arrange
        _memTable.AddValue(0, BaseDate, 100m, sequenceNumber: 1);

        // Act
        _memTable.AddValue(0, BaseDate.AddDays(1), 200m, sequenceNumber: 2);

        // Assert
        _memTable.TryGetLatestValue(0, out var value).Should().BeTrue();
        value.Should().Be(200m);
        _memTable.EntryCount.Should().Be(1);
    }

    [Fact]
    public void AddRevision_ShouldStoreRevision()
    {
        // Arrange
        var revision = new RevisionEntry(
            releaseDate: DateTime.UtcNow,
            revisionDate: DateTime.UtcNow,
            embargoDate: null,
            flags: RevisionKinds.None,
            value: 99.99m);

        // Act
        _memTable.AddRevision(0, in revision, sequenceNumber: 1);

        // Assert
        var revisions = _memTable.GetRevisions(0);
        revisions.Should().ContainSingle();
        revisions[0].Value.Should().Be(99.99m);
    }

    [Fact]
    public void GetRevisions_ShouldReturnNewestFirst()
    {
        // Arrange
        var now = DateTime.UtcNow;
        var rev1 = new RevisionEntry(now, now, embargoDate: null, RevisionKinds.None, 100m);
        var rev2 = new RevisionEntry(now, now.AddHours(1), embargoDate: null, RevisionKinds.None, 200m);
        var rev3 = new RevisionEntry(now, now.AddHours(2), embargoDate: null, RevisionKinds.None, 300m);

        _memTable.AddRevision(0, in rev1, sequenceNumber: 1);
        _memTable.AddRevision(0, in rev2, sequenceNumber: 2);
        _memTable.AddRevision(0, in rev3, sequenceNumber: 3);

        // Act
        var revisions = _memTable.GetRevisions(0);

        // Assert
        revisions.Should().HaveCount(3);
        revisions[0].Value.Should().Be(300m); // Newest first
        revisions[1].Value.Should().Be(200m);
        revisions[2].Value.Should().Be(100m);
    }

    [Fact]
    public void MarkDeleted_ShouldRemoveValue()
    {
        // Arrange
        _memTable.AddValue(0, BaseDate, 123.45m, sequenceNumber: 1);

        // Act
        _memTable.MarkDeleted(0, sequenceNumber: 2);

        // Assert
        _memTable.TryGetLatestValue(0, out _).Should().BeFalse();
        _memTable.IsDeleted(0).Should().BeTrue();
    }

    [Fact]
    public void AddValue_AfterDelete_ShouldRestoreValue()
    {
        // Arrange
        _memTable.AddValue(0, BaseDate, 100m, sequenceNumber: 1);
        _memTable.MarkDeleted(0, sequenceNumber: 2);

        // Act
        _memTable.AddValue(0, BaseDate.AddDays(1), 200m, sequenceNumber: 3);

        // Assert
        _memTable.TryGetLatestValue(0, out var value).Should().BeTrue();
        value.Should().Be(200m);
        _memTable.IsDeleted(0).Should().BeFalse();
    }

    [Fact]
    public void GetValueIndices_ShouldReturnSortedIndices()
    {
        // Arrange
        _memTable.AddValue(5, BaseDate.AddDays(5), 500m, 1);
        _memTable.AddValue(1, BaseDate.AddDays(1), 100m, 2);
        _memTable.AddValue(10, BaseDate.AddDays(10), 1000m, 3);
        _memTable.AddValue(3, BaseDate.AddDays(3), 300m, 4);

        // Act
        var indices = _memTable.GetValueIndices();

        // Assert
        indices.Should().Equal(1, 3, 5, 10);
    }

    [Fact]
    public void ShouldFlush_WhenMemoryExceeded_ShouldReturnTrue()
    {
        // Arrange
        for (var i = 0; i < 100; i++)
        {
            _memTable.AddValue(i, BaseDate.AddDays(i), i * 1.0m, i + 1);
        }

        // Act & Assert
        _memTable.ShouldFlush(thresholdBytes: 100, maxEntries: 1000).Should().BeTrue();
    }

    [Fact]
    public void ShouldFlush_WhenEntriesExceeded_ShouldReturnTrue()
    {
        // Arrange
        for (var i = 0; i < 100; i++)
        {
            _memTable.AddValue(i, BaseDate.AddDays(i), i * 1.0m, i + 1);
        }

        // Act & Assert
        _memTable.ShouldFlush(thresholdBytes: long.MaxValue, maxEntries: 50).Should().BeTrue();
    }

    [Fact]
    public void MaxSequenceNumber_ShouldTrackHighestSequence()
    {
        // Act
        _memTable.AddValue(0, BaseDate, 100m, sequenceNumber: 5);
        _memTable.AddValue(1, BaseDate.AddDays(1), 200m, sequenceNumber: 10);
        _memTable.AddValue(2, BaseDate.AddDays(2), 300m, sequenceNumber: 3);

        // Assert
        _memTable.MaxSequenceNumber.Should().Be(10);
    }

    [Fact]
    public void CreateSnapshot_ShouldReturnImmutableCopy()
    {
        // Arrange
        _memTable.AddValue(0, BaseDate, 100m, 1);
        _memTable.AddValue(1, BaseDate.AddDays(1), 200m, 2);

        var revision = new RevisionEntry(
            DateTime.UtcNow, DateTime.UtcNow, embargoDate: null, RevisionKinds.None, 99m);
        _memTable.AddRevision(0, in revision, 3);

        _memTable.MarkDeleted(5, 4);

        // Act
        var snapshot = _memTable.CreateSnapshot();

        // Modify original
        _memTable.AddValue(2, BaseDate.AddDays(2), 300m, 5);

        // Assert
        snapshot.Values.Should().HaveCount(2);
        snapshot.Values[0].Value.Should().Be(100m);
        snapshot.Values[1].Value.Should().Be(200m);
        snapshot.Revisions.Should().ContainSingle();
        snapshot.DeletedIndices.Should().Equal(5);
        snapshot.MaxSequenceNumber.Should().Be(4);
    }

    [Fact]
    public void Clear_ShouldRemoveAllEntries()
    {
        // Arrange
        _memTable.AddValue(0, BaseDate, 100m, 1);
        _memTable.AddValue(1, BaseDate.AddDays(1), 200m, 2);

        // Act
        _memTable.Clear();

        // Assert
        _memTable.EntryCount.Should().Be(0);
        _memTable.MemoryUsage.Should().Be(0);
        _memTable.GetValueIndices().Should().BeEmpty();
    }

    [Fact]
    public void ConcurrentAccess_ShouldBeThreadSafe()
    {
        // Arrange
        const int iterations = 1000;

        // Act
        Parallel.For(0, iterations, i => _memTable.AddValue(i, BaseDate.AddDays(i), i * 1.0m, i + 1));

        // Assert
        _memTable.EntryCount.Should().Be(iterations);
    }

    [Fact]
    public void TryGetLatestValueWithDate_ShouldReturnDateAndValue()
    {
        // Arrange
        var date = BaseDate.AddDays(5);
        _memTable.AddValue(0, date, 123.45m, sequenceNumber: 1);

        // Act
        var result = _memTable.TryGetLatestValueWithDate(0, out var returnedDate, out var value);

        // Assert
        result.Should().BeTrue();
        returnedDate.Should().Be(date);
        value.Should().Be(123.45m);
    }

    [Fact]
    public void TryGetLatestValueWithDate_ForDeletedIndex_ShouldReturnFalse()
    {
        // Arrange
        _memTable.AddValue(0, BaseDate, 100m, sequenceNumber: 1);
        _memTable.MarkDeleted(0, sequenceNumber: 2);

        // Act
        var result = _memTable.TryGetLatestValueWithDate(0, out var date, out var value);

        // Assert
        result.Should().BeFalse();
        date.Should().Be(default);
        value.Should().Be(default);
    }

    [Fact]
    public void TryGetLatestValueWithDate_ForNonExistentIndex_ShouldReturnFalse()
    {
        // Act
        var result = _memTable.TryGetLatestValueWithDate(999, out var date, out var value);

        // Assert
        result.Should().BeFalse();
        date.Should().Be(default);
        value.Should().Be(default);
    }

    [Fact]
    public void GetRevisions_ForNonExistentIndex_ShouldReturnEmpty()
    {
        // Act
        var revisions = _memTable.GetRevisions(999);

        // Assert
        revisions.Should().BeEmpty();
    }

    [Fact]
    public void TryGetLatestValue_ForNonExistentIndex_ShouldReturnFalse()
    {
        // Act
        var result = _memTable.TryGetLatestValue(999, out var value);

        // Assert
        result.Should().BeFalse();
        value.Should().Be(default);
    }
}
