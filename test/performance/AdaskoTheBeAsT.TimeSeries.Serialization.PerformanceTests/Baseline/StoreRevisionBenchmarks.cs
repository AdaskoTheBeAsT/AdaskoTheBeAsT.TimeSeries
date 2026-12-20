using System;
using System.Collections.Generic;
using BenchmarkDotNet.Attributes;

namespace AdaskoTheBeAsT.TimeSeries.Serialization.PerformanceTests;

[MemoryDiagnoser]
[BenchmarkCategory("Baseline")]
public class StoreRevisionBenchmarks : BenchmarkFixture
{
#pragma warning disable CS8618 // Initialized in [GlobalSetup] / [IterationSetup]
    private BenchmarkDirectory _directory;
    private TimeSeriesStore _store;
#pragma warning restore CS8618
    private RevisionEntry[] _history = [];

    [Params(10, 100, 1000)]
    public int RevisionCount { get; set; }

    [Params(false, true)]
    public bool Persisted { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _history = new RevisionEntry[RevisionCount];
        for (var i = 0; i < RevisionCount; i++)
        {
            _history[i] = new RevisionEntry(BenchmarkData.Epoch, BenchmarkData.Epoch.AddSeconds(i + 1),
                null, RevisionKinds.None, i);
        }

        Reset();
        if (Persisted)
        {
            _store.Flush();
        }

        ValidateHistory();
    }

    [IterationSetup(Target = nameof(FlushHistory))]
    public void Reset()
    {
        Dispose();
        _directory = new BenchmarkDirectory();
        _store = new TimeSeriesStore(_directory.File("history"), BenchmarkData.StoreOptions());
        _store.Append(BenchmarkData.Epoch, 0m);
        if (Persisted)
        {
            _store.Flush();
        }

        foreach (var revision in _history)
        {
            _store.AddRevision(0, in revision);
        }
    }

    [Benchmark]
    public IReadOnlyList<RevisionEntry> ReadHistory() => _store.GetRevisions(0);

    [Benchmark]
    public void FlushHistory() => _store.Flush();

    [IterationCleanup(Target = nameof(FlushHistory))]
    public void ValidateHistory()
    {
        var revisions = _store.GetRevisions(0);
        BenchmarkData.Require(revisions.Count == RevisionCount
            && revisions[0].Equals(_history[^1]) && revisions[^1].Equals(_history[0]),
            "Store revision history drifted or was lost.");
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
