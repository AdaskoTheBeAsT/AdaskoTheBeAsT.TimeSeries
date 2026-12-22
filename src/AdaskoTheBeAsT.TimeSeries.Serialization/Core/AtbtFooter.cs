using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace AdaskoTheBeAsT.TimeSeries.Serialization;

/// <summary>
/// Fixed 32-byte footer structure - blittable for direct memory mapping.
/// </summary>
[StructLayout(LayoutKind.Explicit, Size = 32, Pack = 1)]
public readonly struct AtbtFooter(
    long observationCount,
    ulong dataChecksum,
    uint headerChecksum)
{
    /// <summary>
    /// Total number of observations in the file.
    /// </summary>
    [FieldOffset(0)]
    public readonly long ObservationCount = observationCount;

    /// <summary>
    /// Last modification timestamp (UTC ticks).
    /// </summary>
    [FieldOffset(8)]
    public readonly long LastModifiedTicks = DateTime.UtcNow.Ticks;

    /// <summary>
    /// CRC64 checksum of the data section.
    /// </summary>
    [FieldOffset(16)]
    public readonly ulong DataChecksum = dataChecksum;

    /// <summary>
    /// CRC32 checksum of the header.
    /// </summary>
    [FieldOffset(24)]
    public readonly uint HeaderChecksum = headerChecksum;

    /// <summary>
    /// Reversed magic number for footer validation.
    /// </summary>
    [FieldOffset(28)]
    public readonly uint MagicReversed = AtbtConstants.MagicReversed;

    /// <summary>
    /// Gets the last modified date/time.
    /// </summary>
    public DateTime LastModified => new(LastModifiedTicks, DateTimeKind.Utc);

    /// <summary>
    /// Validates the footer magic number.
    /// </summary>
    /// <returns>True if the footer is valid.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsValid() => MagicReversed == AtbtConstants.MagicReversed;
}
