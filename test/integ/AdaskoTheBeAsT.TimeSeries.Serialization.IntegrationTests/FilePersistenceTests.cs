using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using AdaskoTheBeAsT.TimeSeries.Serialization;
using AwesomeAssertions;
using Xunit;

namespace AdaskoTheBeAsT.TimeSeries.Serialization.IntegrationTests;

/// <summary>
/// Tests for file persistence and durability.
/// </summary>
public sealed class FilePersistenceTests : IDisposable
{
    private readonly string _testDirectory;
    private readonly List<string> _tempFiles = [];

    public FilePersistenceTests()
    {
        _testDirectory = Path.Combine(Path.GetTempPath(), "TimeSeriesPersistenceTests", Guid.NewGuid().ToString());
        Directory.CreateDirectory(_testDirectory);
    }

    [Fact]
    public void DataPersists_AfterWriterDisposed()
    {
        // Arrange
        var filePath = GetTempFilePath();
        var date = new DateTime(2025, 1, 15, 0, 0, 0, DateTimeKind.Utc);
        const decimal value = 12345.67m;

        // Act - Write and dispose
        using (var writer = new TimeSeriesWriter(filePath, createNew: true))
        {
            writer.Append(date, value);
        }

        // Read after writer is disposed
        using var source1 = new MemoryMappedByteSource(filePath);
        using var reader = new TimeSeriesReader(source1);
        var result = reader.GetLatest();

        // Assert
        result.Should().NotBeNull();
        result.Value.Value.Should().Be(value);
    }

    [Fact]
    public void FileSize_GrowsWithObservations()
    {
        // Arrange
        var filePath = GetTempFilePath();

        // Act - Create and measure initial size
        using (var writer = new TimeSeriesWriter(filePath, createNew: true))
        {
            // No observations yet
        }

#pragma warning disable SCS0018 // Potential Path Traversal vulnerability was found where '{0}' in '{1}' may be tainted by user-controlled data from '{2}' in method '{3}'.
        var initialSize = new FileInfo(filePath).Length;
#pragma warning restore SCS0018 // Potential Path Traversal vulnerability was found where '{0}' in '{1}' may be tainted by user-controlled data from '{2}' in method '{3}'.

        // Add observations
        using (var writer = new TimeSeriesWriter(filePath, createNew: false))
        {
            var observations = Enumerable.Range(0, 1000)
                .Select(i => (DateTime.UtcNow.AddDays(i), (decimal)i))
                .ToArray();
            writer.AppendBatch(observations.AsSpan());
        }

#pragma warning disable SCS0018 // Potential Path Traversal vulnerability was found where '{0}' in '{1}' may be tainted by user-controlled data from '{2}' in method '{3}'.
        var finalSize = new FileInfo(filePath).Length;
#pragma warning restore SCS0018 // Potential Path Traversal vulnerability was found where '{0}' in '{1}' may be tainted by user-controlled data from '{2}' in method '{3}'.

        // Assert
        finalSize.Should().BeGreaterThanOrEqualTo(initialSize);

        // Each observation is 24 bytes (value) + 12 bytes (index) = 36 bytes minimum
        const int minExpectedSize = 1000 * 36;
        finalSize.Should().BeGreaterThanOrEqualTo(minExpectedSize);
    }

    [Fact]
    public void MemoryMappedFile_ShouldAllowConcurrentAccess()
    {
        // Arrange
        var filePath = GetTempFilePath();
        var baseDate = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        using (var writer = new TimeSeriesWriter(filePath, createNew: true))
        {
            var observations = Enumerable.Range(0, 10000)
                .Select(i => (baseDate.AddDays(i), (decimal)i))
                .ToArray();
            writer.AppendBatch(observations.AsSpan());
        }

        // Act - Open multiple readers concurrently
        var sources = new List<MemoryMappedByteSource>();
        var readers = new List<TimeSeriesReader>();
        try
        {
            for (var i = 0; i < 5; i++)
            {
                var source = new MemoryMappedByteSource(filePath);
                var reader = new TimeSeriesReader(source);
                sources.Add(source);
                readers.Add(reader);
            }

            // All readers should be able to access data
            foreach (var reader in readers)
            {
                reader.ObservationCount.Should().Be(10000);
                var latest = reader.GetLatest();
                latest.Should().NotBeNull();
                latest.Value.Value.Should().Be(9999m);
            }
        }
        finally
        {
            foreach (var reader in readers)
            {
                reader.Dispose();
            }

            foreach (var source in sources)
            {
                source.Dispose();
            }
        }
    }

    [Fact]
    public void FileIntegrity_HeaderAndFooterAreValid()
    {
        // Arrange
        var filePath = GetTempFilePath();

        using (var writer = new TimeSeriesWriter(filePath, createNew: true))
        {
            var observations = Enumerable.Range(0, 100)
                .Select(i => (DateTime.UtcNow.AddDays(i), (decimal)i))
                .ToArray();
            writer.AppendBatch(observations.AsSpan());
        }

        // Act - Read raw file bytes for header and footer
#pragma warning disable SEC0116,SCS0018 // Potential Path Traversal vulnerability was found where '{0}' in '{1}' may be tainted by user-controlled data from '{2}' in method '{3}'.
        var fileBytes = File.ReadAllBytes(filePath);
#pragma warning restore SEC0116,SCS0018 // Potential Path Traversal vulnerability was found where '{0}' in '{1}' may be tainted by user-controlled data from '{2}' in method '{3}'.

        // Assert - Header magic at offset 0
        var headerMagic = BitConverter.ToUInt32(fileBytes, 0);
        headerMagic.Should().Be(AtbtConstants.Magic);

        // Footer magic at last 4 bytes
        var footerMagic = BitConverter.ToUInt32(fileBytes, fileBytes.Length - 4);
        footerMagic.Should().Be(AtbtConstants.MagicReversed);
    }

    [Fact]
    public void NewlyCreatedFile_HasCorrectStructure()
    {
        // Arrange
        var filePath = GetTempFilePath();

        // Act
        using (var writer = new TimeSeriesWriter(filePath, createNew: true))
        {
            // Just create, don't write anything
        }

        using var source2 = new MemoryMappedByteSource(filePath);
        using var file = new AtbtDataView(source2);

        // Assert
        file.Header.IsValid().Should().BeTrue();
        file.Footer.IsValid().Should().BeTrue();
        file.Header.FormatVersion.Should().Be(AtbtConstants.FormatVersion);
        file.Header.Flags.Should().HaveFlag(AtbtFeatures.HasIndex);
        file.Header.Flags.Should().HaveFlag(AtbtFeatures.IsSorted);
        file.Header.Flags.Should().HaveFlag(AtbtFeatures.IsAppendOnly);
        file.ObservationCount.Should().Be(0);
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
}
