using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AdaskoTheBeAsT.TimeSeries.Serialization;
using AwesomeAssertions;
using Xunit;

namespace AdaskoTheBeAsT.TimeSeries.Serialization.IntegrationTests;

/// <summary>
/// End-to-end tests for the complete read/write cycle.
/// </summary>
public sealed class EndToEndTests : IDisposable
{
    private readonly string _testDirectory;
    private readonly List<string> _tempFiles = [];

    public EndToEndTests()
    {
        _testDirectory = Path.Combine(Path.GetTempPath(), "TimeSeriesIntegTests", Guid.NewGuid().ToString());
        Directory.CreateDirectory(_testDirectory);
    }

    [Fact]
    public void WriteAndRead_SingleObservation_ShouldRoundTrip()
    {
        // Arrange
        var filePath = GetTempFilePath();
        var date = new DateTime(2025, 6, 15, 12, 30, 45, DateTimeKind.Utc);
        const decimal value = 123456.789012m;

        // Act - Write
        using (var writer = new TimeSeriesWriter(filePath, createNew: true))
        {
            writer.Append(date, value);
        }

        // Act - Read
        using var scope1 = ReaderScope.FromFile(filePath);
        var reader = scope1.Reader;
        var result = reader.GetLatest();

        // Assert
        result.Should().NotBeNull();
        result.Value.Date.Should().Be(date);
        result.Value.Value.Should().Be(value);
    }

    [Fact]
    public void WriteAndRead_MultipleObservations_ShouldPreserveOrder()
    {
        // Arrange
        var filePath = GetTempFilePath();
        var baseDate = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        const int count = 1000;

        var observations = Enumerable.Range(0, count)
            .Select(i => (baseDate.AddDays(i), (decimal)(i * 100)))
            .ToArray();

        // Act - Write
        using (var writer = new TimeSeriesWriter(filePath, createNew: true))
        {
            writer.AppendBatch(observations.AsSpan());
        }

        // Act - Read
        using var scope2 = ReaderScope.FromFile(filePath);
        var reader = scope2.Reader;

        // Assert
        reader.ObservationCount.Should().Be(count);

        var first = reader.GetFirst();
        first.Should().NotBeNull();
        first.Value.Date.Should().Be(observations[0].Item1);
        first.Value.Value.Should().Be(observations[0].Item2);

        var last = reader.GetLatest();
        last.Should().NotBeNull();
        last.Value.Date.Should().Be(observations[^1].Item1);
        last.Value.Value.Should().Be(observations[^1].Item2);
    }

    [Fact]
    public void WriteAndRead_LargeFile_ShouldHandleCorrectly()
    {
        // Arrange
        var filePath = GetTempFilePath();
        var baseDate = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        const int count = 100_000;

        // Act - Write in batches
        using (var writer = new TimeSeriesWriter(filePath, createNew: true))
        {
            const int batchSize = 10_000;
            for (var batch = 0; batch < count / batchSize; batch++)
            {
                var observations = Enumerable.Range(batch * batchSize, batchSize)
                    .Select(i => (baseDate.AddDays(i), (decimal)(i * 1.5)))
                    .ToArray();
                writer.AppendBatch(observations.AsSpan());
            }
        }

        // Assert
        using var scope3 = ReaderScope.FromFile(filePath);
        var reader = scope3.Reader;
        reader.ObservationCount.Should().Be(count);

        // Verify random access
        var (date, value) = reader.GetAt(50_000);
        date.Should().Be(baseDate.AddDays(50_000));
        value.Should().Be(50_000 * 1.5m);
    }

    [Fact]
    public void WriteAndRead_RangeQuery_ShouldReturnCorrectRange()
    {
        // Arrange
        var filePath = GetTempFilePath();
        var baseDate = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        var observations = Enumerable.Range(0, 365)
            .Select(i => (baseDate.AddDays(i), (decimal)i))
            .ToArray();

        using (var writer = new TimeSeriesWriter(filePath, createNew: true))
        {
            writer.AppendBatch(observations.AsSpan());
        }

        // Act
        using var scope4 = ReaderScope.FromFile(filePath);
        var reader = scope4.Reader;
        var startDate = new DateTime(2025, 3, 1, 0, 0, 0, DateTimeKind.Utc);  // Day 59
        var endDate = new DateTime(2025, 3, 31, 0, 0, 0, DateTimeKind.Utc);   // Day 89
        var range = reader.GetRange(startDate, endDate);

        // Assert
        range.Should().HaveCount(31);
        range[0].Value.Should().Be(59m);
        range[^1].Value.Should().Be(89m);
    }

    [Fact]
    public void WriteAndRead_AppendToExistingFile_ShouldPreserveData()
    {
        // Arrange
        var filePath = GetTempFilePath();
        var baseDate = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        // Write initial data
        using (var writer = new TimeSeriesWriter(filePath, createNew: true))
        {
            var initial = Enumerable.Range(0, 100)
                .Select(i => (baseDate.AddDays(i), (decimal)i))
                .ToArray();
            writer.AppendBatch(initial.AsSpan());
        }

        // Append more data
        using (var writer = new TimeSeriesWriter(filePath, createNew: false))
        {
            var additional = Enumerable.Range(100, 100)
                .Select(i => (baseDate.AddDays(i), (decimal)i))
                .ToArray();
            writer.AppendBatch(additional.AsSpan());
        }

        // Assert
        using var scope5 = ReaderScope.FromFile(filePath);
        var reader = scope5.Reader;
        reader.ObservationCount.Should().Be(200);

        var first = reader.GetFirst();
        first.Should().NotBeNull();
        first.Value.Value.Should().Be(0m);

        var last = reader.GetLatest();
        last.Should().NotBeNull();
        last.Value.Value.Should().Be(199m);
    }

    [Fact]
    public void WriteAndRead_DecimalPrecision_ShouldBePreserved()
    {
        // Arrange
        var filePath = GetTempFilePath();
        var testValues = new[]
        {
            0m,
            1m,
            -1m,
            0.0000000001m,
            -0.0000000001m,
            123456789.123456789m,
            -123456789.123456789m,
            79228162514264337593543950335m, // decimal.MaxValue
            -79228162514264337593543950335m,  // decimal.MinValue
        };

        var baseDate = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var observations = testValues
            .Select((v, i) => (baseDate.AddDays(i), v))
            .ToArray();

        // Act
        using (var writer = new TimeSeriesWriter(filePath, createNew: true))
        {
            writer.AppendBatch(observations.AsSpan());
        }

        using var scope6 = ReaderScope.FromFile(filePath);
        var reader = scope6.Reader;

        // Assert
        for (var i = 0; i < testValues.Length; i++)
        {
            var (_, value) = reader.GetAt(i);
            value.Should().Be(testValues[i], string.Create(CultureInfo.InvariantCulture, $"Value at index {i} should match"));
        }
    }

    [Fact]
    public void WriteAndRead_GetLast_ShouldReturnCorrectObservations()
    {
        // Arrange
        var filePath = GetTempFilePath();
        var baseDate = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        var observations = Enumerable.Range(0, 100)
            .Select(i => (baseDate.AddDays(i), (decimal)(i * 10)))
            .ToArray();

        using (var writer = new TimeSeriesWriter(filePath, createNew: true))
        {
            writer.AppendBatch(observations.AsSpan());
        }

        // Act
        using var scope7 = ReaderScope.FromFile(filePath);
        var reader = scope7.Reader;
        var buffer = new ValueEntry[10];
        var count = reader.GetLast(10, buffer);

        // Assert
        count.Should().Be(10);
        buffer[0].Value.Should().Be(900m);  // 90 * 10
        buffer[9].Value.Should().Be(990m);  // 99 * 10
    }

    [Fact]
    public Task ConcurrentReaders_ShouldNotConflictAsync()
    {
        // Arrange
        var filePath = GetTempFilePath();
        var baseDate = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        var observations = Enumerable.Range(0, 1000)
            .Select(i => (baseDate.AddDays(i), (decimal)i))
            .ToArray();

        using (var writer = new TimeSeriesWriter(filePath, createNew: true))
        {
            writer.AppendBatch(observations.AsSpan());
        }

        // Act - Multiple concurrent readers
        var tasks = Enumerable.Range(0, 10)
            .Select(async readerIndex =>
            {
                await Task.Yield();
                using var scope8 = ReaderScope.FromFile(filePath);
                var reader = scope8.Reader;

                for (var i = 0; i < 100; i++)
                {
                    var index = ((readerIndex * 100) + i) % 1000;
                    var (_, value) = reader.GetAt(index);
                    value.Should().Be(index);
                }
            });

        // Assert - Should complete without errors
        return Task.WhenAll(tasks);
    }

    [Fact]
    public void FileFormat_ShouldHaveValidHeaderAndFooter()
    {
        // Arrange
        var filePath = GetTempFilePath();
        var date = new DateTime(2025, 1, 15, 0, 0, 0, DateTimeKind.Utc);

        using (var writer = new TimeSeriesWriter(filePath, createNew: true))
        {
            writer.Append(date, 100m);
        }

        // Act
        using var source = new MemoryMappedByteSource(filePath);
        using var file = new AtbtDataView(source);

        // Assert
        file.Header.IsValid().Should().BeTrue();
        file.Footer.IsValid().Should().BeTrue();
        file.Header.Magic.Should().Be(AtbtConstants.Magic);
        file.Footer.MagicReversed.Should().Be(AtbtConstants.MagicReversed);
        file.ObservationCount.Should().Be(1);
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
                Debug.WriteLine("Integration test file cleanup failed.");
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
            Debug.WriteLine("Integration test directory cleanup failed.");
        }
    }

    private string GetTempFilePath(string? name = null)
    {
        var path = Path.Combine(_testDirectory, name ?? $"test_{Guid.NewGuid()}{AtbtConstants.FileExtension}");
        _tempFiles.Add(path);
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
