using System;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using AdaskoTheBeAsT.TimeSeries.Serialization;
using BenchmarkDotNet.Attributes;

namespace AdaskoTheBeAsT.TimeSeries.Serialization.PerformanceTests;

/// <summary>
/// Benchmarks for read operations on ATBT time series files.
/// </summary>
[MemoryDiagnoser]
[RankColumn]
public class TimeSeriesReadBenchmarks : IDisposable
{
    private const int SmallFileSize = 1_000;
    private const int MediumFileSize = 100_000;
    private const int LargeFileSize = 1_000_000;

    private string _testDirectory = string.Empty;

#pragma warning disable CS8618 // Initialized in [GlobalSetup]
    private AtbtDataView _smallView;
    private AtbtDataView _mediumView;
    private AtbtDataView _largeView;

    private TimeSeriesReader _smallReader;
    private TimeSeriesReader _mediumReader;
    private TimeSeriesReader _largeReader;
#pragma warning restore CS8618

    private ValueEntry[] _buffer100 = [];
    private ValueEntry[] _buffer1000 = [];

    [GlobalSetup]
    public void Setup()
    {
        _testDirectory = Path.Combine(Path.GetTempPath(), "TimeSeriesBenchmarks", Guid.NewGuid().ToString());
        Directory.CreateDirectory(_testDirectory);

        var smallFilePath = CreateTestFile("small.atbt", SmallFileSize);
        var mediumFilePath = CreateTestFile("medium.atbt", MediumFileSize);
        var largeFilePath = CreateTestFile("large.atbt", LargeFileSize);

        _smallReader?.Dispose();
        _mediumReader?.Dispose();
        _largeReader?.Dispose();

        _smallView?.Dispose();
        _mediumView?.Dispose();
        _largeView?.Dispose();

        _smallView = CreateView(smallFilePath);
        _mediumView = CreateView(mediumFilePath);
        _largeView = CreateView(largeFilePath);

        _smallReader = new TimeSeriesReader(_smallView, ownsView: false);
        _mediumReader = new TimeSeriesReader(_mediumView, ownsView: false);
        _largeReader = new TimeSeriesReader(_largeView, ownsView: false);

        _buffer100 = new ValueEntry[100];
        _buffer1000 = new ValueEntry[1000];
    }

    // ============= GetLatest Benchmarks =============
    [Benchmark(Baseline = true)]
    public (DateTime Date, decimal Value)? GetLatest_SmallFile()
    {
        return _smallReader.GetLatest();
    }

    [Benchmark]
    public (DateTime Date, decimal Value)? GetLatest_MediumFile()
    {
        return _mediumReader.GetLatest();
    }

    [Benchmark]
    public (DateTime Date, decimal Value)? GetLatest_LargeFile()
    {
        return _largeReader.GetLatest();
    }

    // ============= GetLast Benchmarks =============
    [Benchmark]
    public int GetLast100_SmallFile()
    {
        return _smallReader.GetLast(100, _buffer100);
    }

    [Benchmark]
    public int GetLast100_MediumFile()
    {
        return _mediumReader.GetLast(100, _buffer100);
    }

    [Benchmark]
    public int GetLast100_LargeFile()
    {
        return _largeReader.GetLast(100, _buffer100);
    }

    [Benchmark]
    public int GetLast1000_LargeFile()
    {
        return _largeReader.GetLast(1000, _buffer1000);
    }

    // ============= Direct File Access Benchmarks =============
    [Benchmark]
    public ref readonly ValueEntry DirectValueAccess_FirstValue()
    {
        return ref _largeView.GetValueAt(0);
    }

    [Benchmark]
    public ref readonly ValueEntry DirectValueAccess_LastValue()
    {
        return ref _largeView.GetValueAt((int)_largeView.ObservationCount - 1);
    }

    [Benchmark]
    public ref readonly ValueEntry DirectValueAccess_MiddleValue()
    {
        return ref _largeView.GetValueAt((int)_largeView.ObservationCount / 2);
    }

    // ============= Index Access Benchmarks =============
    [Benchmark]
    public ref readonly IndexEntry DirectIndexAccess_First()
    {
        return ref _largeView.GetIndexAt(0);
    }

    [Benchmark]
    public ref readonly IndexEntry DirectIndexAccess_Last()
    {
        return ref _largeView.GetIndexAt((int)_largeView.ObservationCount - 1);
    }

    // ============= Span Access Benchmarks =============
    [Benchmark]
    public int GetValuesSpan_LargeFile()
    {
        var span = _largeView.GetValuesSpan();
        return span.Length;
    }

    [Benchmark]
    public int GetIndexSpan_LargeFile()
    {
        var span = _largeView.GetIndexSpan();
        return span.Length;
    }

    // ============= Range Query Benchmarks =============
    [Benchmark]
    public ValueEntry[] GetRange_100Days_LargeFile()
    {
        var startDate = new DateTime(2020, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        var endDate = startDate.AddDays(100);
        return _largeReader.GetRange(startDate, endDate);
    }

    [Benchmark]
    public ValueEntry[] GetRange_1000Days_LargeFile()
    {
        var startDate = new DateTime(2020, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        var endDate = startDate.AddDays(1000);
        return _largeReader.GetRange(startDate, endDate);
    }

    // ============= FindIndex Benchmarks =============
    [Benchmark]
    public int FindIndex_Beginning()
    {
        var targetDate = new DateTime(2020, 1, 10, 0, 0, 0, DateTimeKind.Utc);
        return _largeReader.FindIndex(targetDate);
    }

    [Benchmark]
    public int FindIndex_Middle()
    {
        var targetDate = new DateTime(2021, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        return _largeReader.FindIndex(targetDate);
    }

    [Benchmark]
    public int FindIndex_End()
    {
        var targetDate = new DateTime(2022, 9, 1, 0, 0, 0, DateTimeKind.Utc);
        return _largeReader.FindIndex(targetDate);
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        Dispose();
    }

    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (disposing)
        {
            _smallReader?.Dispose();
            _mediumReader?.Dispose();
            _largeReader?.Dispose();
            _smallView?.Dispose();
            _mediumView?.Dispose();
            _largeView?.Dispose();

            try
            {
                if (Directory.Exists(_testDirectory))
                {
#pragma warning disable SCS0018 // Potential Path Traversal vulnerability was found where '{0}' in '{1}' may be tainted by user-controlled data from '{2}' in method '{3}'.
                    Directory.Delete(_testDirectory, recursive: true);
#pragma warning restore SCS0018 // Potential Path Traversal vulnerability was found where '{0}' in '{1}' may be tainted by user-controlled data from '{2}' in method '{3}'.
                }
            }
            catch
            {
                // Ignore cleanup errors
            }
        }
    }

    private string CreateTestFile(string name, int observationCount)
    {
        var path = Path.Combine(_testDirectory, name);
        var baseDate = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        using var writer = new TimeSeriesWriter(path, createNew: true);

        const int batchSize = 10000;
        var observations = new (DateTime, decimal)[batchSize];

        for (var batch = 0; batch < observationCount / batchSize; batch++)
        {
            for (var i = 0; i < batchSize; i++)
            {
                var index = batch * batchSize + i;
                observations[i] = (baseDate.AddDays(index), index * 1.5m);
            }

            writer.AppendBatch(observations.AsSpan());
        }

        // Handle remainder
        var remainder = observationCount % batchSize;
        if (remainder > 0)
        {
            var remainderObs = new (DateTime, decimal)[remainder];
            var startIndex = (observationCount / batchSize) * batchSize;
            for (var i = 0; i < remainder; i++)
            {
                remainderObs[i] = (baseDate.AddDays(startIndex + i), (startIndex + i) * 1.5m);
            }

            writer.AppendBatch(remainderObs.AsSpan());
        }

        return path;
    }

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "Ownership transferred to AtbtDataView when ownsSource is true.")]
    private static AtbtDataView CreateView(string path)
    {
        var source = new MemoryMappedByteSource(path);
        try
        {
            return new AtbtDataView(source, ownsSource: true);
        }
        catch
        {
            source.Dispose();
            throw;
        }
    }
}
