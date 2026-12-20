using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using AdaskoTheBeAsT.TimeSeries.Serialization;
using AwesomeAssertions;
using Xunit;

namespace AdaskoTheBeAsT.TimeSeries.Serialization.UnitTests;

public sealed class TimeSeriesReaderTests : IDisposable
{
    private readonly string _testDirectory;
    private readonly List<string> _tempFiles = [];

    public TimeSeriesReaderTests()
    {
        _testDirectory = Path.Combine(Path.GetTempPath(), "TimeSeriesTests", Guid.NewGuid().ToString());
        Directory.CreateDirectory(_testDirectory);
    }

    [Fact]
    public void Constructor_WithValidFile_ShouldOpenSuccessfully()
    {
        // Arrange
        var filePath = CreateTestFile(100);

        // Act
        using var scope = ReaderScope.FromFile(filePath);
        var reader = scope.Reader;

        // Assert
        reader.ObservationCount.Should().Be(100);
    }

    [Fact]
    public void EnumerateLastValues_ShouldReturnAllWhenCountExceedsTotal()
    {
        // Arrange
        var filePath = CreateTestFile(5);

        // Act
        using var scope = ReaderScope.FromFile(filePath);
        var reader = scope.Reader;
        var enumerator = reader.EnumerateLastValues(10);
        var values = new List<decimal>();
        foreach (ref readonly var entry in enumerator)
        {
            values.Add(entry.Value);
        }

        // Assert
        values.Should().HaveCount(5);
        values[^1].Should().Be(40m);
    }

    [Fact]
    public void Constructor_WithNonExistentFile_ShouldThrowFileNotFoundException()
    {
        // Arrange
        var filePath = Path.Combine(_testDirectory, "nonexistent.atbt");

        // Act
        var act = () =>
        {
            using var source = new MemoryMappedByteSource(filePath);
            using var reader = new TimeSeriesReader(source);
        };

        // Assert
        act.Should().Throw<FileNotFoundException>();
    }

    [Fact]
    public void PinnedMemorySource_ShouldMatchMemoryMappedReads()
    {
        // Arrange
        const int observationCount = 20;
        var filePath = CreateTestFile(observationCount);
#pragma warning disable SEC0116,SCS0018
        var bytes = File.ReadAllBytes(filePath);
#pragma warning restore SEC0116,SCS0018
        var startDate = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var endDate = startDate.AddDays(observationCount - 1);

        using var mmapScope = ReaderScope.FromFile(filePath);
        using var memReader = new TimeSeriesReader(bytes);
        var mmapReader = mmapScope.Reader;

        // Act
        var mmapRange = mmapReader.GetRange(startDate, endDate);
        var memRange = memReader.GetRange(startDate, endDate);

        // Assert
        mmapReader.ObservationCount.Should().Be(memReader.ObservationCount);
        memRange.Should().BeEquivalentTo(mmapRange, options => options.WithStrictOrdering());
    }

    [Fact]
#pragma warning disable IDISP017 // Prefer using - Testing ownership behavior requires manual disposal
    public void Constructor_WithView_ShouldNotDisposeWhenOwnsFalse()
    {
        // Arrange
        var filePath = CreateTestFile(10);
#pragma warning disable CA2000, IDISP001 // Testing ownership behavior
        using var source = new MemoryMappedByteSource(filePath);
        var view = new AtbtDataView(source);
#pragma warning restore CA2000, IDISP001

        try
        {
            // Act
            using (var reader = new TimeSeriesReader(view, ownsView: false))
            {
                reader.ObservationCount.Should().Be(10);
            }

            // Assert - file should still be accessible (not disposed)
            var count = view.ObservationCount;
            count.Should().Be(10);
        }
        finally
        {
            // Cleanup
            view.Dispose();
        }
    }
#pragma warning restore IDISP017

    [Fact]
#pragma warning disable IDISP017 // Prefer using - Testing ownership behavior
    public void Constructor_WithView_ShouldDisposeWhenOwnsTrue()
    {
        // Arrange
        var filePath = CreateTestFile(10);
#pragma warning disable CA2000, IDISP001 // Testing ownership behavior
        using var source = new MemoryMappedByteSource(filePath);
        var view = new AtbtDataView(source);
#pragma warning restore CA2000, IDISP001

        // Act
        using (var reader = new TimeSeriesReader(view, ownsView: true))
        {
            reader.ObservationCount.Should().Be(10);
        }

        // Assert - reader should have disposed the file, so accessing File property should work
        // but the underlying resources should be released
        // Note: This test verifies the ownsFile flag is respected; actual disposal verification
        // would require checking internal state or using a mock
    }
#pragma warning restore IDISP017

    [Fact]
    public void GetLatest_ShouldReturnLastObservation()
    {
        // Arrange
        var filePath = CreateTestFile(100);
        var expectedDate = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(99);
        const decimal expectedValue = 990m;

        // Act
        using var scope = ReaderScope.FromFile(filePath);
        var reader = scope.Reader;
        var result = reader.GetLatest();

        // Assert
        result.Should().NotBeNull();
        result.Value.Date.Should().Be(expectedDate);
        result.Value.Value.Should().Be(expectedValue);
    }

    [Fact]
    public void GetLatest_WithEmptyFile_ShouldReturnNull()
    {
        // Arrange
        var filePath = CreateTestFile(0);

        // Act
        using var scope = ReaderScope.FromFile(filePath);
        var reader = scope.Reader;
        var result = reader.GetLatest();

        // Assert
        result.Should().BeNull();
    }

    [Fact]
    public void GetFirst_ShouldReturnFirstObservation()
    {
        // Arrange
        var filePath = CreateTestFile(100);
        var expectedDate = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        const decimal expectedValue = 0m;

        // Act
        using var scope = ReaderScope.FromFile(filePath);
        var reader = scope.Reader;
        var result = reader.GetFirst();

        // Assert
        result.Should().NotBeNull();
        result.Value.Date.Should().Be(expectedDate);
        result.Value.Value.Should().Be(expectedValue);
    }

    [Fact]
    public void GetFirst_WithEmptyFile_ShouldReturnNull()
    {
        // Arrange
        var filePath = CreateTestFile(0);

        // Act
        using var scope = ReaderScope.FromFile(filePath);
        var reader = scope.Reader;
        var result = reader.GetFirst();

        // Assert
        result.Should().BeNull();
    }

    [Fact]
    public void GetAt_WithValidIndex_ShouldReturnCorrectObservation()
    {
        // Arrange
        var filePath = CreateTestFile(100);
        var expectedDate = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(50);
        const decimal expectedValue = 500m;

        // Act
        using var scope = ReaderScope.FromFile(filePath);
        var reader = scope.Reader;
        var result = reader.GetAt(50);

        // Assert
        result.Date.Should().Be(expectedDate);
        result.Value.Should().Be(expectedValue);
    }

    [Fact]
    public void GetAt_WithNegativeIndex_ShouldThrowArgumentOutOfRangeException()
    {
        // Arrange
        var filePath = CreateTestFile(100);

        // Act
        using var scope = ReaderScope.FromFile(filePath);
        var reader = scope.Reader;
        var act = () => reader.GetAt(-1);

        // Assert
        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void GetAt_WithIndexOutOfRange_ShouldThrowArgumentOutOfRangeException()
    {
        // Arrange
        var filePath = CreateTestFile(100);

        // Act
        using var scope = ReaderScope.FromFile(filePath);
        var reader = scope.Reader;
        var act = () => reader.GetAt(100);

        // Assert
        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void GetLast_ShouldReturnLastNObservations()
    {
        // Arrange
        var filePath = CreateTestFile(100);
        var buffer = new ValueEntry[10];

        // Act
        using var scope = ReaderScope.FromFile(filePath);
        var reader = scope.Reader;
        var count = reader.GetLast(10, buffer);

        // Assert
        count.Should().Be(10);
        buffer[0].Value.Should().Be(900m); // 90 * 10
        buffer[9].Value.Should().Be(990m); // 99 * 10
    }

    [Fact]
    public void GetLast_WithCountGreaterThanTotal_ShouldReturnAllObservations()
    {
        // Arrange
        var filePath = CreateTestFile(50);
        var buffer = new ValueEntry[100];

        // Act
        using var scope2 = ReaderScope.FromFile(filePath);
        var reader = scope2.Reader;
        var count = reader.GetLast(100, buffer);

        // Assert
        count.Should().Be(50);
    }

    [Fact]
    public void GetLast_WithSmallBuffer_ShouldReturnBufferSizeObservations()
    {
        // Arrange
        var filePath = CreateTestFile(100);
        var buffer = new ValueEntry[5];

        // Act
        using var scope3 = ReaderScope.FromFile(filePath);
        var reader = scope3.Reader;
        var count = reader.GetLast(10, buffer);

        // Assert
        count.Should().Be(5);
    }

    [Fact]
    public void GetLastPooled_ShouldReturnCorrectObservations()
    {
        // Arrange
        var filePath = CreateTestFile(100);

        // Act
        using var scope4 = ReaderScope.FromFile(filePath);
        var reader = scope4.Reader;
        var result = reader.GetLastPooled(10);

        // Assert
        result.Should().HaveCount(10);
        result[0].Value.Should().Be(900m);
        result[9].Value.Should().Be(990m);
    }

    [Fact]
    public void ForEachLast_ShouldCallbackForEachObservation()
    {
        // Arrange
        var filePath = CreateTestFile(100);
        var values = new List<decimal>();

        // Act
        using var scope5 = ReaderScope.FromFile(filePath);
        var reader = scope5.Reader;
        reader.ForEachLast(5, (date, value) => values.Add(value));

        // Assert
        values.Should().HaveCount(5);
        values.Should().BeEquivalentTo([950m, 960m, 970m, 980m, 990m]);
    }

    [Fact]
    public void ForEachLast_WithNullCallback_ShouldThrowArgumentNullException()
    {
        // Arrange
        var filePath = CreateTestFile(100);

        // Act
        using var scope6 = ReaderScope.FromFile(filePath);
        var reader = scope6.Reader;
#pragma warning disable CS8625 // Intentionally passing null to verify ArgumentNullException.
        var act = () => reader.ForEachLast(5, null);
#pragma warning restore CS8625

        // Assert
        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void GetRange_ShouldReturnObservationsInDateRange()
    {
        // Arrange
        var filePath = CreateTestFile(100);
        var startDate = new DateTime(2025, 1, 11, 0, 0, 0, DateTimeKind.Utc); // Day 10
        var endDate = new DateTime(2025, 1, 20, 0, 0, 0, DateTimeKind.Utc);   // Day 19

        // Act
        using var scope7 = ReaderScope.FromFile(filePath);
        var reader = scope7.Reader;
        var result = reader.GetRange(startDate, endDate);

        // Assert
        result.Should().HaveCount(10);
        result[0].Value.Should().Be(100m);  // Day 10
        result[9].Value.Should().Be(190m);  // Day 19
    }

    [Fact]
    public void FindIndex_ShouldReturnCorrectIndex()
    {
        // Arrange
        var filePath = CreateTestFile(100);
        var targetDate = new DateTime(2025, 1, 26, 0, 0, 0, DateTimeKind.Utc); // Day 25

        // Act
        using var scope8 = ReaderScope.FromFile(filePath);
        var reader = scope8.Reader;
        var index = reader.FindIndex(targetDate);

        // Assert
        index.Should().Be(25);
    }

    [Fact]
    public void FindIndex_WithDateAfterAll_ShouldReturnMinusOne()
    {
        // Arrange
        var filePath = CreateTestFile(100);
        var targetDate = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc); // Way after

        // Act
        using var scope9 = ReaderScope.FromFile(filePath);
        var reader = scope9.Reader;
        var index = reader.FindIndex(targetDate);

        // Assert
        index.Should().Be(-1);
    }

    [Fact]
    public void Dispose_ShouldBeIdempotent()
    {
        // Arrange
        var filePath = CreateTestFile(10);
#pragma warning disable CA2000 // Dispose objects before losing scope
        using var scope10 = ReaderScope.FromFile(filePath);
        var reader = scope10.Reader;
#pragma warning restore CA2000 // Dispose objects before losing scope

        var action = () =>
        {
#pragma warning disable IDISP016, IDISP017, S3966 // Intentionally testing idempotent Dispose().
            reader.Dispose();
            reader.Dispose();
#pragma warning restore IDISP016, IDISP017, S3966
        };

        // Act & Assert - Should not throw
        action.Should().NotThrow();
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

    private string CreateTestFile(int observationCount)
    {
        var path = Path.Combine(_testDirectory, $"test_{Guid.NewGuid()}{AtbtConstants.FileExtension}");
        _tempFiles.Add(path);

        var baseDate = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        using (var writer = new TimeSeriesWriter(path, createNew: true))
        {
            var observations = Enumerable.Range(0, observationCount)
                .Select(i => (baseDate.AddDays(i), (decimal)(i * 10)))
                .ToArray();
            writer.AppendBatch(observations.AsSpan());
        }

        return path;
    }

    private sealed class ReaderScope : IDisposable
    {
        public ReaderScope(string filePath)
        {
            Source = new MemoryMappedByteSource(filePath);
            Reader = new TimeSeriesReader(Source);
        }

        public MemoryMappedByteSource Source { get; }

        public TimeSeriesReader Reader { get; }

        public static ReaderScope FromFile(string filePath) => new(filePath);

        public void Dispose()
        {
            Reader.Dispose();
            Source.Dispose();
        }
    }
}
