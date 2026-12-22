using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using BenchmarkDotNet.Attributes;

namespace AdaskoTheBeAsT.TimeSeries.Serialization.PerformanceTests;

/// <summary>
/// Benchmarks for write operations on ATBT time series files.
/// </summary>
[MemoryDiagnoser]
[RankColumn]
public class TimeSeriesWriteBenchmarks : IDisposable
{
    private readonly List<string> _filesToClean = [];
    private string _testDirectory = string.Empty;
    private int _fileCounter;

    private (DateTime, decimal)[] _batch100 = [];
    private (DateTime, decimal)[] _batch1000 = [];
    private (DateTime, decimal)[] _batch10000 = [];

    [GlobalSetup]
    public void Setup()
    {
        _testDirectory = Path.Combine(Path.GetTempPath(), "TimeSeriesBenchmarks", Guid.NewGuid().ToString());
        Directory.CreateDirectory(_testDirectory);

        var baseDate = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        _batch100 =
        [
            .. Enumerable.Range(0, 100)
                .Select(i => (baseDate.AddDays(i), i * 1.5m)),
        ];

        _batch1000 =
        [
            .. Enumerable.Range(0, 1000)
                .Select(i => (baseDate.AddDays(i), i * 1.5m)),
        ];

        _batch10000 =
        [
            .. Enumerable.Range(0, 10000)
                .Select(i => (baseDate.AddDays(i), i * 1.5m)),
        ];
    }

    // ============= Single Append Benchmarks =============
    [Benchmark(Baseline = true)]
    public void AppendSingle()
    {
        var path = GetNextFilePath();
        using var writer = new TimeSeriesWriter(path, createNew: true);
        writer.Append(DateTime.UtcNow, 123.456m);
    }

    [Benchmark]
    public void AppendSingle_100Times()
    {
        var path = GetNextFilePath();
        using var writer = new TimeSeriesWriter(path, createNew: true);
        var baseDate = DateTime.UtcNow;
        for (var i = 0; i < 100; i++)
        {
            writer.Append(baseDate.AddDays(i), i * 1.5m);
        }
    }

    // ============= Batch Append Benchmarks =============
    [Benchmark]
    public void AppendBatch_100()
    {
        var path = GetNextFilePath();
        using var writer = new TimeSeriesWriter(path, createNew: true);
        writer.AppendBatch(_batch100.AsSpan());
    }

    [Benchmark]
    public void AppendBatch_1000()
    {
        var path = GetNextFilePath();
        using var writer = new TimeSeriesWriter(path, createNew: true);
        writer.AppendBatch(_batch1000.AsSpan());
    }

    [Benchmark]
    public void AppendBatch_10000()
    {
        var path = GetNextFilePath();
        using var writer = new TimeSeriesWriter(path, createNew: true);
        writer.AppendBatch(_batch10000.AsSpan());
    }

    // ============= Throughput Benchmarks =============
    [Benchmark]
    public void Throughput_100K_Observations()
    {
        var path = GetNextFilePath();
        using var writer = new TimeSeriesWriter(path, createNew: true);

        for (var batch = 0; batch < 10; batch++)
        {
            writer.AppendBatch(_batch10000.AsSpan());
        }
    }

    // ============= File Creation Benchmarks =============
    [Benchmark]
    public void CreateNewFile_Empty()
    {
        var path = GetNextFilePath();
        using var writer = new TimeSeriesWriter(path, createNew: true);
    }

    [Benchmark]
#pragma warning disable S4144 // Methods should not have identical implementations
    public void CreateNewFile_With1000Observations()
#pragma warning restore S4144 // Methods should not have identical implementations
    {
        var path = GetNextFilePath();
        using var writer = new TimeSeriesWriter(path, createNew: true);
        writer.AppendBatch(_batch1000.AsSpan());
    }

    [IterationCleanup]
    public void IterationCleanup()
    {
        // Clean up files created during this iteration
        foreach (var file in _filesToClean)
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
            catch
            {
                // Ignore
            }
        }

        _filesToClean.Clear();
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

    private string GetNextFilePath()
    {
        var path = Path.Combine(_testDirectory, $"benchmark_{Interlocked.Increment(ref _fileCounter)}.atbt");
        _filesToClean.Add(path);
        return path;
    }
}
