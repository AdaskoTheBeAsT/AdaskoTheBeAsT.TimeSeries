using System;
using System.Collections.Generic;
using BenchmarkDotNet.Attributes;

namespace AdaskoTheBeAsT.TimeSeries.Serialization.PerformanceTests;

public interface IBenchmarkMemTable : IDisposable
{
    int EntryCount { get; }
    long MaxSequenceNumber { get; }
    void AddValue(int index, DateTime date, decimal value, long sequence);
    void AddRevision(int index, in RevisionEntry revision, long sequence);
    bool TryGetLatestValue(int index, out decimal value);
    IReadOnlyList<RevisionEntry> GetRevisions(int index);
    IReadOnlyList<int> GetValueIndices();
    MemTableSnapshot CreateSnapshot();
}

internal sealed class LockedBenchmarkTable : IBenchmarkMemTable
{
    private readonly MemTable _table = new();
    public int EntryCount => _table.EntryCount;
    public long MaxSequenceNumber => _table.MaxSequenceNumber;
    public void AddValue(int index, DateTime date, decimal value, long sequence) => _table.AddValue(index, date, value, sequence);
    public void AddRevision(int index, in RevisionEntry revision, long sequence) => _table.AddRevision(index, in revision, sequence);
    public bool TryGetLatestValue(int index, out decimal value) => _table.TryGetLatestValue(index, out value);
    public IReadOnlyList<RevisionEntry> GetRevisions(int index) => _table.GetRevisions(index);
    public IReadOnlyList<int> GetValueIndices() => _table.GetValueIndices();
    public MemTableSnapshot CreateSnapshot() => _table.CreateSnapshot();
    public void Dispose() => _table.Dispose();
}

internal sealed class ImmutableBenchmarkTable : IBenchmarkMemTable
{
    private readonly LockFreeMemTable _table = new();
    public int EntryCount => _table.EntryCount;
    public long MaxSequenceNumber => _table.MaxSequenceNumber;
    public void AddValue(int index, DateTime date, decimal value, long sequence) => _table.AddValue(index, date, value, sequence);
    public void AddRevision(int index, in RevisionEntry revision, long sequence) => _table.AddRevision(index, in revision, sequence);
    public bool TryGetLatestValue(int index, out decimal value) => _table.TryGetLatestValue(index, out value);
    public IReadOnlyList<RevisionEntry> GetRevisions(int index) => _table.GetRevisions(index);
    public IReadOnlyList<int> GetValueIndices() => _table.GetValueIndices();
    public MemTableSnapshot CreateSnapshot() => _table.CreateSnapshot();
    public void Dispose() => _table.Dispose();
}

[MemoryDiagnoser]
[BenchmarkCategory("Baseline")]
public abstract class MemTableBenchmarkBase
{
#pragma warning disable CS8618 // Initialized in [GlobalSetup]
    protected IBenchmarkMemTable Table;
#pragma warning restore CS8618
    private int[] _indices = [];
    private int _addedEntries;
    private int _revisionIndex;

    [Params(1000, 10000, 100000)]
    public int ObservationCount { get; set; }

    protected abstract IBenchmarkMemTable CreateTable();

    [GlobalSetup]
    public void Setup()
    {
        _indices = BenchmarkData.LookupIndices(ObservationCount);
        Reset();
    }

    [IterationSetup(Targets = new[] { nameof(Insert1000), nameof(ChangedOverwrite1000),
        nameof(IdenticalOverwrite1000), nameof(AddRevisions1000) })]
    public void Reset()
    {
        Table?.Dispose();
        Table = CreateTable();
        for (var i = 0; i < ObservationCount; i++)
        {
            Table.AddValue(i, BenchmarkData.Epoch.AddSeconds(i), i, i + 1);
        }

        // Fixed revision population, independent of the value-tree size.
        for (var i = 0; i < 1000; i++)
        {
            var revision = new RevisionEntry(BenchmarkData.Epoch, BenchmarkData.Epoch.AddSeconds(i),
                null, RevisionKinds.None, i);
            Table.AddRevision(i % 100, in revision, ObservationCount + i + 1);
        }

        _addedEntries = 0;
        _revisionIndex = 0;
    }

    [Benchmark(OperationsPerInvoke = 1000)]
    public void Insert1000()
    {
        for (var i = 0; i < 1000; i++)
        {
            Table.AddValue(ObservationCount + i, BenchmarkData.Epoch.AddSeconds(ObservationCount + i),
                i, ObservationCount + 1001 + i);
        }

        _addedEntries = 1000;
    }

    [Benchmark(OperationsPerInvoke = 1000)]
    public void ChangedOverwrite1000()
    {
        for (var i = 0; i < 1000; i++)
        {
            Table.AddValue(i, BenchmarkData.Epoch.AddSeconds(i), i + 0.5m, ObservationCount + 1001 + i);
        }
    }

    [Benchmark(OperationsPerInvoke = 1000)]
    public void IdenticalOverwrite1000()
    {
        for (var i = 0; i < 1000; i++)
        {
            Table.AddValue(i, BenchmarkData.Epoch.AddSeconds(i), i, ObservationCount + 1001 + i);
        }
    }

    [Benchmark(OperationsPerInvoke = 1000)]
    public void AddRevisions1000()
    {
        for (var i = 0; i < 1000; i++)
        {
            var revision = new RevisionEntry(BenchmarkData.Epoch, BenchmarkData.Epoch.AddSeconds(1000 + i),
                null, RevisionKinds.None, i + 0.5m);
            Table.AddRevision(i % 100, in revision, ObservationCount + 1001 + i);
        }

        _addedEntries = 1000;
        _revisionIndex = 1;
    }

    [Benchmark(OperationsPerInvoke = 1000)]
    public decimal RandomReads1000()
    {
        decimal sum = 0;
        foreach (var index in _indices)
        {
            Table.TryGetLatestValue(index, out var value);
            sum += value;
        }

        return sum;
    }

    [Benchmark]
    public IReadOnlyList<RevisionEntry> GetRevisions() => Table.GetRevisions(50);

    [Benchmark]
    public MemTableSnapshot CreateSnapshot() => Table.CreateSnapshot();

    [Benchmark]
    public IReadOnlyList<int> GetValueIndices() => Table.GetValueIndices();

    [IterationCleanup(Targets = new[] { nameof(Insert1000), nameof(ChangedOverwrite1000),
        nameof(IdenticalOverwrite1000), nameof(AddRevisions1000) })]
    public void ValidateMutation()
    {
        BenchmarkData.Require(Table.EntryCount == ObservationCount + 1000 + _addedEntries, "MemTable workload drifted.");
        BenchmarkData.Require(Table.MaxSequenceNumber == ObservationCount + 2000, "Sequence number did not advance.");
        if (_revisionIndex != 0)
        {
            BenchmarkData.Require(Table.GetRevisions(50).Count == 20, "Revision workload drifted.");
        }
    }

    [GlobalCleanup]
    public void Cleanup() => Table.Dispose();
}
