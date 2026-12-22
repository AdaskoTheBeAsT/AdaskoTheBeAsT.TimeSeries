using System;
using System.Diagnostics;
using System.IO;
using AwesomeAssertions;
using Xunit;

namespace AdaskoTheBeAsT.TimeSeries.Serialization.UnitTests.IO;

#pragma warning disable SCS0018 // Path traversal - test code
#pragma warning disable SEC0116 // Path tampering - test code
public sealed class TimeSeriesStoreTests : IDisposable
{
    private readonly string _testDirectory;

    public TimeSeriesStoreTests()
    {
        _testDirectory = Path.Combine(Path.GetTempPath(), nameof(TimeSeriesStoreTests), Guid.NewGuid().ToString());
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
        using var store = new TimeSeriesStore(basePath, options);

        // Assert
        File.Exists(basePath + WalConstants.FileExtension).Should().BeTrue();
    }

    [Fact]
    public void Append_ShouldIncrementSequenceNumber()
    {
        // Arrange
        var basePath = GetTestBasePath();
        var options = new TimeSeriesOptions { EnableBackgroundCompaction = false };
        using var store = new TimeSeriesStore(basePath, options);

        // Act
        var seq1 = store.Append(DateTime.UtcNow, 100m);
        var seq2 = store.Append(DateTime.UtcNow, 200m);

        // Assert
        seq1.Should().Be(1);
        seq2.Should().Be(2);
        store.CurrentSequenceNumber.Should().Be(2);
    }

    [Fact]
    public void TryGetValue_ShouldReturnAppendedValue()
    {
        // Arrange
        var basePath = GetTestBasePath();
        var options = new TimeSeriesOptions { EnableBackgroundCompaction = false };
        using var store = new TimeSeriesStore(basePath, options);

        store.Append(DateTime.UtcNow, 123.45m);

        // Act
        var found = store.TryGetValue(0, out var value);

        // Assert
        found.Should().BeTrue();
        value.Should().Be(123.45m);
    }

    [Fact]
    public void TryGetValue_ForNonExistent_ShouldReturnFalse()
    {
        // Arrange
        var basePath = GetTestBasePath();
        var options = new TimeSeriesOptions { EnableBackgroundCompaction = false };
        using var store = new TimeSeriesStore(basePath, options);

        // Act
        var found = store.TryGetValue(999, out _);

        // Assert
        found.Should().BeFalse();
    }

    [Fact]
    public void AppendBatch_ShouldAddMultipleValues()
    {
        // Arrange
        var basePath = GetTestBasePath();
        var options = new TimeSeriesOptions { EnableBackgroundCompaction = false };
        using var store = new TimeSeriesStore(basePath, options);

        var observations = new[]
        {
            (DateTime.UtcNow, 100m),
            (DateTime.UtcNow.AddDays(1), 200m),
            (DateTime.UtcNow.AddDays(2), 300m),
        };

        // Act
        var lastSeq = store.AppendBatch(observations);

        // Assert
        lastSeq.Should().Be(3);
        store.TryGetValue(0, out var v0).Should().BeTrue();
        v0.Should().Be(100m);
        store.TryGetValue(2, out var v2).Should().BeTrue();
        v2.Should().Be(300m);
    }

    [Fact]
    public void GetLatest_ShouldReturnLastAppended()
    {
        // Arrange
        var basePath = GetTestBasePath();
        var options = new TimeSeriesOptions { EnableBackgroundCompaction = false };
        using var store = new TimeSeriesStore(basePath, options);

        store.Append(DateTime.UtcNow, 100m);
        store.Append(DateTime.UtcNow.AddDays(1), 200m);
        store.Append(DateTime.UtcNow.AddDays(2), 300m);

        // Act
        var latest = store.GetLatest();

        // Assert
        latest.Should().NotBeNull();
        latest.Value.Value.Should().Be(300m);
    }

    [Fact]
    public void GetFirst_ShouldReturnFirstValue()
    {
        // Arrange
        var basePath = GetTestBasePath();
        var options = new TimeSeriesOptions { EnableBackgroundCompaction = false };
        using var store = new TimeSeriesStore(basePath, options);

        store.Append(new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc), 10m);
        store.Append(new DateTime(2025, 1, 2, 0, 0, 0, DateTimeKind.Utc), 20m);

        // Act
        var first = store.GetFirst();

        // Assert
        first.Should().NotBeNull();
        first.Value.Value.Should().Be(10m);
    }

    [Fact]
    public void GetLatest_WhenEmpty_ShouldReturnNull()
    {
        // Arrange
        var basePath = GetTestBasePath();
        var options = new TimeSeriesOptions { EnableBackgroundCompaction = false };
        using var store = new TimeSeriesStore(basePath, options);

        // Act
        var latest = store.GetLatest();

        // Assert
        latest.Should().BeNull();
    }

    [Fact]
    public void Delete_ShouldRemoveValue()
    {
        // Arrange
        var basePath = GetTestBasePath();
        var options = new TimeSeriesOptions { EnableBackgroundCompaction = false };
        using var store = new TimeSeriesStore(basePath, options);

        store.Append(DateTime.UtcNow, 100m);

        // Act
        store.Delete(0);

        // Assert
        store.TryGetValue(0, out _).Should().BeFalse();
    }

    [Fact]
    public void AddRevision_ShouldStoreRevision()
    {
        // Arrange
        var basePath = GetTestBasePath();
        var options = new TimeSeriesOptions { EnableBackgroundCompaction = false };
        using var store = new TimeSeriesStore(basePath, options);

        store.Append(DateTime.UtcNow, 100m);

        var revision = new RevisionEntry(
            DateTime.UtcNow, DateTime.UtcNow, embargoDate: null, RevisionKinds.None, 99.99m);

        // Act
        store.AddRevision(0, in revision);

        // Assert
        var revisions = store.GetRevisions(0);
        revisions.Should().ContainSingle();
        revisions[0].Value.Should().Be(99.99m);
    }

    [Fact]
    public void Flush_ShouldCreateOptimizedFile()
    {
        // Arrange
        var basePath = GetTestBasePath();
        var options = new TimeSeriesOptions { EnableBackgroundCompaction = false };
        using var store = new TimeSeriesStore(basePath, options);

        store.Append(DateTime.UtcNow, 100m);
        store.Append(DateTime.UtcNow.AddDays(1), 200m);

        // Act
        store.Flush();

        // Assert
        File.Exists(basePath + ".atbt").Should().BeTrue();
    }

    [Fact]
    public void GetAll_AfterFlush_ShouldReturnAllValues()
    {
        // Arrange
        var basePath = GetTestBasePath();
        var options = new TimeSeriesOptions { EnableBackgroundCompaction = false };
        using var store = new TimeSeriesStore(basePath, options);

        store.Append(DateTime.UtcNow, 100m);
        store.Append(DateTime.UtcNow.AddDays(1), 200m);
        store.Append(DateTime.UtcNow.AddDays(2), 300m);
        store.Flush();

        // Act
        var all = store.GetAll();

        // Assert
        all.Should().HaveCount(3);
        all[0].Value.Should().Be(100m);
        all[1].Value.Should().Be(200m);
        all[2].Value.Should().Be(300m);
    }

    [Fact]
    public void Checkpoint_ShouldReturnSequenceNumber()
    {
        // Arrange
        var basePath = GetTestBasePath();
        var options = new TimeSeriesOptions { EnableBackgroundCompaction = false };
        using var store = new TimeSeriesStore(basePath, options);

        store.Append(DateTime.UtcNow, 100m);

        // Act
        var checkpointSeq = store.Checkpoint();

        // Assert
        checkpointSeq.Should().Be(2);
    }

    [Fact]
    public void Recovery_ShouldRestoreDataFromWal()
    {
        // Arrange
        var basePath = GetTestBasePath();
        var options = new TimeSeriesOptions { EnableBackgroundCompaction = false };

        // Write data and close
        using (var store = new TimeSeriesStore(basePath, options))
        {
            store.Append(DateTime.UtcNow, 100m);
            store.Append(DateTime.UtcNow.AddDays(1), 200m);
        }

        // Act - reopen (should recover from WAL)
        using var store2 = new TimeSeriesStore(basePath, options);

        // Assert
        store2.TryGetValue(0, out var v0).Should().BeTrue();
        v0.Should().Be(100m);
        store2.TryGetValue(1, out var v1).Should().BeTrue();
        v1.Should().Be(200m);
    }

    [Fact]
    public void ObservationCount_ShouldTrackAppendedValues()
    {
        // Arrange
        var basePath = GetTestBasePath();
        var options = new TimeSeriesOptions { EnableBackgroundCompaction = false };
        using var store = new TimeSeriesStore(basePath, options);

        // Act
        store.Append(DateTime.UtcNow, 100m);
        store.Append(DateTime.UtcNow.AddDays(1), 200m);

        // Assert
        store.ObservationCount.Should().BeGreaterThanOrEqualTo(2);
    }

    [Fact]
    public void GetFirst_ShouldReturnFirstObservation()
    {
        // Arrange
        var basePath = GetTestBasePath();
        var options = new TimeSeriesOptions { EnableBackgroundCompaction = false };
        using var store = new TimeSeriesStore(basePath, options);

        store.Append(DateTime.UtcNow, 100m);
        store.Append(DateTime.UtcNow.AddDays(1), 200m);

        // Act
        var first = store.GetFirst();

        // Assert
        first.Should().NotBeNull();
        first.Value.Value.Should().Be(100m);
    }

    [Fact]
    public void GetFirst_WhenEmpty_ShouldReturnNull()
    {
        // Arrange
        var basePath = GetTestBasePath();
        var options = new TimeSeriesOptions { EnableBackgroundCompaction = false };
        using var store = new TimeSeriesStore(basePath, options);

        // Act
        var first = store.GetFirst();

        // Assert
        first.Should().BeNull();
    }

    [Fact]
    public void MultipleFlushes_ShouldMergeData()
    {
        // Arrange
        var basePath = GetTestBasePath();
        var options = new TimeSeriesOptions { EnableBackgroundCompaction = false };
        using var store = new TimeSeriesStore(basePath, options);

        // First batch
        store.Append(DateTime.UtcNow, 100m);
        store.Flush();

        // Second batch
        store.Append(DateTime.UtcNow.AddDays(1), 200m);
        store.Flush();

        // Act
        var all = store.GetAll();

        // Assert
        all.Should().HaveCount(2);
    }

    private string GetTestBasePath() =>
        Path.Combine(_testDirectory, $"test_{Guid.NewGuid()}");
}
#pragma warning restore SEC0116
#pragma warning restore SCS0018
