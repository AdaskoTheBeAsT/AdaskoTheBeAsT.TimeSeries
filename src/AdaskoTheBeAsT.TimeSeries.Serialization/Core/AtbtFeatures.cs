using System;

namespace AdaskoTheBeAsT.TimeSeries.Serialization;

/// <summary>
/// Flags for ATBT file format features.
/// </summary>
[Flags]
public enum AtbtFeatures : ushort
{
    /// <summary>
    /// No special flags.
    /// </summary>
    None = 0,

    /// <summary>
    /// File contains revision history for observations.
    /// </summary>
    HasRevisions = 1 << 0,

    /// <summary>
    /// Values are compressed.
    /// </summary>
    CompressedValues = 1 << 1,

    /// <summary>
    /// File has an index section for fast lookups.
    /// </summary>
    HasIndex = 1 << 2,

    /// <summary>
    /// Observations are sorted by date.
    /// </summary>
    IsSorted = 1 << 3,

    /// <summary>
    /// File is append-only (no updates allowed).
    /// </summary>
    IsAppendOnly = 1 << 4,
}
