using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using AdaskoTheBeAsT.TimeSeries.Serialization;
using AwesomeAssertions;
using Xunit;

namespace AdaskoTheBeAsT.TimeSeries.Serialization.UnitTests;

public sealed class TimeSeriesWriterTests : IDisposable
{
    private readonly string _testDirectory;
    private readonly List<string> _tempFiles = [];

    public TimeSeriesWriterTests()
    {
        _testDirectory = Path.Combine(Path.GetTempPath(), "TimeSeriesTests", Guid.NewGuid().ToString());
        Directory.CreateDirectory(_testDirectory);
    }

    [Fact]
    public void Constructor_WithCreateNew_ShouldCreateValidFile()
    {
        // Arrange
        var filePath = GetTempFilePath();

        // Act
        using (var writer = new TimeSeriesWriter(filePath, createNew: true))
        {
            // Assert within using to ensure file is created
            writer.ObservationCount.Should().Be(0);
        }

        // Assert file exists
        File.Exists(filePath).Should().BeTrue();
    }

    [Fact]
    public void Constructor_WithNonExistentFile_ShouldThrowFileNotFoundException()
    {
        // Arrange
        var filePath = Path.Combine(_testDirectory, "nonexistent.atbt");

        // Act
        var act = () => new TimeSeriesWriter(filePath, createNew: false);

        // Assert
        act.Should().Throw<FileNotFoundException>();
    }

    [Fact]
    public void Constructor_WithNullPath_ShouldThrowArgumentException()
    {
        // Act
#pragma warning disable CS8625 // Intentionally passing null to verify ArgumentException.
        var act = () => new TimeSeriesWriter(null, createNew: true);
#pragma warning restore CS8625

        // Assert
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Constructor_WithEmptyPath_ShouldThrowArgumentException()
    {
        // Act
        var act = () => new TimeSeriesWriter(string.Empty, createNew: true);

        // Assert
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Constructor_WithDurabilityOptions_ShouldCreateAndWrite()
    {
        // Arrange
        var filePath = GetTempFilePath();
        var durability = new DurabilityOptions
        {
            FlushPolicy = FlushPolicy.None,
            EnableFsync = false,
            UseWriteThrough = false,
            FlushInterval = TimeSpan.Zero,
        };

        // Act & Assert
        using (var writer = new TimeSeriesWriter(filePath, createNew: true, durabilityOptions: durability))
        {
            writer.Append(DateTime.UtcNow, 1m);
            writer.ObservationCount.Should().Be(1);
        }

        File.Exists(filePath).Should().BeTrue();
    }

    [Fact]
    public void Append_WithBatchFlushPolicy_ShouldSucceed()
    {
        // Arrange
        var filePath = GetTempFilePath();
        var durability = new DurabilityOptions
        {
            FlushPolicy = FlushPolicy.Batch,
            FlushInterval = TimeSpan.FromMilliseconds(1),
            EnableFsync = false,
            UseWriteThrough = false,
        };

        // Act
        using (var writer = new TimeSeriesWriter(filePath, createNew: true, durabilityOptions: durability))
        {
            writer.Append(DateTime.UtcNow, 1m);
        }

        // Assert - reopening should read the written value
        using var source = new MemoryMappedByteSource(filePath);
        using var reader = new TimeSeriesReader(source);
        reader.ObservationCount.Should().Be(1);
        var latest = reader.GetLatest();
        latest.Should().NotBeNull();
        latest.Value.Value.Should().Be(1m);
    }

    [Fact]
    public void Append_SingleObservation_ShouldIncrementCount()
    {
        // Arrange
        var filePath = GetTempFilePath();
        var date = new DateTime(2025, 1, 15, 10, 0, 0, DateTimeKind.Utc);
        const decimal value = 123.456m;

        // Act
        using (var writer = new TimeSeriesWriter(filePath, createNew: true))
        {
            writer.Append(date, value);

            // Assert
            writer.ObservationCount.Should().Be(1);
        }
    }

    [Fact]
    public void Append_MultipleObservations_ShouldIncrementCountCorrectly()
    {
        // Arrange
        var filePath = GetTempFilePath();
        var baseDate = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        // Act
        using (var writer = new TimeSeriesWriter(filePath, createNew: true))
        {
            for (var i = 0; i < 10; i++)
            {
                writer.Append(baseDate.AddDays(i), i * 100m);
            }

            // Assert
            writer.ObservationCount.Should().Be(10);
        }
    }

    [Fact]
    public void AppendBatch_ShouldAppendAllObservations()
    {
        // Arrange
        var filePath = GetTempFilePath();
        var baseDate = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var observations = Enumerable.Range(0, 100)
            .Select(i => (baseDate.AddDays(i), (decimal)(i * 10)))
            .ToArray();

        // Act
        using (var writer = new TimeSeriesWriter(filePath, createNew: true))
        {
            writer.AppendBatch(observations.AsSpan());

            // Assert
            writer.ObservationCount.Should().Be(100);
        }
    }

    [Fact]
    public void AppendBatch_WithEmptySpan_ShouldNotChangeCount()
    {
        // Arrange
        var filePath = GetTempFilePath();
        ReadOnlySpan<(DateTime, decimal)> emptySpan = [];

        // Act
        using (var writer = new TimeSeriesWriter(filePath, createNew: true))
        {
            writer.AppendBatch(emptySpan);

            // Assert
            writer.ObservationCount.Should().Be(0);
        }
    }

    [Fact]
    public void AppendBatch_FromEnumerable_ShouldAppendAllObservations()
    {
        // Arrange
        var filePath = GetTempFilePath();
        var baseDate = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var observations = Enumerable.Range(0, 50)
            .Select(i => (baseDate.AddDays(i), (decimal)(i * 5)));

        // Act
        using (var writer = new TimeSeriesWriter(filePath, createNew: true))
        {
            writer.AppendBatch(observations);

            // Assert
            writer.ObservationCount.Should().Be(50);
        }
    }

    [Fact]
    public void AppendBatch_WithNullEnumerable_ShouldThrowArgumentNullException()
    {
        // Arrange
        var filePath = GetTempFilePath();

        // Act
        using var writer = new TimeSeriesWriter(filePath, createNew: true);
#pragma warning disable CS8600, CS8625 // Intentionally passing null to verify ArgumentNullException.
        var act = () => writer.AppendBatch((IEnumerable<(DateTime, decimal)>)null);
#pragma warning restore CS8600, CS8625

        // Assert
        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void Dispose_ShouldBeIdempotent()
    {
        // Arrange
        var filePath = GetTempFilePath();
#pragma warning disable CA2000 // Dispose objects before losing scope
        var writer = new TimeSeriesWriter(filePath, createNew: true);
#pragma warning restore CA2000 // Dispose objects before losing scope
        var action = () =>
        {
#pragma warning disable IDISP016, IDISP017, S3966 // Intentionally testing idempotent Dispose().
            writer.Dispose();
            writer.Dispose();
#pragma warning restore IDISP016, IDISP017, S3966
        };

        // Act & Assert - Should not throw
        action.Should().NotThrow();
    }

    [Fact]
    public void AddRevision_ShouldAddRevisionForObservation()
    {
        // Arrange
        var filePath = GetTempFilePath();
        var observationDate = new DateTime(2025, 1, 15, 0, 0, 0, DateTimeKind.Utc);
        var revision = new RevisionEntry(
            releaseDate: new DateTime(2025, 1, 14, 0, 0, 0, DateTimeKind.Utc),
            revisionDate: DateTime.UtcNow,
            embargoDate: null,
            flags: RevisionKinds.None,
            value: 123.456m);

        // Act
        using var writer = new TimeSeriesWriter(filePath, createNew: true);
        writer.Append(observationDate, 100m);
        var added = writer.AddRevision(observationDate, in revision);

        // Assert
        added.Should().BeTrue();
        writer.RevisionCount.Should().Be(1);
    }

    [Fact]
    public void AddRevision_WithDuplicateContent_ShouldNotAddDuplicate()
    {
        // Arrange
        var filePath = GetTempFilePath();
        var observationDate = new DateTime(2025, 1, 15, 0, 0, 0, DateTimeKind.Utc);
        var releaseDate = new DateTime(2025, 1, 14, 0, 0, 0, DateTimeKind.Utc);

        var revision1 = new RevisionEntry(
            releaseDate: releaseDate,
            revisionDate: new DateTime(2025, 1, 15, 10, 0, 0, DateTimeKind.Utc),
            embargoDate: null,
            flags: RevisionKinds.None,
            value: 123.456m);

        var revision2 = new RevisionEntry(
            releaseDate: releaseDate,
            revisionDate: new DateTime(2025, 1, 15, 12, 0, 0, DateTimeKind.Utc), // Different revision date
            embargoDate: null,
            flags: RevisionKinds.None,
            value: 123.456m); // Same value

        // Act
        using var writer = new TimeSeriesWriter(filePath, createNew: true);
        writer.Append(observationDate, 100m);
        var added1 = writer.AddRevision(observationDate, in revision1);
        var added2 = writer.AddRevision(observationDate, in revision2);

        // Assert
        added1.Should().BeTrue();
        added2.Should().BeFalse(); // Duplicate should not be added
        writer.RevisionCount.Should().Be(1);
    }

    [Fact]
    public void AddRevision_WithDifferentValue_ShouldAddNewRevision()
    {
        // Arrange
        var filePath = GetTempFilePath();
        var observationDate = new DateTime(2025, 1, 15, 0, 0, 0, DateTimeKind.Utc);
        var releaseDate = new DateTime(2025, 1, 14, 0, 0, 0, DateTimeKind.Utc);

        var revision1 = new RevisionEntry(
            releaseDate: releaseDate,
            revisionDate: DateTime.UtcNow,
            embargoDate: null,
            flags: RevisionKinds.None,
            value: 123.456m);

        var revision2 = new RevisionEntry(
            releaseDate: releaseDate,
            revisionDate: DateTime.UtcNow.AddHours(1),
            embargoDate: null,
            flags: RevisionKinds.None,
            value: 124.567m); // Different value

        // Act
        using var writer = new TimeSeriesWriter(filePath, createNew: true);
        writer.Append(observationDate, 100m);
        writer.AddRevision(observationDate, in revision1);
        writer.AddRevision(observationDate, in revision2);

        // Assert
        writer.RevisionCount.Should().Be(2);
    }

    [Fact]
    public void Revisions_ShouldBeWrittenAndReadCorrectly()
    {
        // Arrange
        var filePath = GetTempFilePath();
        var observationDate = new DateTime(2025, 1, 15, 0, 0, 0, DateTimeKind.Utc);
        var releaseDate = new DateTime(2025, 1, 14, 0, 0, 0, DateTimeKind.Utc);

        var revision = new RevisionEntry(
            releaseDate: releaseDate,
            revisionDate: DateTime.UtcNow,
            embargoDate: null,
            flags: RevisionKinds.None,
            value: 123.456m);

        // Act - Write
        using (var writer = new TimeSeriesWriter(filePath, createNew: true))
        {
            writer.Append(observationDate, 100m);
            writer.AddRevision(observationDate, in revision);
        }

        // Assert - Read
        using var source1 = new MemoryMappedByteSource(filePath);
        using var file = new AtbtDataView(source1);
        file.HasRevisions.Should().BeTrue();
        file.RevisionGroupCount.Should().Be(1);

        var revisions = file.GetRevisions(observationDate);
        revisions.Should().HaveCount(1);
        revisions[0].Value.Should().Be(123.456m);
        revisions[0].ReleaseDate.Should().Be(releaseDate);
    }

    [Fact]
    public void MultipleRevisionGroups_ShouldBeWrittenAndReadCorrectly()
    {
        // Arrange
        var filePath = GetTempFilePath();
        var date1 = new DateTime(2025, 1, 15, 0, 0, 0, DateTimeKind.Utc);
        var date2 = new DateTime(2025, 1, 16, 0, 0, 0, DateTimeKind.Utc);

        var revision1 = new RevisionEntry(
            releaseDate: date1.AddDays(-1),
            revisionDate: DateTime.UtcNow,
            embargoDate: null,
            flags: RevisionKinds.None,
            value: 100.0m);

        var revision2 = new RevisionEntry(
            releaseDate: date2.AddDays(-1),
            revisionDate: DateTime.UtcNow,
            embargoDate: null,
            flags: RevisionKinds.None,
            value: 200.0m);

        // Act - Write
        using (var writer = new TimeSeriesWriter(filePath, createNew: true))
        {
            writer.Append(date1, 100m);
            writer.Append(date2, 200m);
            writer.AddRevision(date1, in revision1);
            writer.AddRevision(date2, in revision2);
        }

        // Assert - Read
        using var source2 = new MemoryMappedByteSource(filePath);
        using var file = new AtbtDataView(source2);
        file.HasRevisions.Should().BeTrue();
        file.RevisionGroupCount.Should().Be(2);

        var allRevisions = file.GetAllRevisions();
        allRevisions.Should().HaveCount(2);
        allRevisions[date1][0].Value.Should().Be(100.0m);
        allRevisions[date2][0].Value.Should().Be(200.0m);
    }

    public void Dispose()
    {
        foreach (var file in _tempFiles)
        {
            try
            {
                if (File.Exists(file))
                {
#pragma warning disable SEC0116,SCS0018 // Potential Path Traversal vulnerability was found where '{0}' in '{1}' may be tainted by user-controlled data from '{2}' in method '{3}'.
                    File.Delete(file);
#pragma warning restore SEC0116,SCS0018 // Potential Path Traversal vulnerability was found where '{0}' in '{1}' may be tainted by user-controlled data from '{2}' in method '{3}'.
                }
            }
            catch (Exception)
            {
                Debug.WriteLine("Test file cleanup failed.");
            }
        }

        try
        {
            if (Directory.Exists(_testDirectory))
            {
#pragma warning disable SCS0018 // Potential Path Traversal vulnerability was found where '{0}' in '{1}' may be tainted by user-controlled data from '{2}' in method '{3}'.
                Directory.Delete(_testDirectory, recursive: true);
#pragma warning restore SCS0018 // Potential Path Traversal vulnerability was found where '{0}' in '{1}' may be tainted by user-controlled data from '{2}' in method '{3}'.
            }
        }
        catch (Exception)
        {
            Debug.WriteLine("Test directory cleanup failed.");
        }
    }

    private string GetTempFilePath()
    {
        var path = Path.Combine(_testDirectory, $"test_{Guid.NewGuid()}{AtbtConstants.FileExtension}");
        _tempFiles.Add(path);
        return path;
    }
}
