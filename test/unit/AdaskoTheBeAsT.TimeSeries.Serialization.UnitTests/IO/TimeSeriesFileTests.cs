using System;
using System.Diagnostics;
using System.IO;
using AdaskoTheBeAsT.TimeSeries.Serialization;
using AwesomeAssertions;
using Xunit;

namespace AdaskoTheBeAsT.TimeSeries.Serialization.UnitTests.IO;

#pragma warning disable SCS0018 // Path traversal - test code
public sealed class TimeSeriesFileTests : IDisposable
{
    private readonly string _testDirectory;

    public TimeSeriesFileTests()
    {
        _testDirectory = Path.Combine(Path.GetTempPath(), nameof(TimeSeriesFileTests), Guid.NewGuid().ToString());
        Directory.CreateDirectory(_testDirectory);
    }

    [Fact]
    public void RevisionGroupCount_And_GetRevisions_ShouldReflectWrittenRevisions()
    {
        // Arrange
        var filePath = GetTempFilePath();
        var observationDate = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var revision = new RevisionEntry(observationDate, observationDate.AddDays(1), embargoDate: null, RevisionKinds.None, 123.45m);

        using (var writer = new TimeSeriesWriter(filePath, createNew: true))
        {
            writer.Append(observationDate, 100m);
            writer.AddRevision(observationDate, in revision);
        }

        // Act
        using var source = new MemoryMappedByteSource(filePath);
        using var file = new AtbtDataView(source);

        // Assert
        file.RevisionGroupCount.Should().Be(1);
        var revisions = file.GetRevisions(observationDate);
        revisions.Should().ContainSingle();
        revisions[0].Value.Should().Be(123.45m);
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

    private string GetTempFilePath() => Path.Combine(_testDirectory, $"test_{Guid.NewGuid()}.atbt");
}
#pragma warning restore SCS0018
