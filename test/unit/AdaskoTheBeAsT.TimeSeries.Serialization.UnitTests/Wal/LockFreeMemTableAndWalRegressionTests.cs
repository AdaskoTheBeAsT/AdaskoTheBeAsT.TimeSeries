using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Xunit;

namespace AdaskoTheBeAsT.TimeSeries.Serialization.UnitTests.Wal;

#pragma warning disable SCS0018, SEC0116 // Every test file lives in an owned temporary directory.
public sealed class LockFreeMemTableAndWalRegressionTests : IDisposable
{
    private static readonly DateTime BaseDate = new(2024, 6, 1, 0, 0, 0, DateTimeKind.Utc);
    private readonly string _directory = Path.Combine(Path.GetTempPath(), nameof(LockFreeMemTableAndWalRegressionTests), Guid.NewGuid().ToString("N"));

    public LockFreeMemTableAndWalRegressionTests()
    {
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public void WalFile_ChecksumDisabled_ShouldReopenCleanly()
    {
        var path = GetPath("no-checksum.wal");
        var options = new WalOptions
        {
            Durability = new DurabilityOptions
            {
                FlushPolicy = FlushPolicy.None,
                EnableFsync = false,
                UseWriteThrough = false,
            },
            Integrity = new WalIntegrityOptions
            {
                EnableChecksums = false,
                BlockProtector = NoOpBlockProtector.Instance,
            },
        };

        using (var wal = new WalFile(path, options))
        {
            wal.AppendValue(0, BaseDate, 100m);
            wal.AppendValue(1, BaseDate.AddDays(1), 200m);
        }

        // Reopen with EnableChecksums = false
        using (var reopened = new WalFile(path, options))
        {
            var entries = reopened.ReadFrom(0);
            entries.Should().HaveCount(2);
            reopened.CurrentSequenceNumber.Should().Be(2);
            reopened.AppendValue(2, BaseDate.AddDays(2), 300m).Should().Be(3);
        }

        // Reopen with default options (EnableChecksums = true) should still honor file header flags
        using var reopenedDefault = new WalFile(path, syncOnWrite: false);
        reopenedDefault.ReadFrom(0).Should().HaveCount(3);
    }

    [Fact]
    public void WalFile_ChecksumDisabledWithHmac_ShouldReopenCleanly()
    {
        var path = GetPath("no-checksum-hmac.wal");
        var key = RandomNumberGenerator.GetBytes(32);
        var options = new WalOptions
        {
            Durability = new DurabilityOptions
            {
                FlushPolicy = FlushPolicy.None,
                EnableFsync = false,
                UseWriteThrough = false,
            },
            Integrity = new WalIntegrityOptions
            {
                EnableChecksums = false,
                BlockProtector = new HmacSha256BlockProtector(key, tagLength: 16),
            },
        };

        using (var wal = new WalFile(path, options))
        {
            wal.AppendValue(0, BaseDate, 42m);
        }

        var reopenWithDefaultChecksumFlag = new WalOptions
        {
            Durability = options.Durability.Clone(),
            Integrity = new WalIntegrityOptions
            {
                EnableChecksums = true,
                BlockProtector = new HmacSha256BlockProtector(key, tagLength: 16),
            },
        };

        using var reopened = new WalFile(path, reopenWithDefaultChecksumFlag);
        reopened.ReadFrom(0).Should().ContainSingle();
    }

    [Fact]
    public void WalFile_BatchFlushPolicy_ShouldFlushOnZeroIntervalAndOnDispose()
    {
        var zeroIntervalPath = GetPath("batch-zero.wal");
        var flushesObserved = 0;
        var zeroOptions = new WalOptions
        {
            Durability = new DurabilityOptions
            {
                FlushPolicy = FlushPolicy.Batch,
                FlushInterval = TimeSpan.Zero,
                EnableFsync = false,
                UseWriteThrough = false,
            },
            Integrity = WalIntegrityOptions.Default,
        };

        using (var wal = new WalFile(zeroIntervalPath, zeroOptions))
        {
            wal.WriteObserver = stage =>
            {
                if (stage == WalWriteStage.AfterFlush)
                {
                    flushesObserved++;
                }
            };

            wal.AppendValue(0, BaseDate, 10m);
            wal.AppendValue(1, BaseDate.AddDays(1), 20m);
        }

        flushesObserved.Should().Be(2);

        var longIntervalPath = GetPath("batch-long.wal");
        var longOptions = new WalOptions
        {
            Durability = new DurabilityOptions
            {
                FlushPolicy = FlushPolicy.Batch,
                FlushInterval = TimeSpan.FromHours(1),
                EnableFsync = true,
                UseWriteThrough = false,
            },
            Integrity = WalIntegrityOptions.Default,
        };

        using (var wal = new WalFile(longIntervalPath, longOptions))
        {
            wal.AppendValue(0, BaseDate, 10m);
            wal.AppendValue(1, BaseDate.AddDays(1), 20m);
        }

        using var reopened = new WalFile(longIntervalPath, syncOnWrite: false);
        reopened.ReadFrom(0).Should().HaveCount(2);
    }

    [Fact]
    public void Options_StaticFactoriesAndWalSyncOnWrite_ShouldNotShareMutableStateOrIgnoreFlag()
    {
        // Mutating Default/HighThroughput/HighDurability must not affect subsequent reads.
        var defaultOpts = TimeSeriesOptions.Default;
        defaultOpts.WalSyncOnWrite = false;
        defaultOpts.WalDurabilityOptions.EnableFsync = false;

        TimeSeriesOptions.Default.WalSyncOnWrite.Should().BeTrue();
        TimeSeriesOptions.Default.WalDurabilityOptions.EnableFsync.Should().BeTrue();
        DurabilityOptions.Default.EnableFsync.Should().BeTrue();

        var highThroughput = TimeSeriesOptions.HighThroughput;
        highThroughput.MemTableMaxEntries = 1;
        TimeSeriesOptions.HighThroughput.MemTableMaxEntries.Should().Be(50_000);

        var walDefaults = WalOptions.Default;
        walDefaults.Integrity.EnableChecksums = false;
        WalOptions.Default.Integrity.EnableChecksums.Should().BeTrue();
        WalIntegrityOptions.Default.EnableChecksums.Should().BeTrue();

        // Setting WalSyncOnWrite = false must propagate to WalDurabilityOptions when not explicitly overridden.
        var asyncOptions = new TimeSeriesOptions { WalSyncOnWrite = false };
        asyncOptions.WalDurabilityOptions.FlushPolicy.Should().Be(FlushPolicy.None);
        asyncOptions.WalDurabilityOptions.EnableFsync.Should().BeFalse();
        asyncOptions.WalDurabilityOptions.UseWriteThrough.Should().BeFalse();

        // Explicit WalDurabilityOptions must win regardless of property assignment order.
        var explicitCustom = new DurabilityOptions
        {
            FlushPolicy = FlushPolicy.Batch,
            FlushInterval = TimeSpan.FromMilliseconds(25),
            EnableFsync = true,
            UseWriteThrough = false,
        };

        var order1 = new TimeSeriesOptions
        {
            WalDurabilityOptions = explicitCustom,
            WalSyncOnWrite = false,
        };
        order1.WalDurabilityOptions.FlushPolicy.Should().Be(FlushPolicy.Batch);
        order1.WalDurabilityOptions.EnableFsync.Should().BeTrue();

        var order2 = new TimeSeriesOptions
        {
            WalSyncOnWrite = false,
            WalDurabilityOptions = explicitCustom,
        };
        order2.WalDurabilityOptions.FlushPolicy.Should().Be(FlushPolicy.Batch);
        order2.WalDurabilityOptions.EnableFsync.Should().BeTrue();
    }

    [Fact]
    public void MemTable_MarkDeleted_ShouldClearRevisionsAndAdjustCounts()
    {
        using var memTable = new MemTable();
        var rev = new RevisionEntry(BaseDate, BaseDate.AddHours(1), embargoDate: null, RevisionKinds.None, 99m);

        memTable.AddValue(0, BaseDate, 100m, sequenceNumber: 1);
        memTable.AddRevision(0, in rev, sequenceNumber: 2);
        memTable.EntryCount.Should().Be(2);

        memTable.MarkDeleted(0, sequenceNumber: 3);
        memTable.TryGetLatestValue(0, out _).Should().BeFalse();
        memTable.GetRevisions(0).Should().BeEmpty();
        memTable.EntryCount.Should().Be(0);
        memTable.MemoryUsage.Should().Be(0);

        memTable.AddValue(0, BaseDate.AddDays(1), 200m, sequenceNumber: 4);
        memTable.GetRevisions(0).Should().BeEmpty();
        memTable.EntryCount.Should().Be(1);
    }

    [Fact]
    public void LockFreeMemTable_BasicOperationsAndDeleteClearingRevisions_ShouldMatchMemTable()
    {
        using var table = new LockFreeMemTable();
        var rev1 = new RevisionEntry(BaseDate, BaseDate.AddHours(1), embargoDate: null, RevisionKinds.None, 110m);
        var rev2 = new RevisionEntry(BaseDate, BaseDate.AddHours(2), embargoDate: null, RevisionKinds.None, 120m);

        table.AddValue(0, BaseDate, 100m, sequenceNumber: 1);
        table.AddRevision(0, in rev1, sequenceNumber: 2);
        table.AddRevision(0, in rev2, sequenceNumber: 3);

        table.TryGetLatestValueWithDate(0, out var date, out var value).Should().BeTrue();
        date.Should().Be(BaseDate);
        value.Should().Be(100m);
        table.GetRevisions(0).Select(r => r.Value).Should().Equal(120m, 110m);
        table.EntryCount.Should().Be(3);

        table.MarkDeleted(0, sequenceNumber: 4);
        table.IsDeleted(0).Should().BeTrue();
        table.TryGetLatestValue(0, out _).Should().BeFalse();
        table.GetRevisions(0).Should().BeEmpty();
        table.EntryCount.Should().Be(0);
        table.MemoryUsage.Should().Be(0);

        table.AddValue(0, BaseDate.AddDays(1), 250m, sequenceNumber: 5);
        table.IsDeleted(0).Should().BeFalse();
        table.GetRevisions(0).Should().BeEmpty();
        table.MaxSequenceNumber.Should().Be(5);

        table.Clear();
        table.EntryCount.Should().Be(0);
        table.MemoryUsage.Should().Be(0);
        table.GetValueIndices().Should().BeEmpty();
        table.MaxSequenceNumber.Should().Be(5);
    }

    [Fact]
    public async Task LockFreeMemTable_ConcurrentMutationsAndSnapshots_ShouldAlwaysBeLinearizableAsync()
    {
        var token = TestContext.Current.CancellationToken;
        long seq = 0;

        using var table = new LockFreeMemTable();
        var tasks = new Task[5];
        for (var w = 0; w < 4; w++)
        {
            var workerId = w;
            tasks[w] = Task.Run(
                () =>
                {
                    for (var i = 0; i < 400; i++)
                    {
                        var key = (workerId * 16) + (i % 16);
                        var nextSeq = Interlocked.Increment(ref seq);
                        if (i % 3 == 0)
                        {
                            table.MarkDeleted(key, nextSeq);
                        }
                        else
                        {
                            table.AddValue(key, BaseDate.AddMinutes(i), i, nextSeq);
                        }
                    }
                },
                token);
        }

        tasks[4] = Task.Run(
            () =>
            {
                long previousMaxSeq = 0;
                for (var i = 0; i < 600; i++)
                {
                    var snapshot = table.CreateSnapshot();
                    snapshot.MaxSequenceNumber.Should().BeGreaterThanOrEqualTo(previousMaxSeq);
                    previousMaxSeq = snapshot.MaxSequenceNumber;

                    // No key may appear simultaneously in Values and DeletedIndices in any snapshot.
                    foreach (var deletedKey in snapshot.DeletedIndices)
                    {
                        snapshot.Values.Should().NotContainKey(deletedKey);
                        snapshot.Revisions.Should().NotContainKey(deletedKey);
                    }
                }
            },
            token);

        await Task.WhenAll(tasks);
    }

    [Fact]
    public async Task CompactionService_ZeroCheckInterval_ShouldNotCrashOrHangBackgroundLoopAsync()
    {
        var basePath = GetPath("zero-interval");
        var options = new TimeSeriesOptions
        {
            EnableBackgroundCompaction = true,
            CompactionCheckInterval = TimeSpan.Zero,
            CompactOnClose = false,
            WalSyncOnWrite = false,
            MemTableMaxEntries = 2,
        };

        using var service = new CompactionService(basePath, options);
        service.AddValue(0, BaseDate, 10m);
        service.AddValue(1, BaseDate.AddDays(1), 20m);

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!File.Exists(basePath + ".atbt") && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        File.Exists(basePath + ".atbt").Should().BeTrue();
        service.TryGetLatestValue(1, out var value).Should().BeTrue();
        value.Should().Be(20m);
    }

    private string GetPath(string name) => Path.Combine(_directory, name);
}
#pragma warning restore SCS0018, SEC0116
