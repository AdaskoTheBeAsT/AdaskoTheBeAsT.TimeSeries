# AdaskoTheBeAsT.TimeSeries

<div align="center">

<img src="logo.svg" alt="AdaskoTheBeAsT.TimeSeries Logo" width="400">

<br><br>

[![.NET](https://img.shields.io/badge/.NET-11.0-512BD4?style=flat-square&logo=dotnet)](https://dotnet.microsoft.com/)
[![License](https://img.shields.io/badge/License-AGPLv3-green?style=flat-square)](LICENSE)
[![Platform](https://img.shields.io/badge/Platform-Windows%20%7C%20Linux%20%7C%20macOS-blue?style=flat-square)](https://github.com/AdaskoTheBeAsT/AdaskoTheBeAsT.TimeSeries)

**A blazing-fast, zero-allocation time series serialization library for .NET**

Sub-nanosecond reads | 10M+ WAL writes/sec | 66 ms 1M-row compaction | Memory-mapped I/O | Cross-platform

</div>

---

## Why?

### The Problem

Working with time series data in .NET often means choosing between:

| Approach | Problem |
|----------|---------|
| **JSON/XML** | Slow parsing, huge memory footprint, GC pressure |
| **SQL databases** | Network latency, connection overhead, complex setup |
| **In-memory collections** | Lost on restart, limited by RAM |
| **Generic binary serializers** | Not optimized for time series access patterns |
| **Commercial solutions** | Licensing costs, vendor lock-in |

### The Solution

**AdaskoTheBeAsT.TimeSeries** provides a purpose-built binary format (ATBT) designed specifically for time series data:

```
Traditional approach:          This library:
─────────────────────          ─────────────
Parse JSON ──────────► 50μs    Direct memory access ► 0.1ns
Deserialize ─────────► 100μs   Zero-copy spans ─────► 0ns
Allocate objects ────► GC      No allocations ──────► 0 B
Query by date ───────► O(n)    Binary search ───────► O(log n)
```

---

## Value Proposition

### For Financial Applications
- **Tick data storage** - Handle millions of price observations efficiently
- **Historical analysis** - Query decades of data in nanoseconds
- **Real-time appends** - Add new observations without blocking reads

### For IoT & Sensor Data
- **High-frequency sensors** - Write 7.6M observations per second
- **Edge devices** - Minimal memory footprint (~5KB overhead)
- **Embedded systems** - No external dependencies

### For Scientific Computing
- **Large datasets** - Memory-mapped files handle terabytes seamlessly
- **Reproducibility** - Binary format ensures exact decimal precision
- **Cross-platform** - Same file works on Windows, Linux, and macOS

### Key Benefits

| Benefit | Description |
|---------|-------------|
| **Zero GC Pressure** | Core operations allocate nothing on the heap |
| **Instant Queries** | Sub-nanosecond access to any observation |
| **Append-Optimized** | O(1) writes with automatic indexing |
| **Memory Efficient** | Only ~24 bytes per observation on disk |
| **Type Safe** | Strongly-typed `DateTime` + `decimal` pairs |
| **ACID-like Durability** | `WriteThrough` ensures data survives crashes |

---

## Features

- **Zero-allocation read operations** - Core structure reads are sub-nanosecond, with zero-copy `GetRangeSpan` and O(log n) interpolation + exponential search
- **High-throughput durable writes** - 10.1M buffered WAL writes/sec (0 B alloc), 2.1M HMAC-SHA256 WAL writes/sec (0 B alloc), and 13.4M obs/sec batched store ingestion
- **Streaming WAL & compaction** - Single-pass 1M-record WAL recovery in 57 ms and 1M-row streaming compaction in 66.6 ms with constant 145 KB allocation
- **Dense + flat in-memory MemTable** - ~15.6 ns random reads, 25.9 ns `GetLatest`, and 182 ns range queries on 100K observations
- **Memory-mapped file support** - Efficient access to large time series files via pluggable `IAtbtByteSource`
- **Compact binary format (ATBT)** - 36 bytes/observation (index + value), optional revision history with cached O(log G) lookups, CRC32/CRC64, and precomputed-midstate HMAC-SHA256

## Installation (soon)

```bash
dotnet add package AdaskoTheBeAsT.TimeSeries.Serialization
```

## Quick Start

### Writing Time Series Data

```csharp
using AdaskoTheBeAsT.TimeSeries.Serialization;

// Create a new time series file
using var writer = new TimeSeriesWriter("data.atbt", createNew: true);

// Append single observation
writer.Append(DateTime.UtcNow, 123.456m);

// Append batch for better performance
var observations = new (DateTime, decimal)[]
{
    (DateTime.UtcNow.AddDays(1), 124.567m),
    (DateTime.UtcNow.AddDays(2), 125.678m),
    // ...
};
writer.AppendBatch(observations.AsSpan());
```

### Reading Time Series Data

```csharp
using AdaskoTheBeAsT.TimeSeries.Serialization;

// Open existing file
using var file = new TimeSeriesFile("data.atbt");
using var reader = new TimeSeriesReader(file);

// Get latest observation
var latest = reader.GetLatest();
Console.WriteLine($"Latest: {latest?.Date} = {latest?.Value}");

// Get last N observations
var buffer = new ValueEntry[100];
int count = reader.GetLast(100, buffer);

// Query by date range
var rangeData = reader.GetRange(startDate, endDate);

// Direct span access for maximum performance
ReadOnlySpan<ValueEntry> values = file.GetValuesSpan();
ReadOnlySpan<IndexEntry> index = file.GetIndexSpan();
```

## Performance Benchmarks

Benchmarks run on:

- **OS:** Windows 11
- **CPU:** 13th Gen Intel Core i9-13980HX 2.20GHz, 32 logical / 24 physical cores
- **Runtime:** .NET 10.0.0, X64 RyuJIT x86-64-v3

### Core Structures Performance

| Operation | Mean | Allocated |
|-----------|------|-----------|
| `ReadValueEntryDate` | **0.11 ns** | 0 B |
| `ReadIndexEntryDate` | **0.12 ns** | 0 B |
| `CompareIndexEntries` | **0.12 ns** | 0 B |
| `WriteRevisionEntry` (unsafe) | **0.43 ns** | 0 B |
| `WriteRevisionEntrySpan` | **0.95 ns** | 0 B |
| `CompareValueEntries` | **1.57 ns** | 0 B |
| `ReadRevisionEntry` | **2.00 ns** | 0 B |
| `GetValueEntryHashCode` | **3.18 ns** | 0 B |
| `CreateValueEntry` | **17.04 ns** | 0 B |
| `CreateIndexEntry` | **16.95 ns** | 0 B |
| `CreateRevisionEntry` | **61.75 ns** | 0 B |

**Key Insight:** Core structure read operations are **sub-nanosecond** with **zero allocations**.

### Binary Search Performance

| Method | Mean | Notes |
|--------|------|-------|
| `BinarySearch_100Entries` | **2.80 ns** | ✅ Baseline |
| `BinarySearch_1000Entries` | **5.05 ns** | O(log n) scales well |
| `BinarySearch_10000Entries` | **8.13 ns** | O(log n) |
| `BinarySearch_100K_Beginning` | **8.41 ns** | ✅ Consistent |
| `BinarySearch_100K_Middle` | **8.68 ns** | ✅ Consistent |
| `BinarySearch_100K_End` | **9.30 ns** | ✅ Consistent |

**Key Insight:** Binary search provides **consistent O(log n) performance** regardless of target position. Performance remains in the **2-10 nanosecond range** across all dataset sizes from 100 to 100,000 entries.

### Time Series Read Performance

| Operation | Mean | Allocated |
|-----------|------|-----------|
| `GetIndexSpan_LargeFile` | **~0 ns** | 0 B |
| `GetValuesSpan_LargeFile` | **~0 ns** | 0 B |
| `DirectValueAccess_FirstValue` | **0.15 ns** | 0 B |
| `DirectValueAccess_LastValue` | **0.15 ns** | 0 B |
| `DirectIndexAccess_First/Last` | **0.16-0.19 ns** | 0 B |
| `GetLatest_*File` (1K-1M obs) | **0.57-0.59 ns** | 0 B |
| `FindIndex_*` | **12.3-12.7 ns** | 0 B |
| `GetLast100_*File` | **17.1-18.0 ns** | 0 B |
| `GetRange_100Days_LargeFile` | **99.9 ns** | 2,448 B |
| `GetLast1000_LargeFile` | **148.4 ns** | 0 B |
| `GetRange_1000Days_LargeFile` | **734.2 ns** | 24,048 B |

**Key Insights:**

- Direct span/value access is **virtually instantaneous**
- `GetLatest()` is **sub-nanosecond** regardless of file size (1K to 1M observations)
- Range queries allocate proportionally to result size

### Time Series Write Performance

| Operation | Mean | Throughput | Allocated |
|-----------|------|------------|-----------|
| `CreateNewFile_Empty` | **4.62 ms** | - | 5.22 KB |
| `CreateNewFile_With1000Observations` | **5.03 ms** | ~200K obs/sec | 5.22 KB |
| `AppendSingle` | **5.36 ms** | - | 5.22 KB |
| `AppendBatch_100` | **5.54 ms** | ~18K obs/sec | 5.22 KB |
| `AppendBatch_1000` | **5.26 ms** | ~190K obs/sec | 5.22 KB |
| `AppendBatch_10000` | **5.42 ms** | ~1.8M obs/sec | 5.22 KB |
| **`Throughput_100K_Observations`** | **13.11 ms** | **~7.6M obs/sec** | 5.24 KB |
| `AppendSingle_100Times` | 57.93 ms | ~1.7K obs/sec | 5.22 KB |

**Key Insights:**

- Batch writes are **dramatically more efficient** than single appends
- Writing **100K observations** takes only **~13ms** (~7.6 million obs/sec throughput)
- Memory allocation is **constant** (~5 KB) regardless of batch size

### End-to-End Store, WAL, Compaction & Recovery Benchmarks (.NET 11.0)

Reproducible warmed `--baseline` benchmarks (`BenchmarkDotNet v0.16.0-preview.2`, `.NET 11.0.0`, `X64 RyuJIT x86-64-v3`, `DOTNET_TieredCompilation=0`, Windows 11, 13th Gen Intel Core i9-13980HX). All Tier 1 optimizations preserve 100% v1 binary format compatibility.

#### Store Queries, MemTable & Revisions

| Benchmark | Dataset | Before Optimization | After Optimization | Speedup | Allocated |
|-----------|---------|--------------------:|-------------------:|--------:|----------:|
| `TimeSeriesStoreQuery.MemoryRange100` | 100K obs | 9.16 ms *(11.47 ms `01`)* | **182.0 ns** | **50,360x** *(63,035x)* | 2.69 MB -> **2.37 KB** |
| `TimeSeriesStoreQuery.MemoryLatest` | 100K obs | 434.38 us *(565.65 us `01`)* | **25.9 ns** | **16,765x** *(21,831x)* | 391.44 KB -> **0 B** |
| `TimeSeriesStoreQuery.MemoryRangeWide` | 100K obs | 74.10 ms *(98.85 ms `01`)* | **19.95 us** | **3,714x** *(4,955x)* | 4.53 MB -> **234.42 KB** |
| `TimeSeriesStoreQuery.FileRange100` | 100K obs | 2.28 us *(143.52 us `01`)* | **152.8 ns** | **14.9x** *(939x)* | 14.70 KB -> **2.37 KB** |
| `TimeSeriesStoreQuery.MemoryReads1000` | 100K obs | 151.3 ns | **27.0 ns** | **5.61x** | **0 B** |
| `TimeSeriesStoreQuery.FileReads1000` | 100K obs | 42.8 ns *(147.41 us `01`)* | **27.9 ns** | **1.54x** *(5,291x)* | **0 B** |
| `TimeSeriesStoreQuery.RetainedReaderReads1000` | 100K obs | 3.3 ns *(4.7 ns `01`)* | **3.3 ns** | 1.00x *(1.40x)* | **0 B** |
| `MemTable.Insert1000` | 100K obs | 226.3 ns | **19.7 ns** | **11.5x** | 72 B -> **0 B** |
| `MemTable.RandomReads1000` | 100K obs | 133.1 ns | **15.6 ns** | **8.54x** | **0 B** |
| `MemTable.CreateSnapshot` | 100K obs | 1.72 ms | **854.20 us** | **2.02x** | 4.61 MB |
| `StoreRevision.ReadHistory` (Persisted) | 1K revs | 18.70 us *(25.20 us `B4`)* | **1.81 us** | **10.3x** *(13.9x)* | 138.05 KB -> **42.02 KB** |
| `StoreRevision.ReadHistory` (MemTable) | 1K revs | 25.35 us | **6.07 us** | **4.17x** | 96.06 KB -> **42.02 KB** |

#### WAL Writes, Recovery, Truncation, Compaction & Real NBP Data

| Benchmark | Scenario | Baseline (`01` / Pre-Opt) | After Optimization | Speedup | Allocated |
|-----------|----------|--------------------------:|-------------------:|--------:|----------:|
| `RealData.StoreBatch` (5,811 NBP rows) | WriteThrough | 993.02 ms *(1.27 s `01`)* | **975.05 us** (~6.0M obs/s) | **1,018x** *(1,303x)* | 590.23 KB -> **181.62 KB** |
| `RealData.StoreBatch` (5,811 NBP rows) | Buffered | 37.89 ms *(41.99 ms `01`)* | **433.31 us** (~13.4M obs/s) | **87.4x** *(96.9x)* | 590.23 KB -> **181.62 KB** |
| `RealData.WriterBatch` (5,811 NBP rows) | Buffered | 60.89 us *(72.30 us `01`)* | **54.41 us** (~106.8M obs/s) | **1.12x** *(1.33x)* | **0 B** |
| `Wal.AppendValues100` | Buffered, No-HMAC | 6.69 us *(8.53 us `01`)* | **98.9 ns** (~10.1M ops/s) | **67.7x** *(86.3x)* | 32 B -> **0 B** |
| `Wal.AppendValues100` | Buffered, HMAC-SHA256 | 9.33 us *(11.53 us `01`)* | **476.9 ns** (~2.1M ops/s) | **19.6x** *(24.2x)* | 322 B -> **0 B** |
| `WalRecovery.RecoverStore` | 1M records, No-HMAC | 8.48 s (`01`) | **57.12 ms** (~17.5M rec/s) | **148.4x** | 64.07 MB (MemTable) |
| `WalRecovery.OpenWal` | 1M records, No-HMAC | 3.81 s (`01`) | **29.57 ms** (~33.8M rec/s) | **129.0x** | **65.04 KB** |
| `WalRecovery.RecoverStore` | 1M records, HMAC-SHA256 | 10.48 s (`01`) | **535.23 ms** | **19.6x** | 64.07 MB (MemTable) |
| `WalRecovery.OpenWal` | 1M records, HMAC-SHA256 | 6.11 s (`01`) | **504.46 ms** | **12.1x** | **65.45 KB** |
| `WalTruncation.TruncateKeep100` | 1M records | 3.22 s (`01`) | **35.16 ms** | **91.6x** | **65.12 KB** |
| `Compaction.Compact100NewValues` | 10K persisted rows | 6.84 ms *(8.78 ms `01`)* | **4.76 ms** | **1.44x** *(1.84x)* | 4.64 MB -> **144.62 KB** |
| `Compaction.Compact100NewValues` | 100K persisted rows | 27.63 ms *(29.24 ms `01`)* | **10.80 ms** | **2.56x** *(2.71x)* | 41.80 MB -> **144.62 KB** |
| `Compaction.Compact100NewValues` | 1M persisted rows | 325.51 ms *(327.44 ms `01`)* | **66.62 ms** | **4.89x** *(4.92x)* | **381.51 MB -> 144.62 KB** |
| `CompactedStoreRecovery` | 10K rows, HMAC-SHA256 | 702.20 us | **579.27 us** | **1.21x** | 141.61 KB -> **80.12 KB** |
| `WriterGrowth.Append1000` | 100K obs, Grow=False | 42.86 us *(92.13 us `01`)* | **29.41 us** | **1.46x** *(3.13x)* | **0 B** |

*`01` = original pre-optimization baseline (`BenchmarkDotNet.Artifacts/optimization/01-baseline`); `B4` = retained-reader checkpoint (`BenchmarkDotNet.Artifacts/optimization/B4-retained-reader-repeat`); full JSON/CSV/Markdown results are saved under `BenchmarkDotNet.Artifacts/part2-tier1/20261202/results/`.*

**What drove these gains (all v1-format compatible):**
- **Single-pass zero-alloc WAL scan/replay & streaming truncation**: 256 KiB pooled `RandomAccess.Read` with struct visitors (`ScanEntries<TVisitor>`) and deferred startup scan (`ScanAndRecover<TVisitor>`).
- **Single-pass streaming compaction with in-flight SHA-256**: 256 KiB pooled `HashedBufferedWriter` computes `Crc64` and `SHA256` on the fly with zero seeks, cached persisted file digests, and `O(N + G)` revision merging, cutting 1M-row compaction allocation by **2,700x** (381.5 MB -> 144.6 KB).
- **Precomputed-midstate `HmacSha256BlockProtector`**: caches RFC 2104 `ipad`/`opad` SHA-256 midstates with zero-allocation managed SHA-256 compression (ARM64 intrinsics + scalar fast path) for records up to 1 KB.
- **Single-buffer WAL append & batched writes**: contiguous `stackalloc` record encoding with reusable `Crc32`, 64 KiB buffered stream for non-`EveryWrite` policies, and batched `AppendValuesBatch`.
- **Dense append array + flat inline-slot `MemTable`**: replaces `SortedDictionary`/`SortedSet` with contiguous `ValueSlot[]` + `Dictionary<int, ValueSlot>`, O(1) bounds/count tracking, and O(log M) range queries.
- **Interpolation + exponential search & zero-copy ranges**: `InterpolationBinarySearch` + `ExponentialUpperBound`, zero-copy `TimeSeriesReader.GetRangeSpan`, cached O(log G) `AtbtDataView.GetRevisions`, and direct unaligned `RevisionEntry` serialization.

### Performance Summary

| Category | Rating | Notes |
|----------|--------|-------|
| **Core Structures** | ⭐⭐⭐⭐⭐ | Sub-nanosecond read operations, zero allocations |
| **Read & Range Operations** | ⭐⭐⭐⭐⭐ | 2.7–3.3 ns retained reads, 152.8 ns persisted range, 182 ns MemTable range (100K obs) |
| **WAL & Store Writes** | ⭐⭐⭐⭐⭐ | 10.1M buffered WAL writes/sec (0 B alloc), 13.4M obs/sec real-data batch ingestion |
| **Compaction & Recovery** | ⭐⭐⭐⭐⭐ | 1M-row compaction in 66.6 ms (145 KB alloc), 1M-record WAL recovery in 57.1 ms |
| **Memory Efficiency** | ⭐⭐⭐⭐⭐ | Zero-alloc hot paths and constant 145 KB compaction footprint |

## File Format (ATBT)

The library uses the **ATBT** (**A**dasko**T**he**B**eAsT **T**ime series) binary format - a purpose-built structure optimized for time series data with O(1) random access and O(log n) date-based queries.

### Format Overview

```
┌─────────────────────────────────────────────────────────────┐
│                    ATBT File Structure                      │
├─────────────────────────────────────────────────────────────┤
│  ┌─────────────────────────────────────────────────────┐    │
│  │ HEADER (64 bytes)                                   │    │
│  │ Magic "ATBT" | Version | Flags | Section Offsets    │    │
│  └─────────────────────────────────────────────────────┘    │
│                           │                                 │
│  ┌─────────────────────────────────────────────────────┐    │
│  │ INDEX SECTION (12 bytes per entry)                  │    │
│  │ [Count][Entry₀][Entry₁]...[Entryₙ]                  │    │
│  │ DateTicks (8B) + ValueOffset (4B)                   │    │
│  └─────────────────────────────────────────────────────┘    │
│                           │                                 │
│  ┌─────────────────────────────────────────────────────┐    │
│  │ VALUES SECTION (24 bytes per entry)                 │    │
│  │ [Value₀][Value₁]...[Valueₙ]                         │    │
│  │ DateTicks (8B) + Decimal Value (16B)                │    │
│  └─────────────────────────────────────────────────────┘    │
│                           │                                 │
│  ┌─────────────────────────────────────────────────────┐    │
│  │ REVISIONS SECTION (optional, variable size)         │    │
│  │ [GroupCount][Group₀][Group₁]...[Groupₙ]             │    │
│  │ Each group: DateTicks (8B) + Count (2B) + Entries   │    │
│  └─────────────────────────────────────────────────────┘    │
│                           │                                 │
│  ┌─────────────────────────────────────────────────────┐    │
│  │ FOOTER (32 bytes)                                   │    │
│  │ ObservationCount | Timestamps | Checksums | "TBTA"  │    │
│  └─────────────────────────────────────────────────────┘    │
└─────────────────────────────────────────────────────────────┘
```

### Header Structure (64 bytes)

| Offset | Size | Field | Description |
|--------|------|-------|-------------|
| 0 | 4 | `Magic` | File signature: `0x41544254` ("ATBT") |
| 4 | 2 | `FormatVersion` | Version number (e.g., `0x0100` for v1.0) |
| 6 | 2 | `Flags` | Feature flags (HasIndex, IsSorted, IsAppendOnly) |
| 8 | 8 | `MetadataOffset` | Byte offset to metadata section |
| 16 | 8 | `IndexOffset` | Byte offset to index section |
| 24 | 8 | `ValuesOffset` | Byte offset to values section |
| 32 | 8 | `FooterOffset` | Byte offset to footer section |
| 40 | 4 | `MetadataLength` | Length of metadata in bytes |
| 44 | 4 | `IndexEntrySize` | Size of each index entry (12) |
| 48 | 4 | `ValueEntrySize` | Size of each value entry (24) |
| 52 | 4 | `RevisionsOffset` | Byte offset to revisions section (0 if none) |
| 56 | 8 | `CreatedTimestamp` | File creation time (UTC ticks) |

### Index Entry Structure (12 bytes)

Enables O(log n) binary search by date:

| Offset | Size | Field | Description |
|--------|------|-------|-------------|
| 0 | 8  | `DateTicks` | DateTime as UTC ticks (100ns precision) |
| 8 | 4  | `ValueOffset` | Byte offset to corresponding value |

### Value Entry Structure (24 bytes)

Stores the actual observation data:

| Offset | Size | Field | Description |
|--------|------|-------|-------------|
| 0 | 8  | `DateTicks` | DateTime as UTC ticks (100ns precision) |
| 8 | 16 | `Value` | Decimal value (28-29 significant digits) |

### Revisions Section (Optional, Variable Size)

Stores revision history for observations. Only present when `HasRevisions` flag is set in header.

**Section Header:**

| Offset | Size | Field | Description |
|--------|------|-------|-------------|
| 0      | 4    | `GroupCount` | Number of revision groups |

**Revision Group (repeats for each observation with revisions):**

| Offset | Size | Field | Description |
|--------|------|-------|-------------|
| 0 | 8 | `DateTicks` | Observation date (UTC ticks) |
| 8 | 2 | `RevisionCount` | Number of revisions for this date |
| 10 | 43×N | `Revisions` | Array of RevisionEntry structures |

**Revision Entry Structure (43 bytes):**

| Offset | Size | Field | Description |
|--------|------|-------|-------------|
| 0 | 8 | `ReleaseDateTicks` | When data was released by provider |
| 8 | 8 | `RevisionDateTicks` | When this revision was recorded |
| 16 | 1 | `HasEmbargoDate` | Whether embargo date is set (0 or 1) |
| 17 | 8 | `EmbargoDateTicks` | Embargo date if HasEmbargoDate=1 |
| 25 | 2 | `Flags` | Revision flags (deleted, embargoed, etc.) |
| 27 | 16 | `Value` | The observation value |

**Deduplication:** When adding revisions, if a new revision has the same content as the previous revision (ignoring `RevisionDateTicks`), it is not stored. This prevents duplicate entries when the same revision is added multiple times.

### Footer Structure (32 bytes)

Maintains file integrity and metadata:

| Offset | Size | Field | Description |
|--------|------|-------|-------------|
| 0 | 8 | `ObservationCount` | Total number of observations |
| 8 | 8 | `LastModifiedTicks` | Last modification time (UTC ticks) |
| 16 | 8 | `DataChecksum` | CRC64 checksum of data section |
| 24 | 4 | `HeaderChecksum` | CRC32 checksum of header |
| 28 | 4 | `MagicReversed` | Footer marker: `0x54425441` ("TBTA") |

### Design Decisions

| Decision | Rationale |
|----------|-----------|
| **Fixed-size structures** | Enables direct memory mapping and pointer arithmetic |
| **Blittable types only** | No marshaling overhead, zero-copy access |
| **Separate index section** | O(log n) date lookups without scanning values |
| **UTC ticks for dates** | Maximum precision (100ns), no timezone ambiguity |
| **Decimal for values** | Financial-grade precision (28-29 digits), no floating-point errors |
| **Dual magic numbers** | Header ("ATBT") and footer ("TBTA") for integrity validation |
| **CRC checksums** | Detect corruption without external tools |

### Storage Efficiency

| Observations | Index Size | Values Size | Total Size | Per Observation |
|--------------|------------|-------------|------------|-----------------|
| 1,000 | 12 KB | 24 KB | ~36 KB | 36 bytes |
| 10,000 | 120 KB | 240 KB | ~360 KB | 36 bytes |
| 100,000 | 1.2 MB | 2.4 MB | ~3.6 MB | 36 bytes |
| 1,000,000 | 12 MB | 24 MB | ~36 MB | 36 bytes |

*Note: Actual file size includes 64-byte header and 32-byte footer overhead.*

---

## Write-Ahead Log (WAL) Architecture

For high-throughput write scenarios, the library provides an LSM-tree inspired storage architecture with Write-Ahead Log (WAL) durability and background compaction.

### Architecture Overview

```
┌─────────────────────────────────────────────────────────────────┐
│                     TimeSeriesStore                             │
│  (High-level facade with unified read/write API)                │
└─────────────────────────────────────────────────────────────────┘
                              │
                              ▼
┌─────────────────────────────────────────────────────────────────┐
│                    CompactionService                            │
│  ┌─────────────┐  ┌─────────────┐  ┌───────────────────────┐    │
│  │   WalFile   │  │  MemTable   │  │ Background Compaction │    │
│  │  (Durable)  │  │ (In-Memory) │  │      Thread           │    │
│  └─────────────┘  └─────────────┘  └───────────────────────┘    │
└─────────────────────────────────────────────────────────────────┘
                              │
                              ▼
┌─────────────────────────────────────────────────────────────────┐
│              Optimized ATBT File (Read-Optimized)               │
│          TimeSeriesWriter / TimeSeriesReader                    │
└─────────────────────────────────────────────────────────────────┘
```

### How It Works

1. **Write Path (Fast)**
   - All writes go to the WAL first (sequential append, O(1))
   - Data is immediately available in the MemTable (in-memory sorted buffer)
   - WAL ensures durability - data survives crashes

2. **Read Path (Two-Layer)**
   - First check MemTable (most recent writes)
   - Fall back to optimized ATBT file (historical data)
   - Merged results returned to caller

3. **Background Compaction**
   - Periodically freezes MemTable and creates a new one
   - Merges frozen MemTable with existing ATBT file
   - Atomic file swap ensures consistency
   - Truncates WAL after successful compaction

### Usage

```csharp
using AdaskoTheBeAsT.TimeSeries.Serialization;

// Create store with WAL durability
var options = new TimeSeriesOptions
{
    EnableBackgroundCompaction = true,
    MemTableFlushThresholdBytes = 4 * 1024 * 1024, // 4MB
    MemTableMaxEntries = 10_000,
    CompactionCheckInterval = TimeSpan.FromSeconds(30),
};

using var store = new TimeSeriesStore("mydata", options);

// Fast writes (WAL + MemTable)
store.Append(DateTime.UtcNow, 123.45m);

// Batch writes
var observations = new (DateTime, decimal)[]
{
    (DateTime.UtcNow.AddDays(1), 124.56m),
    (DateTime.UtcNow.AddDays(2), 125.67m),
};
store.AppendBatch(observations);

// Reads (MemTable → ATBT file)
if (store.TryGetValue(0, out var value))
{
    Console.WriteLine($"Value: {value}");
}

// Force compaction (flush MemTable to ATBT)
store.Flush();

// Get all data after compaction
var all = store.GetAll();
```

### Configuration Presets

```csharp
// Default - balanced performance
var defaultOptions = TimeSeriesOptions.Default;

// High throughput - larger buffers, less frequent compaction
var highThroughput = TimeSeriesOptions.HighThroughput;

// High durability - smaller buffers, sync on write
var highDurability = TimeSeriesOptions.HighDurability;
```

| Preset | MemTable Size | Max Entries | WAL Sync | Use Case |
|--------|---------------|-------------|----------|----------|
| **Default** | 4 MB | 10,000 | No | General purpose |
| **HighThroughput** | 16 MB | 100,000 | No | Bulk ingestion |
| **HighDurability** | 1 MB | 1,000 | Yes | Critical data |

### WAL File Format (.atbt.wal)

```
┌─────────────────────────────────────────────────────────────┐
│                    WAL File Structure                       │
├─────────────────────────────────────────────────────────────┤
│  ┌─────────────────────────────────────────────────────┐    │
│  │ FILE HEADER (32 bytes)                              │    │
│  │ Magic "ATBW" | Version | Flags | FirstSeqNum | Time │    │
│  └─────────────────────────────────────────────────────┘    │
│                           │                                 │
│  ┌─────────────────────────────────────────────────────┐    │
│  │ ENTRY₀ (29 bytes header + payload)                  │    │
│  │ SeqNum | Type | Index | Timestamp | Size | CRC32    │    │
│  │ [Payload bytes...]                                  │    │
│  └─────────────────────────────────────────────────────┘    │
│                           │                                 │
│  ┌─────────────────────────────────────────────────────┐    │
│  │ ENTRY₁ ...                                          │    │
│  └─────────────────────────────────────────────────────┘    │
│                           │                                 │
│  ┌─────────────────────────────────────────────────────┐    │
│  │ ENTRYₙ ...                                          │    │
│  └─────────────────────────────────────────────────────┘    │
└─────────────────────────────────────────────────────────────┘
```

### WAL Entry Types

| Type | Value | Description |
|------|-------|-------------|
| `AddValue` | 1 | New observation (date + value) |
| `AddRevision` | 2 | Revision to existing observation |
| `DeleteValue` | 3 | Logical delete of observation |
| `Checkpoint` | 4 | Compaction checkpoint marker |

### Recovery Process

On startup, `TimeSeriesStore` automatically:

1. Opens WAL file and reads all entries after last checkpoint
2. Replays entries into MemTable to restore state
3. Resumes normal operation

```csharp
// Recovery is automatic
using var store = new TimeSeriesStore("mydata", options);
// MemTable now contains all uncommitted data from WAL
```

### Benefits

| Benefit | Description |
|---------|-------------|
| **Fast Writes** | Sequential WAL appends, no random I/O |
| **Durability** | WAL survives crashes, data never lost |
| **Non-blocking Reads** | Background compaction doesn't block queries |
| **Memory Efficiency** | MemTable flushes to disk when threshold reached |
| **Atomic Updates** | File swap ensures consistency |

### When to Use WAL vs Direct Writer

| Scenario | Recommended |
|----------|-------------|
| High-frequency writes (>1000/sec) | `TimeSeriesStore` (WAL) |
| Bulk historical data import | `TimeSeriesWriter` (direct) |
| Read-heavy workload | `TimeSeriesReader` (direct) |
| Mixed read/write with durability | `TimeSeriesStore` (WAL) |
| Simple append-only logging | `TimeSeriesWriter` (direct) |

---

## Extensibility & Hook Points

### Byte Source Abstraction (`IAtbtByteSource`)

The library provides a pluggable byte source abstraction for reading ATBT data from various sources:

```csharp
public unsafe interface IAtbtByteSource : IDisposable
{
    long Length { get; }
    byte* AcquirePointer();
    void ReleasePointer();
}
```

**Built-in implementations:**

| Implementation | Use Case |
|----------------|----------|
| `MemoryMappedByteSource` | Reading from files on disk (default) |
| `PinnedMemoryByteSource` | Reading from in-memory buffers (e.g., FASTER, SQLite blobs, network payloads) |

**Custom byte source example:**

```csharp
// Read from a pinned byte array (e.g., from FASTER, SQLite, or network)
ReadOnlyMemory<byte> data = GetDataFromExternalSource();
using var source = new PinnedMemoryByteSource(data);
using var view = new AtbtDataView(source, ownsSource: true);

// Access data with zero-copy
var values = view.GetValuesSpan();
var latest = view.GetValueAt((int)view.ObservationCount - 1);
```

### Block Protection (`IBlockProtector`)

Pluggable integrity protection for WAL entries:

```csharp
public interface IBlockProtector
{
    int TagLength { get; }
    IntegrityCheckResult Protect(ReadOnlySpan<byte> header, ReadOnlySpan<byte> payload, Span<byte> destination);
    IntegrityCheckResult Verify(ReadOnlySpan<byte> header, ReadOnlySpan<byte> payload, ReadOnlySpan<byte> expectedTag);
}
```

**Built-in implementations:**

| Implementation | Tag Size | Use Case |
|----------------|----------|----------|
| `NoOpBlockProtector` | 0 bytes | No additional protection (CRC only) |
| `HmacSha256BlockProtector` | 1-32 bytes | Cryptographic integrity with secret key |

**HMAC protection example:**

```csharp
// Enable HMAC-SHA256 protection for WAL entries
var key = RandomNumberGenerator.GetBytes(32);
var protector = new HmacSha256BlockProtector(key, tagLength: 16);

var options = new WalIntegrityOptions
{
    EnableChecksums = true,
    BlockProtector = protector,
};
```

---

## Data Integrity

### CRC Checksums

The library uses industry-standard CRC algorithms for data integrity:

| Location | Algorithm | Purpose |
|----------|-----------|---------|
| **ATBT Footer** | CRC-64 | Validates entire data section integrity |
| **ATBT Header** | CRC-32 | Validates header integrity |
| **WAL Entries** | CRC-32 | Per-entry validation during recovery |

CRC checksums are computed incrementally during writes and verified on read operations.

### HMAC-SHA256 Protection

For scenarios requiring cryptographic integrity (tamper detection):

```csharp
// Create protector with 256-bit key
var key = new byte[32]; // Your secret key
var protector = new HmacSha256BlockProtector(key, tagLength: 32);

// Configure WAL with HMAC protection
var walOptions = new WalIntegrityOptions
{
    EnableChecksums = true,      // CRC for fast validation
    BlockProtector = protector,  // HMAC for cryptographic integrity
};
```

**Security features:**
- **Constant-time comparison** - Prevents timing attacks via `CryptographicOperations.FixedTimeEquals`
- **Configurable tag length** - 1-32 bytes (trade-off between security and space)
- **Precomputed RFC 2104 midstates** - Zero-allocation SHA-256 fast path (ARM64 intrinsics + scalar) for WAL records up to 1 KB, with `IncrementalHash` fallback for larger payloads

---

## Roadmap

### Planned Improvements

| Feature | Status | Description |
|---------|--------|-------------|
| **Pinned Byte Array Support** | ✅ Complete | `IAtbtByteSource` abstraction with `PinnedMemoryByteSource` for reading from pinned byte arrays |
| **Microsoft.FASTER.Core Integration** | ⏳ Waiting | Future integration with [Microsoft.FASTER.Core](https://github.com/microsoft/FASTER) - waiting for [PR #953](https://github.com/microsoft/FASTER/pull/953) to be merged |
| **Unified Series Storage** | 📋 Planned | Moving away from storing series separately - single unified storage model |

### Future Architecture

The planned FASTER integration will enable:
- **Hybrid log storage** - Hot data in memory, cold data on disk
- **Concurrent access** - Lock-free reads with minimal write contention
- **Larger-than-memory datasets** - Seamless handling of datasets exceeding available RAM

---

## Building

```bash
dotnet build
```

## Sample Data

The `Content` folder contains sample exchange rate time series data for testing. You can download fresh data from the following sources:

### NBP (National Bank of Poland) - PLN/USD Rates

```powershell
# Download quarterly data (replace YYYY and Q with desired year/quarter)
curl -o Content/nbp_usd_pln_2024_q1.json "https://api.nbp.pl/api/exchangerates/rates/a/usd/2024-01-01/2024-03-31/?format=json"

# Download last 255 trading days
curl -o Content/nbp_usd_pln_last255.json "https://api.nbp.pl/api/exchangerates/rates/a/usd/last/255/?format=json"
```

### ECB (European Central Bank) - EUR Rates

Download CSV files from [ECB Data Portal](https://data.ecb.europa.eu/):
- EUR/PLN: Search for "EXR.D.PLN.EUR.SP00.A"
- EUR/USD: Search for "EXR.D.USD.EUR.SP00.A"

### Historical NBP XLS Files (1984-2001)

Download from [NBP Archive](https://nbp.pl/statystyka-i-sprawozdawczosc/kursy/archiwum-kursow-srednich-tabela-a/):
```powershell
# Example for 1984
curl -o Content/archiwum_tab_a_1984.xls "https://static.nbp.pl/dane/kursy/Archiwum/archiwum_tab_a_1984.xls"
```

See `Content/README.md` for detailed data format documentation.

## Running Tests

```bash
# Unit tests
dotnet test test/unit/AdaskoTheBeAsT.TimeSeries.Serialization.UnitTests

# Integration tests
dotnet test test/integ/AdaskoTheBeAsT.TimeSeries.Serialization.IntegrationTests

# Baseline correctness and real process-termination crash validation
dotnet run -c Release --project test/performance/AdaskoTheBeAsT.TimeSeries.Serialization.PerformanceTests -- --validate-baseline
dotnet run -c Release --project test/performance/AdaskoTheBeAsT.TimeSeries.Serialization.PerformanceTests -- --validate-crashes

# Reproducible warmed baseline benchmarks
dotnet run -c Release --project test/performance/AdaskoTheBeAsT.TimeSeries.Serialization.PerformanceTests -- --baseline --filter *

# Quick benchmarks (rapid verification - ~1 minute)
dotnet run -c Release --project test/performance/AdaskoTheBeAsT.TimeSeries.Serialization.PerformanceTests -- --filter * --quick
```

## License

This project is licensed under the AGPL License - see the LICENSE file for details.

## Author

Adam "AdaskoTheBeAsT" Pluciński
