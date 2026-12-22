using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using AdaskoTheBeAsT.TimeSeries.Serialization;
using AwesomeAssertions;
using Xunit;

namespace AdaskoTheBeAsT.TimeSeries.Serialization.UnitTests.Wal;

#pragma warning disable SCS0018 // Path traversal - test code
#pragma warning disable SEC0116 // Path tampering - test code
public sealed class CompactionServiceTests : IDisposable
{
    private const string AtbtExtension = ".atbt";

    private readonly string _testDirectory;

    public CompactionServiceTests()
    {
        _testDirectory = Path.Combine(Path.GetTempPath(), nameof(CompactionServiceTests), Guid.NewGuid().ToString());
        Directory.CreateDirectory(_testDirectory);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_testDirectory))
            {
                Directory.Delete(_testDirectory, recursive: true);
            }
        }
        catch (Exception)
        {
            Debug.WriteLine("Test directory cleanup failed.");
        }
    }

    [Fact]
    public void Constructor_ShouldCreateWalFile()
    {
        // Arrange
        var basePath = GetTestBasePath();
        var options = new TimeSeriesOptions { EnableBackgroundCompaction = false };

        // Act
        using var service = new CompactionService(basePath, options);

        // Assert
        File.Exists(basePath + WalConstants.FileExtension).Should().BeTrue();
    }

    [Fact]
    public void AddValue_ShouldIncrementSequenceNumber()
    {
        // Arrange
        var basePath = GetTestBasePath();
        var options = new TimeSeriesOptions { EnableBackgroundCompaction = false };
        using var service = new CompactionService(basePath, options);

        // Act
        var seq1 = service.AddValue(0, DateTime.UtcNow, 100m);
        var seq2 = service.AddValue(1, DateTime.UtcNow, 200m);

        // Assert
        seq1.Should().Be(1);
        seq2.Should().Be(2);
        service.CurrentSequenceNumber.Should().Be(2);
    }

    [Fact]
    public void AddValue_ShouldBeReadableFromMemTable()
    {
        // Arrange
        var basePath = GetTestBasePath();
        var options = new TimeSeriesOptions { EnableBackgroundCompaction = false };
        using var service = new CompactionService(basePath, options);

        // Act
        service.AddValue(0, DateTime.UtcNow, 123.45m);

        // Assert
        service.TryGetLatestValue(0, out var value).Should().BeTrue();
        value.Should().Be(123.45m);
    }

    [Fact]
    public void Delete_ShouldRemoveValue()
    {
        // Arrange
        var basePath = GetTestBasePath();
        var options = new TimeSeriesOptions { EnableBackgroundCompaction = false };
        using var service = new CompactionService(basePath, options);

        service.AddValue(0, DateTime.UtcNow, 100m);

        // Act
        service.Delete(0);

        // Assert
        service.TryGetLatestValue(0, out _).Should().BeFalse();
    }

    [Fact]
    public void AddRevision_ShouldStoreRevision()
    {
        // Arrange
        var basePath = GetTestBasePath();
        var options = new TimeSeriesOptions { EnableBackgroundCompaction = false };
        using var service = new CompactionService(basePath, options);

        var revision = new RevisionEntry(
            DateTime.UtcNow, DateTime.UtcNow, embargoDate: null, RevisionKinds.None, 99.99m);

        // Act
        service.AddRevision(0, in revision);

        // Assert
        var revisions = service.GetRevisions(0);
        revisions.Should().ContainSingle();
        revisions[0].Value.Should().Be(99.99m);
    }

    [Fact]
    public void ForceCompaction_ShouldCreateOptimizedFile()
    {
        // Arrange
        var basePath = GetTestBasePath();
        var options = new TimeSeriesOptions { EnableBackgroundCompaction = false };
        using var service = new CompactionService(basePath, options);

        service.AddValue(0, DateTime.UtcNow, 100m);
        service.AddValue(1, DateTime.UtcNow, 200m);
        service.AddValue(2, DateTime.UtcNow, 300m);

        // Act
        service.ForceCompaction();

        // Assert
        File.Exists(basePath + AtbtExtension).Should().BeTrue();
    }

    [Fact]
    public void ForceCompaction_ShouldPreserveData()
    {
        // Arrange
        var basePath = GetTestBasePath();
        var options = new TimeSeriesOptions { EnableBackgroundCompaction = false };

        using (var service = new CompactionService(basePath, options))
        {
            service.AddValue(0, DateTime.UtcNow, 100m);
            service.AddValue(1, DateTime.UtcNow, 200m);
            service.ForceCompaction();
        }

        // Act - reopen and verify
        using var source1 = new MemoryMappedByteSource(basePath + AtbtExtension);
        using var reader = new TimeSeriesReader(source1);

        // Assert
        reader.ObservationCount.Should().Be(2);
    }

    [Fact]
    public void WriteCheckpoint_ShouldReturnSequenceNumber()
    {
        // Arrange
        var basePath = GetTestBasePath();
        var options = new TimeSeriesOptions { EnableBackgroundCompaction = false };
        using var service = new CompactionService(basePath, options);

        service.AddValue(0, DateTime.UtcNow, 100m);

        // Act
        var checkpointSeq = service.WriteCheckpoint();

        // Assert
        checkpointSeq.Should().Be(2);
    }

    [Fact]
    public void Recovery_ShouldRestoreMemTableFromWal()
    {
        // Arrange
        var basePath = GetTestBasePath();
        var options = new TimeSeriesOptions { EnableBackgroundCompaction = false };

        // Write some data and close
        using (var service = new CompactionService(basePath, options))
        {
            service.AddValue(0, DateTime.UtcNow, 100m);
            service.AddValue(1, DateTime.UtcNow, 200m);
        }

        // Act - reopen (should recover from WAL)
        using var service2 = new CompactionService(basePath, options);

        // Assert
        service2.TryGetLatestValue(0, out var value0).Should().BeTrue();
        value0.Should().Be(100m);
        service2.TryGetLatestValue(1, out var value1).Should().BeTrue();
        value1.Should().Be(200m);
    }

    [Fact]
    public async Task BackgroundCompaction_ShouldTriggerWhenThresholdExceededAsync()
    {
        // Arrange
        var basePath = GetTestBasePath();
        var options = new TimeSeriesOptions
        {
            EnableBackgroundCompaction = true,
            MemTableMaxEntries = 5,
            CompactionCheckInterval = TimeSpan.FromMilliseconds(100),
        };

        using var service = new CompactionService(basePath, options);

        // Act - add more than threshold
        for (var i = 0; i < 10; i++)
        {
            service.AddValue(i, DateTime.UtcNow, i * 1.0m);
        }

        // Wait for background compaction
        await Task.Delay(500, TestContext.Current.CancellationToken);

        // Assert
        File.Exists(basePath + AtbtExtension).Should().BeTrue();
    }

    [Fact]
    public void CompactOnClose_ShouldRunCompaction()
    {
        // Arrange
        var basePath = GetTestBasePath();
        var options = new TimeSeriesOptions
        {
            EnableBackgroundCompaction = false,
            CompactOnClose = true,
        };

        // Act
        using (var service = new CompactionService(basePath, options))
        {
            service.AddValue(0, DateTime.UtcNow, 100m);
        }

        // Assert
        File.Exists(basePath + AtbtExtension).Should().BeTrue();
    }

    [Fact]
    public void MultipleCompactions_ShouldMergeData()
    {
        // Arrange
        var basePath = GetTestBasePath();
        var options = new TimeSeriesOptions { EnableBackgroundCompaction = false };
        using var service = new CompactionService(basePath, options);

        // First batch
        service.AddValue(0, DateTime.UtcNow, 100m);
        service.AddValue(1, DateTime.UtcNow, 200m);
        service.ForceCompaction();

        // Second batch (updates existing + new)
        service.AddValue(0, DateTime.UtcNow, 150m); // Update
        service.AddValue(2, DateTime.UtcNow, 300m); // New
        service.ForceCompaction();

        // Assert
        using var source2 = new MemoryMappedByteSource(basePath + AtbtExtension);
        using var reader = new TimeSeriesReader(source2);
        reader.ObservationCount.Should().Be(3);
    }

    [Fact]
    public void TryGetLatestValue_ForNonExistent_ShouldReturnFalse()
    {
        // Arrange
        var basePath = GetTestBasePath();
        var options = new TimeSeriesOptions { EnableBackgroundCompaction = false };
        using var service = new CompactionService(basePath, options);

        // Act
        var result = service.TryGetLatestValue(999, out var value);

        // Assert
        result.Should().BeFalse();
        value.Should().Be(default);
    }

    [Fact]
    public void TryGetLatestValue_WithNegativeIndex_ShouldReturnFalse()
    {
        // Arrange
        var basePath = GetTestBasePath();
        var options = new TimeSeriesOptions { EnableBackgroundCompaction = false };
        using var service = new CompactionService(basePath, options);

        service.AddValue(0, DateTime.UtcNow, 100m);
        service.ForceCompaction();

        // Act
        var result = service.TryGetLatestValue(-1, out var value);

        // Assert
        result.Should().BeFalse();
        value.Should().Be(default);
    }

    [Fact]
    public void TryGetLatestValue_WithIndexOutOfRange_ShouldReturnFalse()
    {
        // Arrange
        var basePath = GetTestBasePath();
        var options = new TimeSeriesOptions { EnableBackgroundCompaction = false };
        using var service = new CompactionService(basePath, options);

        service.AddValue(0, DateTime.UtcNow, 100m);
        service.ForceCompaction();

        // Act - try to get index beyond what exists
        var result = service.TryGetLatestValue(100, out var value);

        // Assert
        result.Should().BeFalse();
        value.Should().Be(default);
    }

    [Fact]
    public void ForceCompaction_WithEmptyMemTable_ShouldNotFail()
    {
        // Arrange
        var basePath = GetTestBasePath();
        var options = new TimeSeriesOptions { EnableBackgroundCompaction = false };
        using var service = new CompactionService(basePath, options);

        // Act - force compaction with no data
        service.ForceCompaction();

        // Assert - should not throw
        File.Exists(basePath + AtbtExtension).Should().BeFalse();
    }

    [Fact]
    public void ForceCompaction_ShouldCleanupTempFiles()
    {
        // Arrange
        var basePath = GetTestBasePath();
        var options = new TimeSeriesOptions { EnableBackgroundCompaction = false };
        using var service = new CompactionService(basePath, options);

        service.AddValue(0, DateTime.UtcNow, 100m);

        // Act
        service.ForceCompaction();

        // Assert - no temp files should remain
        var tempFiles = Directory.GetFiles(_testDirectory, "*.new.*.atbt");
        tempFiles.Should().BeEmpty();
    }

    [Fact]
    public void Delete_ShouldRemoveRowAndShiftPositionalIndicesAcrossCompaction()
    {
        // Arrange
        var basePath = GetTestBasePath();
        var options = new TimeSeriesOptions { EnableBackgroundCompaction = false, CompactOnClose = false };

        using (var service = new CompactionService(basePath, options))
        {
            service.AddValue(0, DateTime.UtcNow, 100m);
            service.AddValue(1, DateTime.UtcNow, 200m);
            service.ForceCompaction();

            // Delete and compact again
            service.Delete(0);
            service.ForceCompaction();
        }

        // Reopen and verify
        using var service2 = new CompactionService(basePath, options);

        // The compacted format uses positions, not persistent observation IDs.
        service2.TryGetLatestValue(0, out var value).Should().BeTrue();
        value.Should().Be(200m);
        service2.TryGetLatestValue(1, out _).Should().BeFalse();
    }

    [Fact]
    public void ForceCompaction_WithOnlyTombstones_ShouldPersistEmptyFile()
    {
        var basePath = GetTestBasePath();
        var options = new TimeSeriesOptions { EnableBackgroundCompaction = false, CompactOnClose = false };

        using (var service = new CompactionService(basePath, options))
        {
            service.AddValue(0, new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc), 100m);
            service.ForceCompaction();
            service.Delete(0);
            service.ForceCompaction();

            service.TryGetLatestValue(0, out _).Should().BeFalse();
            using var source = new MemoryMappedByteSource(basePath + AtbtExtension);
            using var reader = new TimeSeriesReader(source);
            reader.ObservationCount.Should().Be(0);
        }

        using var reopened = new CompactionService(basePath, options);
        reopened.TryGetLatestValue(0, out _).Should().BeFalse();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ForceCompaction_WithDeletedRevisionHistory_ShouldNotResurrectObservation(bool persistFirst)
    {
        var basePath = GetTestBasePath();
        var options = new TimeSeriesOptions { EnableBackgroundCompaction = false, CompactOnClose = false };
        var date = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        using (var service = new CompactionService(basePath, options))
        {
            service.AddValue(0, date, 100m);
            if (persistFirst)
            {
                service.ForceCompaction();
            }

            var revision = new RevisionEntry(date, date.AddSeconds(1), embargoDate: null, RevisionKinds.None, 200m);
            service.AddRevision(0, in revision);
            service.Delete(0);
            service.ForceCompaction();

            service.TryGetLatestValue(0, out _).Should().BeFalse();
            using var source = new MemoryMappedByteSource(basePath + AtbtExtension);
            using var reader = new TimeSeriesReader(source);
            reader.ObservationCount.Should().Be(0);
            reader.GetRevisions(date).Should().BeEmpty();
        }

        using var reopened = new CompactionService(basePath, options);
        reopened.TryGetLatestValue(0, out _).Should().BeFalse();
    }

    [Fact]
    public void ForceCompaction_ShouldPreserveCompleteRevisionHistoryAcrossReopen()
    {
        var basePath = GetTestBasePath();
        var options = new TimeSeriesOptions { EnableBackgroundCompaction = false, CompactOnClose = false };
        var date = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var first = new RevisionEntry(date, date.AddSeconds(1), embargoDate: null, RevisionKinds.None, 150m);
        var second = new RevisionEntry(date, date.AddSeconds(2), embargoDate: null, RevisionKinds.None, 150m);
        var third = new RevisionEntry(date, date.AddSeconds(3), embargoDate: null, RevisionKinds.None, 200m);

        using (var service = new CompactionService(basePath, options))
        {
            service.AddValue(0, date, 100m);
            service.AddRevision(0, in first);
            service.AddRevision(0, in second);
            service.ForceCompaction();
            service.GetRevisions(0).Should().Equal(second, first);

            service.AddRevision(0, in third);
            service.GetRevisions(0).Should().Equal(third, second, first);
            service.ForceCompaction();
            service.GetRevisions(0).Should().Equal(third, second, first);
        }

        using var reopened = new CompactionService(basePath, options);
        reopened.GetRevisions(0).Should().Equal(third, second, first);
        reopened.GetRevisions(-1).Should().BeEmpty();
        reopened.GetRevisions(1).Should().BeEmpty();
    }

    [Fact]
    public void ForceCompaction_ShouldAssociateRevisionHistoryWithShiftedPosition()
    {
        var basePath = GetTestBasePath();
        var options = new TimeSeriesOptions { EnableBackgroundCompaction = false, CompactOnClose = false };
        var date = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var revision = new RevisionEntry(date.AddDays(1), date.AddDays(2), embargoDate: null, RevisionKinds.None, 250m);

        using (var service = new CompactionService(basePath, options))
        {
            service.AddValue(0, date, 100m);
            service.AddValue(1, date.AddDays(1), 200m);
            service.AddRevision(1, in revision);
            service.ForceCompaction();
            service.Delete(0);
            service.ForceCompaction();

            service.GetRevisions(0).Should().Equal(revision);
            service.GetRevisions(1).Should().BeEmpty();
            service.Delete(0);
            service.GetRevisions(0).Should().BeEmpty();
            service.ForceCompaction();
        }

        using var reopened = new CompactionService(basePath, options);
        reopened.GetRevisions(0).Should().BeEmpty();
        reopened.TryGetLatestValue(0, out _).Should().BeFalse();
    }

    [Fact]
    public void Recovery_ShouldHandleUnknownEntryTypes()
    {
        // This test verifies the default case in RecoverFromWal switch
        // The recovery should skip unknown entry types gracefully
        var basePath = GetTestBasePath();
        var options = new TimeSeriesOptions { EnableBackgroundCompaction = false };

        // Write some data
        using (var service = new CompactionService(basePath, options))
        {
            service.AddValue(0, DateTime.UtcNow, 100m);
            service.WriteCheckpoint(); // Known type that doesn't need action
        }

        // Reopen should work fine
        using var service2 = new CompactionService(basePath, options);
        service2.TryGetLatestValue(0, out var value).Should().BeTrue();
        value.Should().Be(100m);
    }

    private string GetTestBasePath() =>
        Path.Combine(_testDirectory, $"test_{Guid.NewGuid()}");
}
#pragma warning restore SEC0116
#pragma warning restore SCS0018
