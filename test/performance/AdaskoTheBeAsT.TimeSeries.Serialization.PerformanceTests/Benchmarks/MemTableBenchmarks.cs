using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BenchmarkDotNet.Attributes;

namespace AdaskoTheBeAsT.TimeSeries.Serialization.PerformanceTests;

/// <summary>
/// Benchmarks for MemTable read/write operations to compare lock-based vs lock-free implementations.
/// </summary>
[MemoryDiagnoser]
[RankColumn]
public class MemTableBenchmarks : IDisposable
{
    private MemTable _memTable = null!;
    private readonly DateTime _baseDate = new(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    [Params(10000)]
    public int ObservationCount { get; set; }

    [Params(100000)]
    public int RevisionCount { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _memTable = new MemTable();

        // Pre-populate with 10k observations
        for (var i = 0; i < ObservationCount; i++)
        {
            _memTable.AddValue(i, _baseDate.AddDays(i), i * 1.5m, i);
        }

        // Pre-populate with 100k revisions (10 revisions per observation)
        var revisionsPerObs = RevisionCount / ObservationCount;
        for (var obs = 0; obs < ObservationCount; obs++)
        {
            for (var rev = 0; rev < revisionsPerObs; rev++)
            {
                var revision = new RevisionEntry(
                    releaseDate: _baseDate.AddDays(obs).AddHours(rev + 1),
                    revisionDate: _baseDate.AddDays(obs).AddHours(rev),
                    embargoDate: null,
                    flags: RevisionKinds.None,
                    value: obs * 1.5m + rev * 0.1m);
                _memTable.AddRevision(obs, in revision, ObservationCount + (obs * revisionsPerObs) + rev);
            }
        }
    }

    // ============= Single Write Benchmarks =============
    [Benchmark(Baseline = true)]
    public void AddValue_Single()
    {
        _memTable.AddValue(ObservationCount + 1, _baseDate, 100.0m, RevisionCount + ObservationCount + 1);
    }

    [Benchmark]
    public void AddValue_1000Writes()
    {
        for (var i = 0; i < 1000; i++)
        {
            _memTable.AddValue(ObservationCount + i + 100, _baseDate.AddDays(i), i * 1.5m, RevisionCount + ObservationCount + i + 100);
        }
    }

    [Benchmark]
    public void AddRevision_1000Writes()
    {
        for (var i = 0; i < 1000; i++)
        {
            var revision = new RevisionEntry(
                releaseDate: _baseDate.AddDays(i + 1),
                revisionDate: _baseDate.AddDays(i),
                embargoDate: null,
                flags: RevisionKinds.None,
                value: i * 1.5m);
            _memTable.AddRevision(i % ObservationCount, in revision, RevisionCount + ObservationCount + 10000 + i);
        }
    }

    // ============= Single Read Benchmarks =============
    [Benchmark]
    public bool TryGetLatestValue_Single()
    {
        return _memTable.TryGetLatestValue(ObservationCount / 2, out _);
    }

    [Benchmark]
    public bool TryGetLatestValue_1000Reads()
    {
        var found = false;
        for (var i = 0; i < 1000; i++)
        {
            found = _memTable.TryGetLatestValue(i % ObservationCount, out _);
        }

        return found;
    }

    [Benchmark]
    public bool TryGetLatestValueWithDate_Single()
    {
        return _memTable.TryGetLatestValueWithDate(ObservationCount / 2, out _, out _);
    }

    [Benchmark]
    public IReadOnlyList<RevisionEntry> GetRevisions_Single()
    {
        return _memTable.GetRevisions(ObservationCount / 2);
    }

    // ============= Concurrent Read/Write Benchmarks =============
    [Benchmark]
    public void ConcurrentReads_4Threads()
    {
        Parallel.For(0, 4, threadId =>
        {
            for (var i = 0; i < 1000; i++)
            {
                _memTable.TryGetLatestValue(i % ObservationCount, out var val);
            }
        });
    }

    [Benchmark]
    public void ConcurrentWrites_4Threads()
    {
        Parallel.For(0, 4, threadId =>
        {
            var baseIndex = ObservationCount + 10000 + (threadId * 1000);
            for (var i = 0; i < 1000; i++)
            {
                _memTable.AddValue(baseIndex + i, _baseDate.AddDays(i), i * 1.5m, baseIndex + i);
            }
        });
    }

    [Benchmark]
    public void ConcurrentMixedReadWrite_4Threads()
    {
        Parallel.For(0, 4, threadId =>
        {
            if (threadId % 2 == 0)
            {
                // Reader threads
                for (var i = 0; i < 1000; i++)
                {
                    _memTable.TryGetLatestValue(i % ObservationCount, out var val);
                }
            }
            else
            {
                // Writer threads
                var baseIndex = ObservationCount + 20000 + (threadId * 1000);
                for (var i = 0; i < 1000; i++)
                {
                    _memTable.AddValue(baseIndex + i, _baseDate.AddDays(i), i * 1.5m, baseIndex + i);
                }
            }
        });
    }

    [Benchmark]
    public void ConcurrentMixedReadWrite_8Threads()
    {
        Parallel.For(0, 8, threadId =>
        {
            if (threadId % 2 == 0)
            {
                // Reader threads (4 readers)
                for (var i = 0; i < 1000; i++)
                {
                    _memTable.TryGetLatestValue(i % ObservationCount, out var val);
                }
            }
            else
            {
                // Writer threads (4 writers)
                var baseIndex = ObservationCount + 30000 + (threadId * 1000);
                for (var i = 0; i < 1000; i++)
                {
                    _memTable.AddValue(baseIndex + i, _baseDate.AddDays(i), i * 1.5m, baseIndex + i);
                }
            }
        });
    }

    // ============= Snapshot Benchmarks =============
    [Benchmark]
    public MemTableSnapshot CreateSnapshot()
    {
        return _memTable.CreateSnapshot();
    }

    // ============= Index Retrieval Benchmarks =============
    [Benchmark]
    public int GetValueIndices()
    {
        return _memTable.GetValueIndices().Count;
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
            _memTable?.Dispose();
        }
    }
}
