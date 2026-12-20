using System;
using System.IO;
using BenchmarkDotNet.Attributes;

namespace AdaskoTheBeAsT.TimeSeries.Serialization.PerformanceTests;

[MemoryDiagnoser]
[BenchmarkCategory("Baseline")]
public class WalBenchmarks : BenchmarkFixture
{
#pragma warning disable CS8618 // Initialized in [GlobalSetup] / [IterationSetup]
    private BenchmarkDirectory _directory;
    private WalFile _wal;
#pragma warning restore CS8618

    [Params(BenchmarkDurability.Buffered, BenchmarkDurability.Fsync, BenchmarkDurability.WriteThrough)]
    public BenchmarkDurability Durability { get; set; }

    [Params(false, true)]
    public bool Hmac { get; set; }

    [IterationSetup]
    public void Setup()
    {
        _directory = new BenchmarkDirectory();
        _wal = new WalFile(_directory.File("run.wal"), BenchmarkData.WalOptions(Durability, Hmac));
    }

    [Benchmark(OperationsPerInvoke = 100)]
    public void AppendValues100()
    {
        for (var i = 0; i < 100; i++)
        {
            _wal.AppendValue(i, BenchmarkData.Epoch.AddSeconds(i), i);
        }
    }

    [Benchmark(OperationsPerInvoke = 100)]
    public void AppendRevisions100()
    {
        for (var i = 0; i < 100; i++)
        {
            var revision = new RevisionEntry(BenchmarkData.Epoch, BenchmarkData.Epoch.AddSeconds(i),
                null, RevisionKinds.None, i);
            _wal.AppendRevision(i, in revision);
        }
    }

    [IterationCleanup]
    public void Cleanup()
    {
        try
        {
            BenchmarkData.Require(_wal.CurrentSequenceNumber == 100 && _wal.ReadFrom(1).Count == 100,
                "WAL count or integrity mismatch.");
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
            _wal?.Dispose();
            _directory?.Dispose();
        }

        base.Dispose(disposing);
    }
}

[MemoryDiagnoser]
[BenchmarkCategory("Baseline")]
public class WalRecoveryBenchmarks : BenchmarkFixture
{
#pragma warning disable CS8618 // Initialized in [GlobalSetup]
    private BenchmarkDirectory _directory;
#pragma warning restore CS8618

    [Params(10000, 100000, 1000000)]
    public int RecordCount { get; set; }

    [Params(false, true)]
    public bool Hmac { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _directory = new BenchmarkDirectory();
        using (var wal = new WalFile(_directory.File("history.wal"), BenchmarkData.WalOptions(hmac: Hmac)))
        {
            for (var i = 0; i < RecordCount; i++)
            {
                wal.AppendValue(i, BenchmarkData.Epoch.AddSeconds(i), i);
            }
        }

        using var store = new TimeSeriesStore(_directory.File("history"), BenchmarkData.StoreOptions(hmac: Hmac));
        BenchmarkData.Require(store.TryGetValue(RecordCount - 1, out var value)
            && value == RecordCount - 1, "Recovery fixture mismatch.");
    }

    [Benchmark]
    public long OpenWal()
    {
        using var wal = new WalFile(_directory.File("history.wal"), BenchmarkData.WalOptions(hmac: Hmac));
        return wal.CurrentSequenceNumber;
    }

    [Benchmark]
    public long RecoverStore()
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

[MemoryDiagnoser]
[BenchmarkCategory("Baseline")]
public class WalTruncationBenchmarks : BenchmarkFixture
{
#pragma warning disable CS8618 // Initialized in [GlobalSetup] / [IterationSetup]
    private BenchmarkDirectory _directory;
    private WalFile _wal;
#pragma warning restore CS8618

    [Params(10000, 100000, 1000000)]
    public int RecordCount { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _directory = new BenchmarkDirectory();
        using var wal = new WalFile(_directory.File("template.wal"), BenchmarkData.WalOptions());
        for (var i = 0; i < RecordCount; i++)
        {
            wal.AppendValue(i, BenchmarkData.Epoch.AddSeconds(i), i);
        }
    }

    [IterationSetup]
    public void Reset()
    {
        File.Copy(_directory.File("template.wal"), _directory.File("run.wal"), overwrite: true);
        _wal = new WalFile(_directory.File("run.wal"), BenchmarkData.WalOptions());
    }

    [Benchmark]
    public void TruncateKeep100() => _wal.TruncateTo(RecordCount - 99);

    [IterationCleanup]
    public void ValidateAndClose()
    {
        try
        {
            var entries = _wal.ReadFrom(0);
            BenchmarkData.Require(entries.Count == 100 && entries[0].Header.SequenceNumber == RecordCount - 99
                && entries[^1].Header.SequenceNumber == RecordCount, "WAL truncation mismatch.");
        }
        finally
        {
            _wal.Dispose();
        }
    }

    [GlobalCleanup]
    public void Cleanup() => Dispose();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _wal?.Dispose();
            _directory?.Dispose();
        }

        base.Dispose(disposing);
    }
}
