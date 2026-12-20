using System;
using BenchmarkDotNet.Attributes;

namespace AdaskoTheBeAsT.TimeSeries.Serialization.PerformanceTests;

[MemoryDiagnoser]
[BenchmarkCategory("Baseline")]
public class CompactedStoreRecoveryBenchmarks : BenchmarkFixture
{
#pragma warning disable CS8618 // Initialized in [GlobalSetup]
    private BenchmarkDirectory _directory;
#pragma warning restore CS8618

    [Params(10000, 100000, 1000000)]
    public int ObservationCount { get; set; }

    [Params(false, true)]
    public bool Hmac { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _directory = new BenchmarkDirectory();
        // Seed persisted data directly so fixture setup does not dominate runs.
        BenchmarkData.WriteFile(_directory.File("history.atbt"), BenchmarkData.Observations(ObservationCount));
        using (var store = new TimeSeriesStore(_directory.File("history"), BenchmarkData.StoreOptions(hmac: Hmac)))
        {
            store.AppendBatch(BenchmarkData.Observations(100, ObservationCount).AsSpan());
            store.Flush();
            store.AppendBatch(BenchmarkData.Observations(100, ObservationCount + 100).AsSpan());
        }

        using var recovered = new TimeSeriesStore(_directory.File("history"), BenchmarkData.StoreOptions(hmac: Hmac));
        BenchmarkData.Require(recovered.TryGetValue(ObservationCount + 199, out var value)
            && value == ObservationCount + 199 && recovered.CurrentSequenceNumber == 201,
            "Compacted store recovery fixture mismatch.");
    }

    [Benchmark]
    public long RecoverCompactedStore()
    {
        using var store = new TimeSeriesStore(_directory.File("history"), BenchmarkData.StoreOptions(hmac: Hmac));
        return store.CurrentSequenceNumber;
    }

    [GlobalCleanup]
    public void Cleanup() => Dispose();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _directory?.Dispose();
        }

        base.Dispose(disposing);
    }
}
