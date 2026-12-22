using System;
using System.Linq;
using System.Runtime.InteropServices;
using BenchmarkDotNet.Attributes;

namespace AdaskoTheBeAsT.TimeSeries.Serialization.PerformanceTests;

/// <summary>
/// Benchmarks for core data structure operations.
/// </summary>
[MemoryDiagnoser]
[RankColumn]
public class CoreStructuresBenchmarks
{
    private ValueEntry[] _valueEntries = [];
    private IndexEntry[] _indexEntries = [];
    private byte[] _revisionBuffer = [];
    private ValueEntry _equalValueEntry;
    private RevisionEntry _revisionEntry;

    [GlobalSetup]
    public void Setup()
    {
        var baseDate = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        _valueEntries =
        [
            .. Enumerable.Range(0, 10000)
                .Select(i => new ValueEntry(baseDate.AddDays(i), i * 100.5m)),
        ];
        _equalValueEntry = _valueEntries[100];

        _indexEntries =
        [
            .. Enumerable.Range(0, 10000)
                .Select(i => new IndexEntry(baseDate.AddDays(i), i * 24)),
        ];

        _revisionEntry = new RevisionEntry(
            DateTime.UtcNow,
            DateTime.UtcNow.AddHours(1),
            DateTime.UtcNow.AddMonths(1),
            RevisionKinds.EmbargoDateSet,
            123456.789m);

        _revisionBuffer = new byte[AtbtConstants.RevisionEntrySize];
    }

    // ============= ValueEntry Benchmarks =============
    [Benchmark(Baseline = true)]
    public ValueEntry CreateValueEntry()
    {
        return new ValueEntry(DateTime.UtcNow, 123.456m);
    }

    [Benchmark]
    public DateTime ReadValueEntryDate()
    {
        return _valueEntries[5000].Date;
    }

    [Benchmark]
    public decimal ReadValueEntryValue()
    {
        return _valueEntries[5000].Value;
    }

    [Benchmark]
    public bool CompareValueEntries()
    {
        return _valueEntries[100] == _equalValueEntry;
    }

    [Benchmark]
    public int GetValueEntryHashCode()
    {
        return _valueEntries[5000].GetHashCode();
    }

    // ============= IndexEntry Benchmarks =============
    [Benchmark]
    public IndexEntry CreateIndexEntry()
    {
        return new IndexEntry(DateTime.UtcNow, 12345);
    }

    [Benchmark]
    public DateTime ReadIndexEntryDate()
    {
        return _indexEntries[5000].Date;
    }

    [Benchmark]
    public int CompareIndexEntries()
    {
        return _indexEntries[100].CompareTo(_indexEntries[200]);
    }

    // ============= RevisionEntry Benchmarks =============
    [Benchmark]
    public RevisionEntry CreateRevisionEntry()
    {
        return new RevisionEntry(
            DateTime.UtcNow,
            DateTime.UtcNow.AddHours(1),
            DateTime.UtcNow.AddMonths(1),
            RevisionKinds.EmbargoDateSet,
            123456.789m);
    }

#pragma warning disable S6640 // Benchmarks intentionally measure raw-pointer RevisionEntrySerializer overloads.
    [Benchmark]
    public unsafe int WriteRevisionEntry()
    {
        fixed (byte* ptr = _revisionBuffer)
        {
            return RevisionEntrySerializer.Write(ptr, in _revisionEntry);
        }
    }

    [Benchmark]
    public unsafe RevisionEntry ReadRevisionEntry()
    {
        // First write to have valid data
        fixed (byte* ptr = _revisionBuffer)
        {
            RevisionEntrySerializer.Write(ptr, in _revisionEntry);
            return RevisionEntrySerializer.Read(ptr);
        }
    }
#pragma warning restore S6640

    [Benchmark]
    public int WriteRevisionEntrySpan()
    {
        return RevisionEntrySerializer.Write(_revisionBuffer.AsSpan(), in _revisionEntry);
    }

    [Benchmark]
    public RevisionEntry ReadRevisionEntrySpan()
    {
        RevisionEntrySerializer.Write(_revisionBuffer.AsSpan(), in _revisionEntry);
        return RevisionEntrySerializer.Read(_revisionBuffer.AsSpan());
    }

    // ============= Header/Footer Benchmarks =============
    [Benchmark]
    public AtbtHeader CreateHeader()
    {
        return new AtbtHeader(
            AtbtFeatures.HasIndex | AtbtFeatures.IsSorted,
            metadataOffset: 64,
            indexOffset: 128,
            valuesOffset: 256,
            footerOffset: 1024,
            metadataLength: 64);
    }

    [Benchmark]
    public bool ValidateHeader()
    {
        var header = new AtbtHeader(
            AtbtFeatures.HasIndex,
            metadataOffset: 64,
            indexOffset: 128,
            valuesOffset: 256,
            footerOffset: 1024,
            metadataLength: 64);
        return header.IsValid();
    }

    [Benchmark]
    public AtbtFooter CreateFooter()
    {
        return new AtbtFooter(
            observationCount: 1000000,
            dataChecksum: 0xDEADBEEFCAFEBABE,
            headerChecksum: 0xDEADBEEF);
    }

    [Benchmark]
    public bool ValidateFooter()
    {
        var footer = new AtbtFooter(1000000, 0, 0);
        return footer.IsValid();
    }

    // ============= Memory Layout Verification =============
    [Benchmark]
    public int MarshalSizeOf_ValueEntry()
    {
        return Marshal.SizeOf<ValueEntry>();
    }

    [Benchmark]
    public int MarshalSizeOf_IndexEntry()
    {
        return Marshal.SizeOf<IndexEntry>();
    }

    [Benchmark]
    public int MarshalSizeOf_Header()
    {
        return Marshal.SizeOf<AtbtHeader>();
    }

    [Benchmark]
    public int MarshalSizeOf_Footer()
    {
        return Marshal.SizeOf<AtbtFooter>();
    }
}
