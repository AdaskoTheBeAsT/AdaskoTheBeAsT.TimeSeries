using System;

namespace AdaskoTheBeAsT.TimeSeries.Serialization;

/// <summary>
/// Durability controls for file I/O (fsync/flush policies).
/// </summary>
public sealed class DurabilityOptions
{
    /// <summary>
    /// Default durability: flush every write with fsync using write-through handles.
    /// </summary>
    public static DurabilityOptions Default => new();

    /// <summary>
    /// Controls when to flush writes.
    /// </summary>
    public FlushPolicy FlushPolicy { get; set; } = FlushPolicy.EveryWrite;

    /// <summary>
    /// Flush interval used when <see cref="FlushPolicy.Batch"/> is selected.
    /// </summary>
    public TimeSpan FlushInterval { get; set; } = TimeSpan.Zero;

    /// <summary>
    /// Whether to request fsync when flushing.
    /// </summary>
    public bool EnableFsync { get; set; } = true;

    /// <summary>
    /// Whether to open file handles with write-through semantics when fsync is enabled.
    /// </summary>
    public bool UseWriteThrough { get; set; } = true;

    /// <summary>
    /// Creates a shallow copy of this durability configuration.
    /// </summary>
    /// <returns>A cloned <see cref="DurabilityOptions"/> instance.</returns>
    public DurabilityOptions Clone() => new()
    {
        FlushPolicy = FlushPolicy,
        FlushInterval = FlushInterval,
        EnableFsync = EnableFsync,
        UseWriteThrough = UseWriteThrough,
    };
}
