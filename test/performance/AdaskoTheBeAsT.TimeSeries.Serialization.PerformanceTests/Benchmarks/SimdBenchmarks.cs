using System;
using System.Linq;
using AdaskoTheBeAsT.TimeSeries.Serialization.Search;
using BenchmarkDotNet.Attributes;

namespace AdaskoTheBeAsT.TimeSeries.Serialization.PerformanceTests;

/// <summary>
/// Benchmarks for binary search operations on time series index.
/// </summary>
[MemoryDiagnoser]
[RankColumn]
public class SimdBenchmarks
{
    private IndexEntry[] _entries100 = [];
    private IndexEntry[] _entries1000 = [];
    private IndexEntry[] _entries10000 = [];
    private IndexEntry[] _entries100000 = [];

    private long _targetTicksBeginning;
    private long _targetTicksMiddle;
    private long _targetTicksEnd;

    [GlobalSetup]
    public void Setup()
    {
        var baseDate = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        _entries100 =
        [
            .. Enumerable.Range(0, 100)
                .Select(i => new IndexEntry(baseDate.AddDays(i), i * 24)),
        ];

        _entries1000 =
        [
            .. Enumerable.Range(0, 1000)
                .Select(i => new IndexEntry(baseDate.AddDays(i), i * 24)),
        ];

        _entries10000 =
        [
            .. Enumerable.Range(0, 10000)
                .Select(i => new IndexEntry(baseDate.AddDays(i), i * 24)),
        ];

        _entries100000 =
        [
            .. Enumerable.Range(0, 100000)
                .Select(i => new IndexEntry(baseDate.AddDays(i), i * 24)),
        ];

        // Set target ticks for different positions
        _targetTicksBeginning = _entries100000[10].DateTicks;
        _targetTicksMiddle = _entries100000[50000].DateTicks;
        _targetTicksEnd = _entries100000[99990].DateTicks;
    }

    // ============= Binary Search Performance by Size =============
    [Benchmark(Baseline = true)]
    public int BinarySearch_100Entries()
    {
        return SearchOperations.BinarySearch(_entries100, _entries100[50].DateTicks);
    }

    [Benchmark]
    public int BinarySearch_1000Entries()
    {
        return SearchOperations.BinarySearch(_entries1000, _entries1000[500].DateTicks);
    }

    [Benchmark]
    public int BinarySearch_10000Entries()
    {
        return SearchOperations.BinarySearch(_entries10000, _entries10000[5000].DateTicks);
    }

    // ============= Position-based Benchmarks (100K entries) =============
    [Benchmark]
    public int BinarySearch_100K_Beginning()
    {
        return SearchOperations.BinarySearch(_entries100000, _targetTicksBeginning);
    }

    [Benchmark]
    public int BinarySearch_100K_Middle()
    {
        return SearchOperations.BinarySearch(_entries100000, _targetTicksMiddle);
    }

    [Benchmark]
    public int BinarySearch_100K_End()
    {
        return SearchOperations.BinarySearch(_entries100000, _targetTicksEnd);
    }

    // ============= FindFirstDateGreaterOrEqual (Public API) =============
    [Benchmark]
    public int FindFirst_100Entries()
    {
        return SearchOperations.FindFirstDateGreaterOrEqual(_entries100, _entries100[50].DateTicks);
    }

    [Benchmark]
    public int FindFirst_1000Entries()
    {
        return SearchOperations.FindFirstDateGreaterOrEqual(_entries1000, _entries1000[500].DateTicks);
    }

    [Benchmark]
    public int FindFirst_10000Entries()
    {
        return SearchOperations.FindFirstDateGreaterOrEqual(_entries10000, _entries10000[5000].DateTicks);
    }

    [Benchmark]
    public int FindFirst_100K_Beginning()
    {
        return SearchOperations.FindFirstDateGreaterOrEqual(_entries100000, _targetTicksBeginning);
    }

    [Benchmark]
    public int FindFirst_100K_Middle()
    {
        return SearchOperations.FindFirstDateGreaterOrEqual(_entries100000, _targetTicksMiddle);
    }

    [Benchmark]
    public int FindFirst_100K_End()
    {
        return SearchOperations.FindFirstDateGreaterOrEqual(_entries100000, _targetTicksEnd);
    }
}
