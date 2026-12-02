using System;
using System.IO;
using BenchmarkDotNet.Attributes;

namespace AdaskoTheBeAsT.TimeSeries.Serialization.PerformanceTests;

[MemoryDiagnoser]
[BenchmarkCategory("Baseline")]
public class TimeSeriesStoreBenchmarks : BenchmarkFixture
{
    private BenchmarkDirectory _directory = null!;
    private TimeSeriesStore _store = null!;
    private (DateTime Date, decimal Value)[] _append = null!;

    [Params(1000, 10000, 100000)]
    public int ObservationCount { get; set; }

    [Params(BenchmarkDurability.Buffered, BenchmarkDurability.Fsync, BenchmarkDurability.WriteThrough)]
    public BenchmarkDurability Durability { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _directory = new BenchmarkDirectory();
        _append = BenchmarkData.Observations(100, ObservationCount);
        using var store = new TimeSeriesStore(_directory.File("template"), BenchmarkData.StoreOptions());
        store.AppendBatch(BenchmarkData.Observations(ObservationCount).AsSpan());
    }

    [IterationSetup]
    public void Reset()
    {
        File.Copy(_directory.File("template.wal"), _directory.File("run.wal"), overwrite: true);
        _store = new TimeSeriesStore(_directory.File("run"), BenchmarkData.StoreOptions(Durability));
    }

    [Benchmark(OperationsPerInvoke = 100)]
    public void AppendSingle100()
    {
        foreach (var (date, value) in _append)
        {
            _store.Append(date, value);
        }
    }

    [Benchmark(OperationsPerInvoke = 100)]
    public long AppendBatch100() => _store.AppendBatch(_append.AsSpan());

    [IterationCleanup]
    public void ValidateAndClose()
    {
        try
        {
            BenchmarkData.Require(_store.CurrentSequenceNumber == ObservationCount + 100, "Append count drifted.");
            BenchmarkData.Require(_store.TryGetValue(ObservationCount + 99, out var value)
                && value == ObservationCount + 99, "Append data mismatch.");
        }
        finally
        {
            _store.Dispose();
        }
    }

    [GlobalCleanup]
    public void Cleanup() => Dispose();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _store?.Dispose();
            _directory?.Dispose();
        }

        base.Dispose(disposing);
    }
}

[MemoryDiagnoser]
[BenchmarkCategory("Baseline")]
public class TimeSeriesStoreQueryBenchmarks : BenchmarkFixture
{
    private BenchmarkDirectory _directory = null!;
    private TimeSeriesStore _memoryStore = null!;
    private TimeSeriesStore _fileStore = null!;
    private TimeSeriesReader _reader = null!;
    private int[] _indices = null!;

    [Params(1000, 10000, 100000)]
    public int ObservationCount { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _directory = new BenchmarkDirectory();
        var data = BenchmarkData.Observations(ObservationCount);
        BenchmarkData.WriteFile(_directory.File("persisted.atbt"), data);
        _reader = BenchmarkData.Reader(_directory.File("persisted.atbt"));
        _fileStore = new TimeSeriesStore(_directory.File("persisted"), BenchmarkData.StoreOptions());
        _memoryStore = new TimeSeriesStore(_directory.File("memory"), BenchmarkData.StoreOptions());
        _memoryStore.AppendBatch(data.AsSpan());
        _indices = BenchmarkData.LookupIndices(ObservationCount);
        BenchmarkData.Require(MemoryRangeWide().Length == Math.Min(ObservationCount, 10000), "Range fixture mismatch.");
        BenchmarkData.Require(FileRange100().Length == 100, "File range fixture mismatch.");
    }

    [Benchmark(OperationsPerInvoke = 1000)]
    public decimal MemoryReads1000() => ReadStore(_memoryStore);

    [Benchmark(OperationsPerInvoke = 1000)]
    public decimal FileReads1000() => ReadStore(_fileStore);

    [Benchmark(OperationsPerInvoke = 1000)]
    public decimal RetainedReaderReads1000()
    {
        decimal sum = 0;
        foreach (var index in _indices)
        {
            sum += _reader.GetAt(index).Value;
        }

        return sum;
    }

    [Benchmark]
    public (DateTime Date, decimal Value)[] MemoryRange100() =>
        _memoryStore.GetRange(BenchmarkData.Epoch, BenchmarkData.Epoch.AddSeconds(99));

    [Benchmark]
    public (DateTime Date, decimal Value)[] MemoryRangeWide() =>
        _memoryStore.GetRange(BenchmarkData.Epoch, BenchmarkData.Epoch.AddSeconds(Math.Min(ObservationCount, 10000) - 1));

    [Benchmark]
    public (DateTime Date, decimal Value)[] FileRange100() =>
        _fileStore.GetRange(BenchmarkData.Epoch, BenchmarkData.Epoch.AddSeconds(99));

    [Benchmark]
    public (DateTime Date, decimal Value)? MemoryLatest() => _memoryStore.GetLatest();

    [GlobalCleanup]
    public void Cleanup() => Dispose();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _reader?.Dispose();
            _fileStore?.Dispose();
            _memoryStore?.Dispose();
            _directory?.Dispose();
        }

        base.Dispose(disposing);
    }

    private decimal ReadStore(TimeSeriesStore store)
    {
        decimal sum = 0;
        foreach (var index in _indices)
        {
            store.TryGetValue(index, out var value);
            sum += value;
        }

        return sum;
    }
}
