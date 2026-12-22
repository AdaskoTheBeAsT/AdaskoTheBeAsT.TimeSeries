using System;
using System.IO;
using System.Linq;
using AwesomeAssertions;
using Xunit;

namespace AdaskoTheBeAsT.TimeSeries.Serialization.UnitTests.Wal;

#pragma warning disable SCS0018, SEC0116 // Tests own every path in their isolated temporary directory.
public sealed class CompactionRecoveryTests : IDisposable
{
    private const string AtbtExtension = ".atbt";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), nameof(CompactionRecoveryTests), Guid.NewGuid().ToString("N"));

    public CompactionRecoveryTests()
    {
        Directory.CreateDirectory(_directory);
    }

    [Theory]
    [InlineData(0, false, false)]
    [InlineData(1, false, false)]
    [InlineData(2, false, false)]
    [InlineData(0, true, false)]
    [InlineData(1, true, false)]
    [InlineData(2, true, false)]
    [InlineData(0, false, true)]
    [InlineData(1, false, true)]
    [InlineData(2, false, true)]
    [InlineData(0, true, true)]
    [InlineData(1, true, true)]
    [InlineData(2, true, true)]
    public void InterruptedCompaction_ShouldRecoverMatchingPositionsAndHistory(int stage, bool persisted, bool protectedWal)
    {
        var path = Path.Combine(_directory, "interrupted");
        var options = CreateOptions(protectedWal);
        var date = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var revision = new RevisionEntry(date.AddDays(1), date.AddDays(4), embargoDate: null, RevisionKinds.None, 210m);
        long cutoff;
        using (var service = new CompactionService(path, options))
        {
            service.AddValue(0, date, 100m);
            service.AddValue(1, date.AddDays(1), 200m);
            service.AddRevision(1, in revision);
            if (persisted)
            {
                service.ForceCompaction();
            }

            service.AddValue(2, date.AddDays(2), 300m);
            service.Delete(0);
            cutoff = service.CurrentSequenceNumber;
            service.CompactionObserver = boundary =>
            {
                if ((int)boundary == stage)
                {
                    throw new IOException("Simulated interruption.");
                }
            };
            var act = service.ForceCompaction;
            act.Should().Throw<IOException>();
        }

        using (var recovered = new CompactionService(path, options))
        {
            recovered.CurrentSequenceNumber.Should().BeGreaterThanOrEqualTo(cutoff);
            var firstIndex = stage == 0 ? 1 : 0;
            recovered.TryGetLatestValue(firstIndex, out var value).Should().BeTrue();
            value.Should().Be(200m);
            recovered.GetRevisions(firstIndex).Should().ContainSingle().Which.Value.Should().Be(210m);
            recovered.ForceCompaction();
            recovered.TryGetLatestValue(0, out var first).Should().BeTrue();
            first.Should().Be(200m);
            recovered.TryGetLatestValue(1, out var second).Should().BeTrue();
            second.Should().Be(300m);
            recovered.TryGetLatestValue(2, out _).Should().BeFalse();
        }

        using var store = new TimeSeriesStore(path, options);
        store.Append(date.AddDays(3), 400m).Should().BeGreaterThan(cutoff);
        store.Flush();
        store.GetAll().Select(row => row.Value).Should().Equal(200m, 300m, 400m);
        store.GetRevisions(0).Should().ContainSingle();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(8)]
    [InlineData(57)]
    [InlineData(89)]
    [InlineData(124)]
    public void CorruptJournal_ShouldFailClosedAndReleaseWalHandle(int offset)
    {
        var path = Path.Combine(_directory, "corrupt");
        var options = CreateOptions();
        PublishOne(path, options);
        var record = File.ReadAllBytes(path + ".compaction");
        record[offset] ^= 0x40;
        File.WriteAllBytes(path + ".compaction", record);

        var act = () =>
        {
            using var service = new CompactionService(path, options);
        };
        act.Should().Throw<InvalidDataException>();

        using var wal = new WalFile(path + ".wal", syncOnWrite: false);
        wal.CurrentSequenceNumber.Should().BePositive();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void InterruptedCompaction_ShouldAllowLaterWritesWithoutReplayingOldPositions(int stage)
    {
        var path = Path.Combine(_directory, "continued");
        var options = CreateOptions();
        var date = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        using (var service = new CompactionService(path, options))
        {
            service.AddValue(0, date, 100m);
            service.AddValue(1, date.AddDays(1), 200m);
            service.ForceCompaction();
            service.Delete(0);
            service.AddValue(2, date.AddDays(2), 300m);
            service.CompactionObserver = boundary =>
            {
                if ((int)boundary == stage)
                {
                    throw new IOException("Simulated interruption.");
                }
            };
            var flush = service.ForceCompaction;
            flush.Should().Throw<IOException>();
            service.AddValue(stage == 0 ? 3 : 2, date.AddDays(3), 400m);
            service.CompactionObserver = null;
        }

        using var store = new TimeSeriesStore(path, options);
        store.Flush();
        store.GetAll().Select(row => row.Value).Should().Equal(200m, 300m, 400m);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TruncatedWal_ShouldRetainPayloadsAndIntegrityAcrossReopen(bool protectedWal)
    {
        var path = Path.Combine(_directory, "retained.wal");
        var options = new WalOptions { Integrity = CreateOptions(protectedWal).WalIntegrityOptions };
        var date = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        using (var wal = new WalFile(path, options))
        {
            wal.AppendValue(0, date, 100m);
            wal.AppendValue(1, date.AddDays(1), 200m);
            wal.WriteCheckpoint();
            wal.TruncateTo(2);
        }

        using var recovered = new WalFile(path, options);
        var entries = recovered.ReadFrom(0);
        entries.Select(entry => entry.Header.SequenceNumber).Should().Equal(2, 3);
        entries[0].Header.ObservationIndex.Should().Be(1);
        recovered.AppendDelete(1).Should().Be(4);
    }

    [Fact]
    public void WrongJournalProtector_ShouldFailEvenAfterWalCleanup()
    {
        var path = Path.Combine(_directory, "wrong-key");
        PublishOne(path, CreateOptions(protectedWal: true));
        var options = CreateOptions();
        options.WalIntegrityOptions = new WalIntegrityOptions
        {
            BlockProtector = new HmacSha256BlockProtector([9, 8, 7, 6]),
        };
        var act = () =>
        {
            using var service = new CompactionService(path, options);
        };
        act.Should().Throw<InvalidDataException>();

        using var recovered = new CompactionService(path, CreateOptions(protectedWal: true));
        recovered.TryGetLatestValue(0, out var value).Should().BeTrue();
        value.Should().Be(100m);
    }

    [Fact]
    public void PreparedTemporaryGeneration_ShouldContainCompleteValuesAndHistory()
    {
        var path = Path.Combine(_directory, "prepared");
        var date = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var revision = new RevisionEntry(date, date.AddDays(1), embargoDate: null, RevisionKinds.None, 150m);
        using var service = new CompactionService(path, CreateOptions());
        service.AddValue(0, date, 100m);
        service.AddRevision(0, in revision);
        var observed = false;
        service.CompactionObserver = stage =>
        {
            if (stage != CompactionStage.Prepared)
            {
                return;
            }

            var pending = Directory.GetFiles(_directory, "prepared.new.*.atbt").Should().ContainSingle().Which;
            using var source = new MemoryMappedByteSource(pending);
            using var reader = new TimeSeriesReader(source);
            reader.ObservationCount.Should().Be(1);
            reader.GetAt(0).Value.Should().Be(100m);
            reader.GetRevisions(date).Should().ContainSingle().Which.Value.Should().Be(150m);
            File.Exists(path + ".compaction").Should().BeTrue();
            File.Exists(path + AtbtExtension).Should().BeFalse();
            observed = true;
        };
        service.ForceCompaction();
        observed.Should().BeTrue();
    }

    [Theory]
    [InlineData(".compaction")]
    [InlineData(AtbtExtension)]
    public void MissingGenerationFileAfterCleanup_ShouldFailClosed(string extension)
    {
        var path = Path.Combine(_directory, "missing");
        PublishOne(path, CreateOptions());
        File.Delete(path + extension);
        var act = () =>
        {
            using var service = new CompactionService(path, CreateOptions());
        };
        act.Should().Throw<InvalidDataException>();
    }

    [Fact]
    public void UnexpectedOptimizedGeneration_ShouldFailClosed()
    {
        var path = Path.Combine(_directory, "mismatch");
        PublishOne(path, CreateOptions());
        var content = File.ReadAllBytes(path + AtbtExtension);
        content[^1] ^= 0x40;
        File.WriteAllBytes(path + AtbtExtension, content);
        var act = () =>
        {
            using var service = new CompactionService(path, CreateOptions());
        };
        act.Should().Throw<InvalidDataException>();
    }

    [Fact]
    public void EmptyTruncatedWal_ShouldPreserveSequenceFloorAcrossReopen()
    {
        var path = Path.Combine(_directory, "floor.wal");
        var date = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        using (var wal = new WalFile(path, syncOnWrite: false))
        {
            wal.AppendValue(0, date, 100m);
            wal.AppendValue(1, date.AddDays(1), 200m);
            wal.TruncateTo(3);
            wal.ReadFrom(0).Should().BeEmpty();
        }

        using var recovered = new WalFile(path, syncOnWrite: false);
        recovered.CurrentSequenceNumber.Should().Be(2);
        recovered.AppendValue(2, date.AddDays(2), 300m).Should().Be(3);
    }

    [Fact]
    public void PublicationFailure_ShouldRequireReopenWithoutDiscardingOldGeneration()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var path = Path.Combine(_directory, "blocked-publication");
        var options = CreateOptions();
        PublishOne(path, options);
        using (var service = new CompactionService(path, options))
        {
            service.Delete(0);
            using var source = new MemoryMappedByteSource(path + AtbtExtension);
            var flush = service.ForceCompaction;
            flush.Should().Throw<IOException>();
            var tryGetLatestValue = () => service.TryGetLatestValue(0, out _);
            tryGetLatestValue.Should().Throw<InvalidOperationException>();
            var addValue = () => service.AddValue(0, DateTime.UtcNow, 200m);
            addValue.Should().Throw<InvalidOperationException>();
        }

        using var recovered = new CompactionService(path, options);
        recovered.TryGetLatestValue(0, out _).Should().BeFalse();
        recovered.ForceCompaction();
    }

    public void Dispose()
    {
        Directory.Delete(_directory, recursive: true);
    }

    private static TimeSeriesOptions CreateOptions(bool protectedWal = false)
    {
        return new TimeSeriesOptions
        {
            EnableBackgroundCompaction = false,
            CompactOnClose = false,
            WalSyncOnWrite = true,
            WalIntegrityOptions = new WalIntegrityOptions
            {
                BlockProtector = protectedWal
                    ? new HmacSha256BlockProtector(new byte[] { 1, 2, 3, 4 })
                    : NoOpBlockProtector.Instance,
            },
        };
    }

    private static void PublishOne(string path, TimeSeriesOptions options)
    {
        using var service = new CompactionService(path, options);
        service.AddValue(0, new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc), 100m);
        service.ForceCompaction();
    }
}

#pragma warning restore SCS0018, SEC0116
