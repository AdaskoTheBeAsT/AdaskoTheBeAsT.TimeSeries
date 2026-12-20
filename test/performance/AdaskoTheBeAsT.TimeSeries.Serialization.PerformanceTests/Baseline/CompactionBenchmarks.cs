using System;
using System.IO;
using BenchmarkDotNet.Attributes;

namespace AdaskoTheBeAsT.TimeSeries.Serialization.PerformanceTests;

[MemoryDiagnoser]
[BenchmarkCategory("Baseline")]
public class CompactionBenchmarks : BenchmarkFixture
{
#pragma warning disable CS8618 // Initialized in [GlobalSetup] / [IterationSetup]
    private BenchmarkDirectory _directory;
    private TimeSeriesStore _store;
#pragma warning restore CS8618

    [Params(10000, 100000, 1000000)]
    public int ObservationCount { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _directory = new BenchmarkDirectory();
        BenchmarkData.WriteFile(_directory.File("template.atbt"), BenchmarkData.Observations(ObservationCount));
    }

    [IterationSetup]
    public void Reset()
    {
        File.Copy(_directory.File("template.atbt"), _directory.File("run.atbt"), overwrite: true);
        var wal = _directory.File("run.wal");
        if (File.Exists(wal))
        {
            File.Delete(wal);
        }

        // Reset the complete generation, not just its ATBT and WAL files.
        File.Delete(_directory.File("run.compaction"));
        _store = new TimeSeriesStore(_directory.File("run"), BenchmarkData.StoreOptions());
        _store.AppendBatch(BenchmarkData.Observations(100, ObservationCount).AsSpan());
    }

    [Benchmark]
    public void Compact100NewValues() => _store.Flush();

    [IterationCleanup]
    public void ValidateAndClose()
    {
        try
        {
            using var reader = BenchmarkData.Reader(_directory.File("run.atbt"));
            BenchmarkData.Require(reader.ObservationCount == ObservationCount + 100
                && reader.GetAt(ObservationCount + 99).Value == ObservationCount + 99, "Compaction result mismatch.");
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
