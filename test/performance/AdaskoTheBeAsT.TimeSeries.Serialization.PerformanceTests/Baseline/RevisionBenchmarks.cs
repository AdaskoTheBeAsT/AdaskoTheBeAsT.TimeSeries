using System;
using System.Collections.Generic;
using BenchmarkDotNet.Attributes;

namespace AdaskoTheBeAsT.TimeSeries.Serialization.PerformanceTests;

[MemoryDiagnoser]
[BenchmarkCategory("Baseline")]
public class RevisionBenchmarks : BenchmarkFixture
{
#pragma warning disable CS8618 // Initialized in [GlobalSetup]
    private BenchmarkDirectory _directory;
    private MemTable _table;
    private TimeSeriesReader _reader;
    private TimeSeriesWriter _writer;
#pragma warning restore CS8618
    private RevisionEntry[] _revisions = [];

    [Params(10, 100, 1000)]
    public int RevisionCount { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _directory = new BenchmarkDirectory();
        _table = new MemTable();
        _revisions = new RevisionEntry[RevisionCount];
        using (var writer = new TimeSeriesWriter(_directory.File("history.atbt"), createNew: true,
            durabilityOptions: BenchmarkData.Durability(BenchmarkDurability.Buffered)))
        {
            writer.Append(BenchmarkData.Epoch, 0);
            for (var i = 0; i < RevisionCount; i++)
            {
                // Deliberately non-monotonic timestamps to exercise sorting.
                var revision = new RevisionEntry(BenchmarkData.Epoch, BenchmarkData.Epoch.AddSeconds(RevisionCount - i),
                    null, RevisionKinds.None, i);
                _revisions[i] = revision;
                _table.AddRevision(0, in revision, i + 1);
                writer.AddRevision(BenchmarkData.Epoch, in revision);
            }
        }

        _reader = BenchmarkData.Reader(_directory.File("history.atbt"));
        BenchmarkData.Require(_reader.GetRevisions(BenchmarkData.Epoch).Length == RevisionCount, "Revision fixture mismatch.");
    }

    [IterationSetup(Target = nameof(FlushRevisions))]
    public void ResetWriter()
    {
        _writer = new TimeSeriesWriter(_directory.File("run.atbt"), createNew: true,
            durabilityOptions: BenchmarkData.Durability(BenchmarkDurability.Buffered));
        _writer.Append(BenchmarkData.Epoch, 0);
        _writer.AddRevisions(BenchmarkData.Epoch, _revisions.AsSpan());
    }

    [Benchmark]
    public IReadOnlyList<RevisionEntry> MemoryRevisions() => _table.GetRevisions(0);

    [Benchmark]
    public RevisionEntry[] FileRevisions() => _reader.GetRevisions(BenchmarkData.Epoch);

    [Benchmark]
    public void FlushRevisions() => _writer.Flush();

    [IterationCleanup(Target = nameof(FlushRevisions))]
    public void CloseWriter()
    {
        _writer.Dispose();
        using var reader = BenchmarkData.Reader(_directory.File("run.atbt"));
        BenchmarkData.Require(reader.GetRevisions(BenchmarkData.Epoch).Length == RevisionCount, "Revision write mismatch.");
    }

    [GlobalCleanup]
    public void Cleanup() => Dispose();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _writer?.Dispose();
            _reader?.Dispose();
            _table?.Dispose();
            _directory?.Dispose();
        }

        base.Dispose(disposing);
    }
}
