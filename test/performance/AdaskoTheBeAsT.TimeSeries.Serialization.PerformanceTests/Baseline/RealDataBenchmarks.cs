using System;
using BenchmarkDotNet.Attributes;

namespace AdaskoTheBeAsT.TimeSeries.Serialization.PerformanceTests;

[MemoryDiagnoser]
[BenchmarkCategory("Baseline")]
public class RealDataBenchmarks : BenchmarkFixture
{
    private BenchmarkDirectory _directory = null!;
    private (DateTime Date, decimal Value)[] _data = null!;
    private TimeSeriesStore _store = null!;
    private TimeSeriesWriter _writer = null!;
    private int _counter;

    [Params(BenchmarkDurability.Buffered, BenchmarkDurability.WriteThrough)]
    public BenchmarkDurability Durability { get; set; }

    [GlobalSetup]
    public void Setup() => _data = BenchmarkData.NbpData();

    [IterationSetup]
    public void Reset()
    {
        _directory = new BenchmarkDirectory();
        _store = new TimeSeriesStore(_directory.File("store"), BenchmarkData.StoreOptions(Durability));
        _writer = new TimeSeriesWriter(_directory.File("writer.atbt"), createNew: true,
            initialCapacity: _data.Length, durabilityOptions: BenchmarkData.Durability(Durability));
        _counter = 0;
    }

    [Benchmark]
    public void StoreBatch()
    {
        _store.AppendBatch(_data.AsSpan());
        _counter = 1;
    }

    [Benchmark]
    public void WriterBatch()
    {
        _writer.AppendBatch(_data.AsSpan());
        _counter = 2;
    }

    [IterationCleanup]
    public void ValidateAndClose()
    {
        try
        {
            if (_counter == 1)
            {
                BenchmarkData.Require(_store.TryGetValue(_data.Length - 1, out var value)
                    && value == _data[^1].Value, "Real-data store mismatch.");
            }
            else
            {
                BenchmarkData.Require(_writer.ObservationCount == _data.Length, "Real-data writer count mismatch.");
            }
        }
        finally
        {
            Dispose();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _writer?.Dispose();
            _store?.Dispose();
            _directory?.Dispose();
        }

        base.Dispose(disposing);
    }
}
