using System;
using System.Buffers;
using System.IO;
using System.Runtime.InteropServices;
using AwesomeAssertions;
using Xunit;

namespace AdaskoTheBeAsT.TimeSeries.Serialization.UnitTests.IO;

#pragma warning disable S6640, SCS0018, SEC0116 // Test validates unsafe byte-source pointers in an owned temporary directory.
public sealed class CorrectnessRegressionTests : IDisposable
{
    private static readonly DateTime BaseDate = new(2024, 6, 1, 0, 0, 0, DateTimeKind.Utc);
    private readonly string _directory = Path.Combine(Path.GetTempPath(), nameof(CorrectnessRegressionTests), Guid.NewGuid().ToString("N"));

    public CorrectnessRegressionTests()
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
    public void TimeSeriesReader_GetRange_OnEmptyFile_ShouldReturnEmptyWithoutThrowing()
    {
        var path = GetPath("empty.atbt");
        using (var writer = new TimeSeriesWriter(path, createNew: true, initialCapacity: 10, durabilityOptions: FastDurability()))
        {
            writer.Flush();
        }

        using var reader = OpenReader(path);
        reader.ObservationCount.Should().Be(0);
        reader.GetRange(BaseDate, BaseDate.AddDays(1)).Should().BeEmpty();

        Span<ValueEntry> destination = stackalloc ValueEntry[4];
        reader.GetRange(BaseDate, BaseDate.AddDays(1), destination, out var written);
        written.Should().Be(0);
        reader.FindIndex(BaseDate).Should().Be(-1);
    }

    [Fact]
    public void TimeSeriesReader_GetRange_BeforeFirstObservation_ShouldReturnEmpty()
    {
        var path = GetPath("before-first.atbt");
        using (var writer = new TimeSeriesWriter(path, createNew: true, initialCapacity: 10, durabilityOptions: FastDurability()))
        {
            writer.Append(BaseDate, 100m);
            writer.Append(BaseDate.AddDays(1), 200m);
            writer.Append(BaseDate.AddDays(2), 300m);
        }

        using var reader = OpenReader(path);
        var earlierStart = BaseDate.AddDays(-10);
        var earlierEnd = BaseDate.AddDays(-1);

        reader.GetRange(earlierStart, earlierEnd).Should().BeEmpty();

        Span<ValueEntry> destination = stackalloc ValueEntry[4];
        reader.GetRange(earlierStart, earlierEnd, destination, out var written);
        written.Should().Be(0);

        // Reversed range and MaxValue upper bound edge cases.
        reader.GetRange(BaseDate.AddDays(2), BaseDate).Should().BeEmpty();
        reader.GetRange(BaseDate.AddDays(1), DateTime.MaxValue).Should().HaveCount(2);
    }

    [Fact]
    public void TimeSeriesReader_ZeroAndNegativeLastCounts_ShouldNotThrow()
    {
        var path = GetPath("last-counts.atbt");
        using (var writer = new TimeSeriesWriter(path, createNew: true, initialCapacity: 10, durabilityOptions: FastDurability()))
        {
            writer.Append(BaseDate, 100m);
        }

        using var reader = OpenReader(path);
        var visited = 0;
        reader.ForEachLast(0, (_, _) => visited++);
        reader.ForEachLast(-5, (_, _) => visited++);
        visited.Should().Be(0);

        var enumerated = 0;
        foreach (var _ in reader.EnumerateLastValues(0))
        {
            enumerated++;
        }

        foreach (var _ in reader.EnumerateLastValues(-3))
        {
            enumerated++;
        }

        enumerated.Should().Be(0);
    }

    [Fact]
    public void PinnedMemoryByteSource_DisposeWithoutExplicitRelease_ShouldUnpinMemory()
    {
        using var manager = new TrackingMemoryManager(new byte[128]);
        using (var source = new PinnedMemoryByteSource(manager.Memory))
        {
            unsafe
            {
                var ptr = source.AcquirePointer();
                (ptr != null).Should().BeTrue();
            }

            manager.PinCount.Should().Be(1);
            manager.UnpinCount.Should().Be(0);
        }

        manager.UnpinCount.Should().Be(1);
    }

    [Fact]
    public void MemoryMappedByteSource_DisposeAfterAcquireAndEmptyFileFailure_ShouldNotLeakHandles()
    {
        var validPath = GetPath("mmap-valid.atbt");
        using (var writer = new TimeSeriesWriter(validPath, createNew: true, initialCapacity: 4, durabilityOptions: FastDurability()))
        {
            writer.Append(BaseDate, 42m);
        }

        using (var source = new MemoryMappedByteSource(validPath))
        {
            unsafe
            {
                var ptr = source.AcquirePointer();
                (ptr != null).Should().BeTrue();
            }
        }

        // File must be immediately deletable if the mapping view pointer and handles were properly released.
        File.Delete(validPath);
        File.Exists(validPath).Should().BeFalse();

        var emptyPath = GetPath("mmap-empty.atbt");
        File.WriteAllBytes(emptyPath, []);
        var act = () =>
        {
            using var source = new MemoryMappedByteSource(emptyPath);
        };
        act.Should().Throw<ArgumentException>();

        // Stream handle must not leak on constructor failure.
        File.Delete(emptyPath);
        File.Exists(emptyPath).Should().BeFalse();
    }

    [Fact]
    public void AtbtDataView_TooSmallPayloadWithOwnsSource_ShouldDisposeOwnedSource()
    {
        using var spySource = new SpyByteSource(new byte[16]);
        var act = () =>
        {
            using var view = new AtbtDataView(spySource, ownsSource: true);
        };
        act.Should().Throw<InvalidDataException>();

        spySource.Disposed.Should().BeTrue();
    }

    [Fact]
    public void AtbtDataView_MalformedOffsetsAndCounts_ShouldThrowInvalidDataException()
    {
        var validBytes = CreateValidAtbtBytes(withRevisions: true);

        // 1. Out-of-bounds FooterOffset
        var badFooterOffset = (byte[])validBytes.Clone();
        var header = MemoryMarshal.Read<AtbtHeader>(badFooterOffset);
        var patchedHeader = new AtbtHeader(
            header.Flags,
            header.MetadataOffset,
            header.IndexOffset,
            header.ValuesOffset,
            footerOffset: validBytes.Length + 100,
            header.MetadataLength,
            header.IndexEntrySize,
            header.ValueEntrySize,
            header.RevisionsOffset);
        MemoryMarshal.Write(badFooterOffset, in patchedHeader);
        AssertMalformedView(badFooterOffset);

        // 2. Out-of-bounds IndexCount
        var badIndexCount = (byte[])validBytes.Clone();
        MemoryMarshal.Write(badIndexCount.AsSpan((int)header.IndexOffset), 1_000_000);
        AssertMalformedView(badIndexCount);

        // 3. Out-of-bounds Footer ObservationCount
        var badObsCount = (byte[])validBytes.Clone();
        var footer = MemoryMarshal.Read<AtbtFooter>(badObsCount.AsSpan((int)header.FooterOffset));
        var patchedFooter = new AtbtFooter(
            observationCount: 1_000_000,
            dataChecksum: footer.DataChecksum,
            headerChecksum: footer.HeaderChecksum);
        MemoryMarshal.Write(badObsCount.AsSpan((int)header.FooterOffset), in patchedFooter);
        AssertMalformedView(badObsCount);

        // 4. Out-of-bounds revision count inside revisions section
        var badRevisionCount = (byte[])validBytes.Clone();
        MemoryMarshal.Write(badRevisionCount.AsSpan(header.RevisionsOffset + 4 + 8), ushort.MaxValue);
        using var source = new PinnedMemoryByteSource(badRevisionCount);
        using var view = new AtbtDataView(source, ownsSource: false);
        var getRevisions = () => view.GetRevisions(BaseDate);
        getRevisions.Should().Throw<InvalidDataException>();
        var getAllRevisions = () => view.GetAllRevisions();
        getAllRevisions.Should().Throw<InvalidDataException>();
    }

    [Fact]
    public void TimeSeriesWriter_ReopenAndAppend_ShouldPreserveChecksumAndRevisions()
    {
        var singleShotPath = GetPath("single-shot.atbt");
        var reopenedPath = GetPath("reopened.atbt");
        var rev1 = new RevisionEntry(BaseDate, BaseDate.AddHours(1), embargoDate: null, RevisionKinds.None, 101m);
        var rev2 = new RevisionEntry(BaseDate, BaseDate.AddHours(2), embargoDate: null, RevisionKinds.None, 102m);

        using (var writer = new TimeSeriesWriter(singleShotPath, createNew: true, initialCapacity: 4, durabilityOptions: FastDurability()))
        {
            writer.Append(BaseDate, 100m);
            writer.Append(BaseDate.AddDays(1), 200m);
            writer.Append(BaseDate.AddDays(2), 300m);
            writer.AddRevision(BaseDate, in rev1);
            writer.AddRevision(BaseDate, in rev2);
        }

        using (var writer = new TimeSeriesWriter(reopenedPath, createNew: true, initialCapacity: 4, durabilityOptions: FastDurability()))
        {
            writer.Append(BaseDate, 100m);
            writer.Append(BaseDate.AddDays(1), 200m);
            writer.AddRevision(BaseDate, in rev1);
        }

        // Reopen existing file with revisions and append within capacity, then grow beyond capacity.
        using (var writer = new TimeSeriesWriter(reopenedPath, createNew: false, durabilityOptions: FastDurability()))
        {
            writer.ObservationCount.Should().Be(2);
            writer.RevisionCount.Should().Be(1);
            writer.GetRevisions(BaseDate).Should().ContainSingle();

            writer.Append(BaseDate.AddDays(2), 300m);
            writer.AddRevision(BaseDate, in rev2);
        }

        using var expectedReader = OpenReader(singleShotPath);
        using var actualReader = OpenReader(reopenedPath);

        actualReader.ObservationCount.Should().Be(3);
        actualReader.View.Footer.DataChecksum.Should().Be(expectedReader.View.Footer.DataChecksum);
        actualReader.View.Footer.HeaderChecksum.Should().NotBe(0u);
        actualReader.HasRevisions.Should().BeTrue();
        actualReader.GetRevisions(BaseDate).Should().HaveCount(2);
        actualReader.GetRevisions(BaseDate)[0].Value.Should().Be(101m);
        actualReader.GetRevisions(BaseDate)[1].Value.Should().Be(102m);
    }

    [Fact]
    public void TimeSeriesWriter_GrowFile_ShouldPreserveCreatedTimestampRevisionsAndChecksum()
    {
        var path = GetPath("grow-preserve.atbt");
        var rev = new RevisionEntry(BaseDate, BaseDate.AddHours(1), embargoDate: null, RevisionKinds.None, 55m);
        long originalCreatedTimestamp;

        using (var writer = new TimeSeriesWriter(path, createNew: true, initialCapacity: 2, durabilityOptions: FastDurability()))
        {
            writer.Append(BaseDate, 10m);
            writer.Append(BaseDate.AddDays(1), 20m);
            writer.AddRevision(BaseDate, in rev);
            writer.Flush();
        }

        using (var readerBefore = OpenReader(path))
        {
            originalCreatedTimestamp = readerBefore.View.Header.CreatedTimestamp;
        }

        using (var writer = new TimeSeriesWriter(path, createNew: false, durabilityOptions: FastDurability()))
        {
            // Triggers GrowFile from capacity 2 -> 4 while revisions are loaded.
            writer.Append(BaseDate.AddDays(2), 30m);
            writer.Append(BaseDate.AddDays(3), 40m);
            writer.Append(BaseDate.AddDays(4), 50m);
        }

        using var readerAfter = OpenReader(path);
        readerAfter.ObservationCount.Should().Be(5);
        readerAfter.View.Header.CreatedTimestamp.Should().Be(originalCreatedTimestamp);
        readerAfter.HasRevisions.Should().BeTrue();
        readerAfter.GetRevisions(BaseDate).Should().ContainSingle(r => r.Value == 55m);
        readerAfter.GetAt(4).Value.Should().Be(50m);
    }

    [Fact]
    public void TimeSeriesWriter_ExceedingMaxRevisionsPerDate_ShouldThrowInvalidOperationException()
    {
        var path = GetPath("max-revisions.atbt");
        using var writer = new TimeSeriesWriter(path, createNew: true, initialCapacity: 4, durabilityOptions: FastDurability());
        writer.Append(BaseDate, 1m);

        for (var i = 0; i < ushort.MaxValue; i++)
        {
            var rev = new RevisionEntry(BaseDate, BaseDate.AddSeconds(i), embargoDate: null, RevisionKinds.None, i);
            writer.AddRevision(BaseDate, in rev).Should().BeTrue();
        }

        var overflow = new RevisionEntry(BaseDate, BaseDate.AddDays(10), embargoDate: null, RevisionKinds.None, 999_999m);
        var act = () => writer.AddRevision(BaseDate, in overflow);
        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void TimeSeriesStore_GetLatest_ShouldIgnoreDeletedPersistedTailAndReturnHighestIndex()
    {
        var basePath = GetPath("store-latest");
        var options = new TimeSeriesOptions
        {
            EnableBackgroundCompaction = false,
            CompactOnClose = false,
            WalSyncOnWrite = false,
        };

        using var store = new TimeSeriesStore(basePath, options);
        store.Append(BaseDate, 100m);
        store.Append(BaseDate.AddDays(1), 200m);
        store.Append(BaseDate.AddDays(2), 300m);
        store.Flush();

        // Deleting the last persisted row should fall back to row 1, not return deleted row 2.
        store.Delete(2);
        var latest = store.GetLatest();
        latest.Should().NotBeNull();
        latest.Value.Value.Should().Be(200m);

        // Deleting all persisted rows should return null.
        store.Delete(1);
        store.Delete(0);
        store.GetLatest().Should().BeNull();
    }

    [Fact]
    public void TimeSeriesStore_GetLatest_WhenEarlierIndexUpdatedInMemTable_ShouldReturnHighestLiveIndex()
    {
        var basePath = GetPath("store-latest-update");
        var options = new TimeSeriesOptions
        {
            EnableBackgroundCompaction = false,
            CompactOnClose = false,
            WalSyncOnWrite = false,
        };

        using (var initial = new TimeSeriesStore(basePath, options))
        {
            initial.Append(BaseDate, 100m);
            initial.Append(BaseDate.AddDays(1), 200m);
            initial.Append(BaseDate.AddDays(2), 300m);
            initial.Flush();
        }

        // Write an uncommitted update to index 0 into the WAL, then query via TimeSeriesStore.
        using (var compaction = new CompactionService(basePath, options))
        {
            compaction.AddValue(0, BaseDate, 111m);
        }

        using (var store = new TimeSeriesStore(basePath, options))
        {
            // Highest live index is still 2 (value 300m), not index 0 (111m).
            var latest = store.GetLatest();
            latest.Should().NotBeNull();
            latest.Value.Value.Should().Be(300m);
        }

        // Update index 1 and delete index 2; GetLatest should return the updated index 1 (222m).
        using (var compaction = new CompactionService(basePath, options))
        {
            compaction.AddValue(1, BaseDate.AddDays(1), 222m);
            compaction.Delete(2);
        }

        using var storeAfterDelete = new TimeSeriesStore(basePath, options);
        var latestAfterDelete = storeAfterDelete.GetLatest();
        latestAfterDelete.Should().NotBeNull();
        latestAfterDelete.Value.Value.Should().Be(222m);
    }

    [Fact]
    public void TimeSeriesStore_DeleteAndReAppendSameIndex_ShouldNotResurrectDeletedRevisions()
    {
        var basePath = GetPath("store-rev-resurrect");
        var options = new TimeSeriesOptions
        {
            EnableBackgroundCompaction = false,
            CompactOnClose = false,
            WalSyncOnWrite = false,
        };

        using var store = new TimeSeriesStore(basePath, options);
        store.Append(BaseDate, 100m);
        var staleRevision = new RevisionEntry(BaseDate, BaseDate.AddHours(1), embargoDate: null, RevisionKinds.None, 150m);
        store.AddRevision(0, in staleRevision);
        store.GetRevisions(0).Should().ContainSingle();

        store.Delete(0);
        store.GetRevisions(0).Should().BeEmpty();

        // Next append reuses index 0 because MemTable had no higher live index.
        store.Append(BaseDate.AddDays(1), 200m);
        store.GetRevisions(0).Should().BeEmpty();
    }

    private static DurabilityOptions FastDurability() => new()
    {
        FlushPolicy = FlushPolicy.None,
        EnableFsync = false,
        UseWriteThrough = false,
    };

    private static TimeSeriesReader OpenReader(string path)
    {
#pragma warning disable CA2000, IDISP001 // Reader takes ownership of the byte source; failure disposes it below.
        var source = new MemoryMappedByteSource(path);
#pragma warning restore CA2000, IDISP001
        try
        {
            return new TimeSeriesReader(source, ownsSource: true);
        }
        catch
        {
            source.Dispose();
            throw;
        }
    }

    private static void AssertMalformedView(byte[] payload)
    {
        using var source = new PinnedMemoryByteSource(payload);
        var act = () =>
        {
            using var view = new AtbtDataView(source, ownsSource: false);
        };
        act.Should().Throw<InvalidDataException>();
    }

    private byte[] CreateValidAtbtBytes(bool withRevisions)
    {
        var path = GetPath($"template-{Guid.NewGuid():N}.atbt");
        using (var writer = new TimeSeriesWriter(path, createNew: true, initialCapacity: 4, durabilityOptions: FastDurability()))
        {
            writer.Append(BaseDate, 100m);
            writer.Append(BaseDate.AddDays(1), 200m);
            if (withRevisions)
            {
                var rev = new RevisionEntry(BaseDate, BaseDate.AddHours(1), embargoDate: null, RevisionKinds.None, 110m);
                writer.AddRevision(BaseDate, in rev);
            }
        }

        return File.ReadAllBytes(path);
    }

    private string GetPath(string name) => Path.Combine(_directory, name);

    private sealed class TrackingMemoryManager(byte[] buffer) : MemoryManager<byte>
    {
        public int PinCount { get; private set; }

        public int UnpinCount { get; private set; }

        public override Span<byte> GetSpan() => buffer;

        public override unsafe MemoryHandle Pin(int elementIndex = 0)
        {
            PinCount++;
            var handle = GCHandle.Alloc(buffer, GCHandleType.Pinned);
            var ptr = (byte*)handle.AddrOfPinnedObject() + elementIndex;
            return new MemoryHandle(ptr, handle, this);
        }

        public override void Unpin()
        {
            UnpinCount++;
        }

#pragma warning disable IDISP010 // MemoryManager<T>.Dispose(bool) is abstract and has no base implementation.
        protected override void Dispose(bool disposing)
#pragma warning restore IDISP010
        {
            // No unmanaged resources to release beyond GCHandle managed by MemoryHandle.
        }
    }

    private sealed class SpyByteSource(byte[] data) : IAtbtByteSource
    {
        public long Length => data.Length;

        public bool Disposed { get; private set; }

        public unsafe byte* AcquirePointer() => null;

        public void ReleasePointer()
        {
            // No pointer acquired in spy.
        }

        public void Dispose()
        {
            Disposed = true;
        }
    }
}
#pragma warning restore S6640, SCS0018, SEC0116
