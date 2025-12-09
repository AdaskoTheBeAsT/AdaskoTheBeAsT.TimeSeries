using System;

namespace AdaskoTheBeAsT.TimeSeries.Serialization;

/// <summary>
/// Configuration options for time series storage.
/// </summary>
public sealed class TimeSeriesOptions
{
    /// <summary>
    /// Default options instance.
    /// </summary>
    public static TimeSeriesOptions Default { get; } = new();

    /// <summary>
    /// Options optimized for high write throughput (less durability).
    /// </summary>
    public static TimeSeriesOptions HighThroughput { get; } = new()
    {
        WalSyncOnWrite = false,
        WalDurabilityOptions = new DurabilityOptions
        {
            FlushPolicy = FlushPolicy.None,
            EnableFsync = false,
            UseWriteThrough = false,
            FlushInterval = TimeSpan.Zero,
        },
        WalIntegrityOptions = WalIntegrityOptions.Default.Clone(),
        MemTableFlushThresholdBytes = 16 * 1024 * 1024,
        MemTableMaxEntries = 50_000,
        CompactionCheckInterval = TimeSpan.FromMinutes(1),
    };

    /// <summary>
    /// Options optimized for maximum durability.
    /// </summary>
    public static TimeSeriesOptions HighDurability { get; } = new()
    {
        WalSyncOnWrite = true,
        WalDurabilityOptions = new DurabilityOptions
        {
            FlushPolicy = FlushPolicy.EveryWrite,
            EnableFsync = true,
            UseWriteThrough = true,
            FlushInterval = TimeSpan.Zero,
        },
        WalIntegrityOptions = WalIntegrityOptions.Default.Clone(),
        MemTableFlushThresholdBytes = 1024 * 1024,
        MemTableMaxEntries = 1_000,
        CompactionCheckInterval = TimeSpan.FromSeconds(10),
        CompactOnClose = true,
    };

    /// <summary>
    /// Gets or sets the MemTable memory threshold before flushing (default: 4MB).
    /// </summary>
    public long MemTableFlushThresholdBytes { get; set; } = 4 * 1024 * 1024;

    /// <summary>
    /// Gets or sets the maximum number of MemTable entries before flushing (default: 10,000).
    /// </summary>
    public int MemTableMaxEntries { get; set; } = 10_000;

    /// <summary>
    /// Gets or sets the maximum WAL file size before truncation (default: 64MB).
    /// </summary>
    public long WalMaxSizeBytes { get; set; } = 64 * 1024 * 1024;

    /// <summary>
    /// Gets or sets whether to fsync after each WAL write for durability (default: true).
    /// </summary>
    public bool WalSyncOnWrite { get; set; } = true;

    /// <summary>
    /// Gets or sets WAL durability controls (flush policy/fsync knobs).
    /// </summary>
    public DurabilityOptions WalDurabilityOptions { get; set; } = DurabilityOptions.Default;

    /// <summary>
    /// Gets or sets WAL integrity controls (checksums/HMAC).
    /// </summary>
    public WalIntegrityOptions WalIntegrityOptions { get; set; } = WalIntegrityOptions.Default.Clone();

    /// <summary>
    /// Gets or sets the compaction check interval (default: 30 seconds).
    /// </summary>
    public TimeSpan CompactionCheckInterval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Gets or sets whether to run compaction on close (default: true).
    /// </summary>
    public bool CompactOnClose { get; set; } = true;

    /// <summary>
    /// Gets or sets whether to enable background compaction thread (default: true).
    /// </summary>
    public bool EnableBackgroundCompaction { get; set; } = true;

    /// <summary>
    /// Gets or sets the initial capacity for the main data file (default: 10,000).
    /// </summary>
    public int InitialCapacity { get; set; } = 10_000;
}
