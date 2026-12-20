using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using AdaskoTheBeAsT.TimeSeries.Serialization.Search;
using AwesomeAssertions;
using Xunit;

namespace AdaskoTheBeAsT.TimeSeries.Serialization.UnitTests.IO;

#pragma warning disable SCS0018, SEC0116 // Test operates in an owned temporary directory.
public sealed class Part2OptimizationRegressionTests : IDisposable
{
    private static readonly DateTime BaseDate = new(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private readonly string _directory = Path.Combine(Path.GetTempPath(), nameof(Part2OptimizationRegressionTests), Guid.NewGuid().ToString("N"));

    public Part2OptimizationRegressionTests()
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

    [Theory]
    [InlineData(1, 32)]
    [InlineData(16, 16)]
    [InlineData(32, 32)]
    [InlineData(63, 32)]
    [InlineData(64, 32)]
    [InlineData(65, 32)]
    [InlineData(128, 12)]
    public void HmacSha256BlockProtector_MatchesStandardHmacAcrossKeyAndInputBoundaries(int keyLength, int tagLength)
    {
        var key = CreateDeterministicBytes(keyLength, seed: 17);
        var protector = new HmacSha256BlockProtector(key, tagLength);

        int[] headerLengths = [0, 1, 29, 55, 56, 57, 63, 64, 65];
        int[] payloadLengths = [0, 1, 24, 32, 55, 56, 57, 63, 64, 65, 119, 120, 127, 128, 1024, 1025, 2048];

        var tag = new byte[tagLength];
        var midstateFullTag = new byte[32];

        foreach (var headerLen in headerLengths)
        {
            var header = CreateDeterministicBytes(headerLen, seed: 31 + headerLen);
            foreach (var payloadLen in payloadLengths)
            {
                var payload = CreateDeterministicBytes(payloadLen, seed: 97 + payloadLen);
                var combined = new byte[headerLen + payloadLen];
                header.CopyTo(combined, 0);
                payload.CopyTo(combined, headerLen);

                var expectedFull = HMACSHA256.HashData(key, combined);

                protector.Protect(header, payload, tag).Success.Should().BeTrue();
                tag.Should().Equal(expectedFull.AsSpan(0, tagLength).ToArray());
                protector.Verify(header, payload, tag).Success.Should().BeTrue();

                // Verify the managed midstate path directly even past the 1024-byte threshold.
                protector.ComputeTagMidstate(header, payload, midstateFullTag);
                midstateFullTag.Should().Equal(expectedFull);

                // Flipping one bit in the tag must fail verification.
                tag[0] ^= 0x01;
                protector.Verify(header, payload, tag).Success.Should().BeFalse();
                tag[0] ^= 0x01;
            }
        }
    }

    [Fact]
    public void SearchOperations_InterpolationAndExponentialUpperBound_MatchBinarySearchOnAllDistributions()
    {
        var distributions = new IndexEntry[][]
        {
            [],
            BuildLinearEntries(10),
            BuildLinearEntries(64),
            BuildLinearEntries(4096),
            BuildSkewedEntries(2048),
            BuildDuplicateRunEntries(512),
            BuildAllEqualEntries(200),
        };

        foreach (var entries in distributions)
        {
            VerifySearchDistribution(entries);
        }
    }

    [Fact]
    public void MemTable_DenseSparseCollisionAndRangeMerge_PreserveExactAccountingAndOrder()
    {
        using var memTable = new MemTable();

        // Start dense at indices 10..12
        memTable.AddValue(10, BaseDate.AddDays(10), 10m, 1);
        memTable.AddValue(11, BaseDate.AddDays(11), 11m, 2);
        memTable.AddValue(12, BaseDate.AddDays(12), 12m, 3);

        // Insert sparse Present at 14 and sparse Deleted at 13
        memTable.MarkDeleted(13, 4);
        memTable.AddValue(14, BaseDate.AddDays(14), 140m, 5);

        memTable.ValueCount.Should().Be(4);
        memTable.DeletedCount.Should().Be(1);

        // Grow dense across 13 (previously sparse Deleted) and 14 (previously sparse Present)
        memTable.AddValue(13, BaseDate.AddDays(13), 13m, 6);
        memTable.AddValue(14, BaseDate.AddDays(14), 14m, 7);

        memTable.ValueCount.Should().Be(5);
        memTable.DeletedCount.Should().Be(0);
        memTable.TryGetMinValue(out var minIdx, out _, out var minVal).Should().BeTrue();
        minIdx.Should().Be(10);
        minVal.Should().Be(10m);
        memTable.TryGetMaxValue(out var maxIdx, out _, out var maxVal).Should().BeTrue();
        maxIdx.Should().Be(14);
        maxVal.Should().Be(14m);

        var standalone = memTable.GetRangeStandalone(BaseDate.AddDays(11), BaseDate.AddDays(13));
        standalone.Select(x => x.Value).Should().Equal(11m, 12m, 13m);

        var persisted = new ValueEntry[]
        {
            new(BaseDate.AddDays(9), 9m),
            new(BaseDate.AddDays(11), 999m),
            new(BaseDate.AddDays(15), 15m),
        };
        var merged = memTable.MergeRangeWithPersisted(BaseDate.AddDays(9), BaseDate.AddDays(15), persisted);
        merged.Select(x => x.Value).Should().Equal(9m, 10m, 11m, 12m, 13m, 14m, 15m);

        // Revision sorting: mixed insertion order must read back newest-first
        memTable.AddRevision(10, CreateRevision(10, 1, 1m), 8);
        memTable.AddRevision(10, CreateRevision(10, 3, 3m), 9);
        memTable.AddRevision(10, CreateRevision(10, 2, 2m), 10);
        memTable.GetRevisions(10).Select(r => r.Value).Should().Equal(3m, 2m, 1m);

        var snapshot = memTable.CreateSnapshot();
        snapshot.Values.Should().HaveCount(5);
        snapshot.DeletedIndices.Should().BeEmpty();
        snapshot.Revisions[10].Should().HaveCount(3);
    }

    [Fact]
    public void Store_AppendBatch_RangeSpan_Revisions_AndStreamingCompactionReopen_RoundTripCleanly()
    {
        var basePath = Path.Combine(_directory, "batch-stream");
        var options = CreateHmacStoreOptions();

        var batch1 = Enumerable.Range(0, 200)
            .Select(i => (BaseDate.AddDays(i), (decimal)(i + 1) * 1.25m))
            .ToArray();
        var batch2 = Enumerable.Range(200, 150)
            .Select(i => (BaseDate.AddDays(i), (decimal)(i + 1) * 1.25m))
            .ToArray();

        using (var store = new TimeSeriesStore(basePath, options))
        {
            store.AppendBatch(batch1);
            store.AddRevision(50, CreateRevision(50, 51, 500m));
            store.AddRevision(50, CreateRevision(50, 52, 501m));
            store.Flush();

            // Second compaction with persisted revisions + new batch + delete
            store.AppendBatch(batch2);
            store.Delete(20);
            store.AddRevision(50, CreateRevision(50, 53, 502m));

            var midRange = store.GetRange(BaseDate.AddDays(195), BaseDate.AddDays(205));
            midRange.Should().HaveCount(11);
            midRange[^1].Value.Should().Be(206m * 1.25m);

            store.Flush();
        }

        VerifyPersistedReader(basePath + ".atbt");

        using var reopened = new TimeSeriesStore(basePath, options);
        reopened.ObservationCount.Should().Be(349);
        reopened.TryGetValue(10, out var v10).Should().BeTrue();
        v10.Should().Be(11m * 1.25m);
        reopened.GetLatest().Should().Be((BaseDate.AddDays(349), 350m * 1.25m));
    }

    private static TimeSeriesOptions CreateHmacStoreOptions()
    {
        var key = CreateDeterministicBytes(32, seed: 55);
        return new TimeSeriesOptions
        {
            EnableBackgroundCompaction = false,
            CompactOnClose = false,
            WalDurabilityOptions = new DurabilityOptions
            {
                FlushPolicy = FlushPolicy.Batch,
                FlushInterval = TimeSpan.FromSeconds(5),
                EnableFsync = false,
            },
            WalIntegrityOptions = new WalIntegrityOptions
            {
                EnableChecksums = true,
                BlockProtector = new HmacSha256BlockProtector(key, tagLength: 32),
            },
        };
    }

    private static void VerifyPersistedReader(string atbtPath)
    {
        using var source = new MemoryMappedByteSource(atbtPath);
        using var reader = new TimeSeriesReader(source, ownsSource: false);

        reader.ObservationCount.Should().Be(349);
        var span = reader.GetRangeSpan(BaseDate.AddDays(100), BaseDate.AddDays(110));
        span.Length.Should().Be(11);
        span[0].Date.Should().Be(BaseDate.AddDays(100));
        span[0].Value.Should().Be(101m * 1.25m);
        span[^1].Date.Should().Be(BaseDate.AddDays(110));

        var revs = reader.GetRevisions(BaseDate.AddDays(50));
        revs.Select(r => r.Value).Should().Equal(502m, 501m, 500m);
        reader.GetRevisions(BaseDate.AddDays(51)).Should().BeEmpty();
    }

    private static RevisionEntry CreateRevision(int releaseDay, int revisionDay, decimal value) =>
        new(BaseDate.AddDays(releaseDay), BaseDate.AddDays(revisionDay), embargoDate: null, RevisionKinds.None, value);

    private static void VerifySearchDistribution(IndexEntry[] entries)
    {
        var span = entries.AsSpan();
        var probes = BuildProbes(entries);

        foreach (var probe in probes)
        {
            var expectedLo = SearchOperations.BinarySearch(span, probe);
            var actualLo = SearchOperations.InterpolationBinarySearch(span, probe);
            actualLo.Should().Be(expectedLo);

            if (expectedLo < entries.Length)
            {
                VerifyExponentialUpperBounds(span, probes, expectedLo);
            }
        }
    }

    private static void VerifyExponentialUpperBounds(ReadOnlySpan<IndexEntry> span, long[] probes, int expectedLo)
    {
        var loTicks = span[expectedLo].DateTicks;
        foreach (var endProbe in probes)
        {
            var expectedHi = endProbe == long.MaxValue
                ? span.Length - 1
                : SearchOperations.BinarySearch(span, endProbe + 1) - 1;
            if (endProbe < loTicks)
            {
                expectedHi = expectedLo - 1;
            }

            var actualHi = SearchOperations.ExponentialUpperBound(span, expectedLo, endProbe);
            actualHi.Should().Be(expectedHi);
        }
    }

    private static long[] BuildProbes(IndexEntry[] entries)
    {
        if (entries.Length == 0)
        {
            return [0L, 100L, long.MaxValue];
        }

        return
        [
            entries[0].DateTicks - 10,
            entries[0].DateTicks,
            entries[entries.Length / 4].DateTicks - 1,
            entries[entries.Length / 4].DateTicks,
            entries[entries.Length / 2].DateTicks,
            entries[entries.Length / 2].DateTicks + 1,
            entries[(entries.Length * 3) / 4].DateTicks,
            entries[^1].DateTicks,
            entries[^1].DateTicks + 10,
            long.MaxValue,
        ];
    }

    private static byte[] CreateDeterministicBytes(int length, int seed)
    {
        var bytes = new byte[length];
        for (var i = 0; i < length; i++)
        {
            bytes[i] = (byte)(((i * 31) + seed) & 0xFF);
        }

        return bytes;
    }

    private static IndexEntry[] BuildLinearEntries(int count)
    {
        var entries = new IndexEntry[count];
        for (var i = 0; i < count; i++)
        {
            entries[i] = new IndexEntry(BaseDate.AddHours(i).Ticks, i * AtbtConstants.ValueEntrySize);
        }

        return entries;
    }

    private static IndexEntry[] BuildSkewedEntries(int count)
    {
        var entries = new IndexEntry[count];
        var ticks = BaseDate.Ticks;
        for (var i = 0; i < count; i++)
        {
            var step = i < count - 64 ? 1L : (long)(i - (count - 65)) * 1_000_000L;
            ticks += step;
            entries[i] = new IndexEntry(ticks, i * AtbtConstants.ValueEntrySize);
        }

        return entries;
    }

    private static IndexEntry[] BuildDuplicateRunEntries(int count)
    {
        var entries = new IndexEntry[count];
        for (var i = 0; i < count; i++)
        {
            var dayOffset = Math.DivRem(i, 7, out _);
            entries[i] = new IndexEntry(BaseDate.AddDays(dayOffset).Ticks, i * AtbtConstants.ValueEntrySize);
        }

        return entries;
    }

    private static IndexEntry[] BuildAllEqualEntries(int count)
    {
        var entries = new IndexEntry[count];
        for (var i = 0; i < count; i++)
        {
            entries[i] = new IndexEntry(BaseDate.Ticks, i * AtbtConstants.ValueEntrySize);
        }

        return entries;
    }
}
