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

### Performance Evolution: Baseline Through Every Optimization Stage

Every optimization stage was validated independently with safety/crash tests and warmed `--baseline` benchmarks (`DOTNET_TieredCompilation=0`, 1 launch, 5 warmups, 15 measurement iterations, Windows 11, 13th Gen Intel Core i9-13980HX). All improvements keep **100% v1 binary format compatibility** and full durability/integrity guarantees.

#### Optimization Milestones

| Stage | Runtime | What Changed | Saved Evidence |
|-------|---------|--------------|----------------|
| **`01-baseline`** | .NET 10.0 | Original pre-optimization baseline (160 cases) | [`docs/performance-baseline-20261004.md`](docs/performance-baseline-20261004.md) · `optimization/01-baseline/` |
| **`01c` Recovery** | .NET 10.0 | Crash-safe v1 compaction journal, recovery cutoff/floor, whole-file SHA-256 verification, durability barriers *(deliberate correctness-first cost before optimizing)* | [`docs/performance-recovery-20261004.md`](docs/performance-recovery-20261004.md) · `optimization/01c-recovery-correctness*` |
| **`A2a` WAL Recovery** | .NET 10.0 | Strict fail-closed WAL validation, durable incomplete-tail repair, cached file length, reused CRC32 & fixed scratch buffers | [`docs/performance-wal-recovery-20261004.md`](docs/performance-wal-recovery-20261004.md) · `optimization/A2a-wal-recovery-final/` |
| **`B2` Pooled Digest** | .NET 10.0 | Pooled whole-file SHA-256 streaming during compacted startup & compaction | `optimization/B2-pooled-digest-repeat/` |
| **`B4a` Retained Readers** | .NET 10.0 | Coordinator-scoped retained `TimeSeriesReader` per persisted ATBT generation *(trades ~0.12 ms at small-store open for 2,300x faster point reads)* | [`docs/performance-readers-20261005.md`](docs/performance-readers-20261005.md) · `optimization/B4-retained-reader-repeat/` |
| **`Part 1` (.NET 11.0)** | .NET 11.0 | Fixed all Part 1 correctness bugs (embargo/revision visibility, binary search bounds, WAL/compaction edge cases) on `.NET 11.0.0` | `correctness-check/20261202/results/` |
| **`Part 2` Tier 1** | .NET 11.0 | Single-pass zero-alloc WAL scan/replay/truncation, single-pass streaming compaction + in-flight SHA-256, precomputed-midstate HMAC-SHA256, single-buffer batched WAL appends, dense+flat `MemTable`, interpolation + exponential search & zero-copy `GetRangeSpan` | `part2-tier1/20261202/results/` |

#### 1. WAL Recovery, Startup & Truncation (1,000,000 Records)

| Benchmark | `01-baseline` | `01c` Recovery | `A2a` WAL | `Part 2` (.NET 11) | Total Gain (`01` -> `Part 2`) |
|-----------|--------------:|---------------:|----------:|-------------------:|------------------------------:|
| `OpenWal` (1M, No-HMAC) | 3.81 s *(210.5 MB)* | 4.05 s *(210.5 MB)* | 297.02 ms *(187.6 MB)* | **29.57 ms** *(65.0 KB)* | **129.0x faster · 3,314x less alloc** |
| `OpenWal` (1M, HMAC-SHA256) | 6.11 s *(591.9 MB)* | 4.93 s *(591.9 MB)* | 1.08 s *(569.0 MB)* | **504.46 ms** *(65.5 KB)* | **12.1x faster · 9,261x less alloc** |
| `RecoverStore` (1M, No-HMAC) | 8.48 s *(489.6 MB)* | 8.62 s *(489.6 MB)* | 933.92 ms *(443.8 MB)* | **57.12 ms** *(64.1 MB)* | **148.4x faster · 7.6x less alloc** |
| `RecoverStore` (1M, HMAC-SHA256) | 10.48 s *(1.22 GB)* | 15.01 s *(1.22 GB)* | 2.44 s *(1.18 GB)* | **535.23 ms** *(64.1 MB)* | **19.6x faster · 19.6x less alloc** |
| `TruncateKeep100` (1M) | 3.22 s *(23.8 KB)* | 3.07 s *(28.9 KB)* | 225.50 ms *(26.6 KB)* | **35.16 ms** *(65.1 KB)* | **91.6x faster** |

#### 2. Compaction & Compacted Store Startup

| Benchmark | `01-baseline` | `01c` Recovery | `B2` Digest | `B4a` Reader | `Part 1` (.NET 11) | `Part 2` (.NET 11) | Total Gain |
|-----------|--------------:|---------------:|------------:|-------------:|-------------------:|-------------------:|-----------:|
| `Compact100NewValues` (10K) | 8.78 ms *(4.62 MB)* | 14.62 ms *(4.64 MB)* | 13.56 ms *(4.64 MB)* | 10.02 ms *(4.64 MB)* | 6.84 ms *(4.64 MB)* | **4.76 ms** *(144.6 KB)* | **1.84x vs `01` · 3.07x vs `01c` · 33x less alloc** |
| `Compact100NewValues` (100K) | 29.24 ms *(41.79 MB)* | 39.33 ms *(41.80 MB)* | 34.24 ms *(41.80 MB)* | 33.25 ms *(41.80 MB)* | 27.63 ms *(41.80 MB)* | **10.80 ms** *(144.6 KB)* | **2.71x vs `01` · 3.64x vs `01c` · 296x less alloc** |
| `Compact100NewValues` (1M) | 327.44 ms *(381.5 MB)* | 389.80 ms *(381.5 MB)* | 328.18 ms *(381.5 MB)* | 341.99 ms *(381.5 MB)* | 325.51 ms *(381.5 MB)* | **66.62 ms** *(144.6 KB)* | **4.92x vs `01` · 5.85x vs `01c` · 2,701x less alloc** |
| `RecoverCompacted` (10K, No-HMAC) | — | 1.28 ms *(65.7 KB)* | 406.14 us *(61.0 KB)* | 524.28 us *(61.8 KB)* | 556.73 us *(62.3 KB)* | **531.98 us** *(79.9 KB)* | **2.40x vs `01c`** *(retains reader)* |
| `RecoverCompacted` (10K, HMAC) | — | 1.46 ms *(145.1 KB)* | 537.41 us *(140.4 KB)* | 670.67 us *(141.1 KB)* | 702.20 us *(141.6 KB)* | **579.27 us** *(80.1 KB)* | **2.52x vs `01c` · 1.8x less alloc** |
| `RecoverCompacted` (1M, No-HMAC) | — | 40.44 ms *(65.9 KB)* | 20.25 ms *(61.1 KB)* | 20.92 ms *(61.8 KB)* | 20.14 ms *(62.3 KB)* | **19.56 ms** *(79.9 KB)* | **2.07x vs `01c`** |
| `RecoverCompacted` (1M, HMAC) | — | 42.03 ms *(145.2 KB)* | 20.45 ms *(140.4 KB)* | 20.99 ms *(141.2 KB)* | 20.23 ms *(141.7 KB)* | **19.73 ms** *(80.2 KB)* | **2.13x vs `01c` · 1.8x less alloc** |

*Note: `01c` added crash-safe compaction journaling and whole-file SHA-256 verification (introducing `CompactedStoreRecovery` and raising 1M compaction from 327 ms to 390 ms); `B2` halved compacted startup via pooled digest streaming; `B4a` added ~120 us to small-store startup to retain the mapped reader; `Part 2` replaced the full-file reload/sort/rewrite compaction pipeline with single-pass streaming merge + in-flight SHA-256, dropping 1M compaction to **66.62 ms** and constant **144.6 KB** allocation.*

#### 3. Store Queries, MemTable & Revisions (100K Observations / 1K Revisions)

| Benchmark | `01-baseline` *(or Pre-B4)* | `B4a` Reader | `Part 1` (.NET 11) | `Part 2` (.NET 11) | Total Gain |
|-----------|----------------------------:|-------------:|-------------------:|-------------------:|-----------:|
| `StoreQuery.FileReads1000` | 147.41 us *(728 B)* | 42.8 ns *(0 B)* | 42.8 ns *(0 B)* | **27.9 ns** *(0 B)* | **5,291x faster · 0 B alloc** |
| `StoreQuery.FileRange100` | 143.52 us *(15.45 KB)* | 2.55 us *(14.70 KB)* | 2.28 us *(14.70 KB)* | **152.8 ns** *(2.37 KB)* | **939x faster · 6.5x less alloc** |
| `StoreQuery.MemoryReads1000` | 146.3 ns *(0 B)* | 143.9 ns *(0 B)* | 151.3 ns *(0 B)* | **27.0 ns** *(0 B)* | **5.43x faster · 0 B alloc** |
| `StoreQuery.MemoryRange100` | 11.47 ms *(2.69 MB)* | — | 9.16 ms *(2.69 MB)* | **182.0 ns** *(2.37 KB)* | **63,035x faster · 1,163x less alloc** |
| `StoreQuery.MemoryRangeWide` | 98.85 ms *(4.60 MB)* | — | 74.10 ms *(4.53 MB)* | **19.95 us** *(234.4 KB)* | **4,955x faster · 20x less alloc** |
| `StoreQuery.MemoryLatest` | 565.65 us *(391.4 KB)* | — | 434.38 us *(391.4 KB)* | **25.9 ns** *(0 B)* | **21,831x faster · 0 B alloc** |
| `StoreQuery.RetainedReaderReads1000` | 4.7 ns *(0 B)* | 4.0 ns *(0 B)* | 3.3 ns *(0 B)* | **3.3 ns** *(0 B)* | **1.40x faster · 0 B alloc** |
| `StoreRevision.ReadHistory` (Persisted, 1K) | 146.84 us *(138.8 KB, pre-B4)* | 25.20 us *(138.1 KB)* | 18.70 us *(138.1 KB)* | **1.81 us** *(42.0 KB)* | **81.1x vs pre-B4 · 3.3x less alloc** |
| `StoreRevision.ReadHistory` (MemTable, 1K) | 37.16 us *(96.3 KB, pre-B4)* | 26.21 us *(96.1 KB)* | 25.35 us *(96.1 KB)* | **6.07 us** *(42.0 KB)* | **6.12x vs pre-B4 · 2.3x less alloc** |
| `MemTable.Insert1000` | 247.2 ns *(72 B)* | — | 226.3 ns *(72 B)* | **19.7 ns** *(0 B)* | **12.5x faster · 0 B alloc** |
| `MemTable.RandomReads1000` | 140.5 ns *(0 B)* | — | 133.1 ns *(0 B)* | **15.6 ns** *(0 B)* | **9.02x faster · 0 B alloc** |
| `MemTable.CreateSnapshot` | 2.17 ms *(4.61 MB)* | — | 1.72 ms *(4.61 MB)* | **854.20 us** *(4.61 MB)* | **2.54x faster** |

#### 4. WAL Writes, Real NBP Data Ingestion & Writer Growth

| Benchmark | `01-baseline` | `A2a` WAL | `Part 1` (.NET 11) | `Part 2` (.NET 11) | Total Gain (`01` -> `Part 2`) |
|-----------|--------------:|----------:|-------------------:|-------------------:|------------------------------:|
| `Wal.AppendValues100` (Buffered, No-HMAC) | 8.53 us *(0 B)* | 7.76 us *(0 B)* | 6.69 us *(32 B)* | **98.9 ns** *(0 B, ~10.1M ops/s)* | **86.3x faster · 0 B alloc** |
| `Wal.AppendValues100` (Buffered, HMAC) | 11.53 us *(290 B)* | 8.00 us *(290 B)* | 9.33 us *(322 B)* | **476.9 ns** *(0 B, ~2.1M ops/s)* | **24.2x faster · 0 B alloc** |
| `RealData.StoreBatch` (5,811 NBP, Buffered) | 41.99 ms *(408.8 KB)* | — | 37.89 ms *(590.2 KB)* | **433.31 us** *(181.6 KB, ~13.4M obs/s)* | **96.9x faster · 2.3x less alloc** |
| `RealData.StoreBatch` (5,811 NBP, WriteThrough) | 1.27 s *(408.8 KB)* | — | 993.02 ms *(590.2 KB)* | **975.05 us** *(181.6 KB, ~6.0M obs/s)* | **1,303x faster · 2.3x less alloc** |
| `RealData.WriterBatch` (5,811 NBP, Buffered) | 72.30 us *(0 B)* | — | 60.89 us *(0 B)* | **54.41 us** *(0 B, ~106.8M obs/s)* | **1.33x faster · 0 B alloc** |
| `WriterGrowth.Append1000` (100K, Grow=False) | 92.13 us *(0 B)* | — | 42.86 us *(0 B)* | **29.41 us** *(0 B)* | **3.13x faster · 0 B alloc** |
| `WriterGrowth.Append1000` (1M, Grow=True) | 79.82 ms *(45.78 MB)* | — | 34.86 ms *(9.19 KB)* | **34.87 ms** *(9.13 KB)* | **2.29x faster · 5,134x less alloc** |

*Every stage artifact is preserved under `BenchmarkDotNet.Artifacts/` (`optimization/*`, `correctness-check/20261202/`, `part2-tier1/20261202/`). In the final comparison, Part 2 beats `correctness-check/20261202` in **52/67** comparable cases, `01-baseline` in **62/64** cases, and `B4a` in **26/27** cases (0 regressions).*

**What drove the Part 2 Tier 1 leap (all v1-format compatible):**
- **Single-pass zero-alloc WAL scan/replay & streaming truncation**: 256 KiB pooled `RandomAccess.Read` with struct visitors (`ScanEntries<TVisitor>`) and deferred startup scan (`ScanAndRecover<TVisitor>`).
- **Single-pass streaming compaction with in-flight SHA-256**: 256 KiB pooled `HashedBufferedWriter` computes `Crc64` and `SHA256` on the fly with zero seeks, cached persisted file digests, and `O(N + G)` revision merging, cutting 1M-row compaction allocation by **2,701x** (381.5 MB -> 144.6 KB).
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

### How This Compares to Commercial & Specialized Databases

Because **AdaskoTheBeAsT.TimeSeries** is an **in-process embedded storage engine** (not a networked database server), comparing it fairly with specialized or commercial time-series systems requires separating raw per-core storage speed from full database-server features.

#### Where It Matches or Beats Specialized & Commercial Engines

| Workload | AdaskoTheBeAsT.TimeSeries (`Part 2`, .NET 11) | Comparable Systems (Typical Published Ranges) | Context |
|----------|-----------------------------------------------|-----------------------------------------------|---------|
| **Point read (warmed mmap)** | **2.7–28 ns** *(0 B alloc)* | **kdb+ (in-process mmap)**, **LMDB**, **Chronicle Queue**: ~5–50 ns; networked TSDBs (QuestDB, ClickHouse, TimescaleDB, InfluxDB): ~50–500 us | In-process memory-mapped access avoids TCP/IPC, serialization, and SQL parsing overhead. |
| **100-row range slice (100K obs)** | **152.8 ns** persisted / **182.0 ns** MemTable | **kdb+ / DuckDB / QuestDB** (in-process): hundreds of ns to a few us | Zero-copy `Span<ValueEntry>` with interpolation + exponential search operates at native cache speed. |
| **Single-stream WAL / batch writes** | **10.1M ops/s** buffered WAL (0 B alloc), **13.4M obs/s** `StoreBatch` buffered, **6.0M obs/s** `StoreBatch` WriteThrough (5,811-row batch), **106.8M obs/s** direct `TimeSeriesWriter` | **Chronicle Queue** (~5–20M msgs/s buffered), **QuestDB** (~1–4M rows/s per ILP stream), **ClickHouse** (~1–10M rows/s bulk insert), **InfluxDB** (~500K–2M pts/s), **TimescaleDB** (~100K–500K rows/s) | Per-core single-series ingestion is in the top tier of specialized engines. `WriteThrough` amortizes one OS flush across a batch; single-row `fsync` on any system is hardware-bound (~30–200 us on NVMe). |
| **WAL scan & crash recovery** | **33.8M rec/s** scan (`OpenWal`), **17.5M rec/s** full replay (57.1 ms for 1M records); **1.9M rec/s** with HMAC-SHA256 | **RocksDB / SQLite WAL / Chronicle**: ~1–15M records/s depending on record size & integrity checks | Every record is CRC32-verified (plus optional HMAC-SHA256) with single-pass pooled I/O. |
| **1M-row compaction** | **66.6 ms** (~15M rows/s, ~540 MB/s output), **145 KB** heap alloc, with simultaneous CRC64 + SHA-256 | **RocksDB / LSM compaction**: hundreds of MB/s per thread (~10–20M small rows/s) | Streaming merge with in-flight hashing keeps GC pressure essentially flat. |
| **Native bitemporal / embargo history** | Built-in `RevisionEntry` with release, revision, and embargo timestamps + O(log G) lookups | Commercial financial stores (**kdb+**, **ArcticDB**, **OneTick**); rarely native in generic TSDBs (InfluxDB, QuestDB, Prometheus) | First-class support for revised financial & macroeconomic series (e.g., NBP/ECB releases and embargoes). |

#### Where Commercial & Specialized TSDBs Still Have Advantages (Honest Trade-Offs)

- **On-disk compression**: ATBT v1 uses fixed-width uncompressed **36 bytes/observation** (12 B index + 24 B `DateTime` + 128-bit exact `decimal`). Columnar TSDBs (QuestDB, ClickHouse, InfluxDB, TimescaleDB, ArcticDB) compress 64-bit `double`/int64 streams with Delta-of-Delta / Gorilla / Chimp / Zstd to **~1.5–6 bytes/observation** (6x–20x smaller on disk, which matters strongly once datasets exceed RAM). Exact 128-bit `decimal` precision is an intentional trade-off for financial accuracy.
- **Analytical query engine & SIMD**: Systems like kdb+, QuestDB, ClickHouse, and DuckDB execute SQL/q queries with SIMD-vectorized aggregations (VWAP, OHLC rollups, ASOF joins, window functions) across billions of rows and many columns. This library is a low-level single-series storage and serialization engine rather than a query engine.
- **Multi-series partitioning & bounded compaction**: ATBT v1 stores one series per file and rewrites the persisted file on compaction (66 ms at 1M rows, scaling linearly with file size). Commercial TSDBs partition time into immutable segments so compaction stays bounded on 100M+ row histories (planned for opt-in segmented v2).
- **Multi-writer concurrency & group commit**: `CompactionService` currently coordinates reads, writes, and compaction under a coarse lock without cross-thread WAL group commit. Commercial databases provide MVCC/lock-free concurrent readers, group-commit WALs, replication, tiered object storage, and clustering.
- **Benchmark conditions**: All benchmarks above measure warmed OS page-cache performance on a single machine (standard for microbenchmarks and documented in `docs/performance-*.md`), not cold-disk or distributed multi-node throughput.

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
