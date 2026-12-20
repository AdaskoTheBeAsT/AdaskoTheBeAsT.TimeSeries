using System;
using BenchmarkDotNet.Attributes;

namespace AdaskoTheBeAsT.TimeSeries.Serialization.PerformanceTests;

[MemoryDiagnoser]
[BenchmarkCategory("Baseline")]
public class WriterGrowthBenchmarks : BenchmarkFixture
{
#pragma warning disable CS8618 // Initialized in [IterationSetup]
    private BenchmarkDirectory _directory;
    private TimeSeriesWriter _writer;
#pragma warning restore CS8618
    private (DateTime Date, decimal Value)[] _initial = [];
    private (DateTime Date, decimal Value)[] _append = [];

    [Params(10000, 100000, 1000000)]
    public int ObservationCount { get; set; }

    [Params(false, true)]
    public bool Grow { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _initial = BenchmarkData.Observations(ObservationCount);
        _append = BenchmarkData.Observations(1000, ObservationCount);
    }

    [IterationSetup]
    public void Reset()
    {
        _directory = new BenchmarkDirectory();
        _writer = new TimeSeriesWriter(_directory.File("run.atbt"), createNew: true,
            initialCapacity: ObservationCount + (Grow ? 0 : 1000),
            durabilityOptions: BenchmarkData.Durability(BenchmarkDurability.Buffered));
        _writer.AppendBatch(_initial.AsSpan());
    }

    [Benchmark]
    public void Append1000() => _writer.AppendBatch(_append.AsSpan());

    [IterationCleanup]
    public void ValidateAndClose()
    {
        _writer.Dispose();
        using (var reader = BenchmarkData.Reader(_directory.File("run.atbt")))
        {
            BenchmarkData.Require(reader.ObservationCount == ObservationCount + 1000
                && reader.GetAt(ObservationCount + 999).Value == ObservationCount + 999, "Growth data mismatch.");
        }

        _directory.Dispose();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _writer?.Dispose();
            _directory?.Dispose();
        }

        base.Dispose(disposing);
    }
}
