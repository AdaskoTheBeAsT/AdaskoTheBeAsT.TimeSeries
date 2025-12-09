# AdaskoTheBeAsT.TimeSeries

<div align="center">

<img src="logo.svg" alt="AdaskoTheBeAsT.TimeSeries Logo" width="400">

<br><br>

[![.NET](https://img.shields.io/badge/.NET-10.0-512BD4?style=flat-square&logo=dotnet)](https://dotnet.microsoft.com/)
[![License](https://img.shields.io/badge/License-AGPLv3-green?style=flat-square)](LICENSE)
[![Platform](https://img.shields.io/badge/Platform-Windows%20%7C%20Linux%20%7C%20macOS-blue?style=flat-square)](https://github.com/AdaskoTheBeAsT/AdaskoTheBeAsT.TimeSeries)

**A blazing-fast, zero-allocation time series serialization library for .NET**

Sub-nanosecond reads | 7.6M writes/sec | Memory-mapped I/O | Cross-platform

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

- **Zero-allocation read operations** - Core structure reads are sub-nanosecond
- **High-throughput writes** - Up to 7.6 million observations per second
- **Memory-mapped file support** - Efficient access to large time series files
- **O(log n) binary search** - Consistent performance across all dataset sizes
- **Compact binary format (ATBT)** - Efficient storage with index support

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

### Performance Summary

| Category | Rating | Notes |
|----------|--------|-------|
| **Core Structures** | ⭐⭐⭐⭐⭐ | Sub-nanosecond read operations, zero allocations |
| **Read Operations** | ⭐⭐⭐⭐⭐ | Instantaneous direct access, excellent span support |
| **Write Operations** | ⭐⭐⭐⭐⭐ | ~7.6M observations/sec write throughput |
| **Memory Efficiency** | ⭐⭐⭐⭐⭐ | Minimal allocations, constant overhead |
| **Binary Search** | ⭐⭐⭐⭐⭐ | O(log n) consistent performance across all cases |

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
- **Incremental hashing** - Efficient for large payloads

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

# Performance benchmarks (full - ~15-20 minutes)
dotnet run -c Release --project test/performance/AdaskoTheBeAsT.TimeSeries.Serialization.PerformanceTests -- --filter *

# Quick benchmarks (rapid verification - ~1 minute)
dotnet run -c Release --project test/performance/AdaskoTheBeAsT.TimeSeries.Serialization.PerformanceTests -- --filter * --quick
```

## License

This project is licensed under the AGPL License - see the LICENSE file for details.

## Author

Adam "AdaskoTheBeAsT" Pluciński
