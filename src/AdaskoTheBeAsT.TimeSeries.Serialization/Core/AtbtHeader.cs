using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace AdaskoTheBeAsT.TimeSeries.Serialization;

/// <summary>
/// Fixed 64-byte header structure - blittable for direct memory mapping.
/// </summary>
[StructLayout(LayoutKind.Explicit, Size = 64, Pack = 1)]
public readonly struct AtbtHeader
{
    /// <summary>
    /// Magic number identifying the file format ("ATBT").
    /// </summary>
    [FieldOffset(0)]
    public readonly uint Magic;

    /// <summary>
    /// Format version (e.g., 0x0100 for v1.0).
    /// </summary>
    [FieldOffset(4)]
    public readonly ushort FormatVersion;

    /// <summary>
    /// File feature flags.
    /// </summary>
    [FieldOffset(6)]
    public readonly AtbtFeatures Flags;

    /// <summary>
    /// Byte offset to metadata section.
    /// </summary>
    [FieldOffset(8)]
    public readonly long MetadataOffset;

    /// <summary>
    /// Byte offset to index section.
    /// </summary>
    [FieldOffset(16)]
    public readonly long IndexOffset;

    /// <summary>
    /// Byte offset to values section.
    /// </summary>
    [FieldOffset(24)]
    public readonly long ValuesOffset;

    /// <summary>
    /// Byte offset to footer section.
    /// </summary>
    [FieldOffset(32)]
    public readonly long FooterOffset;

    /// <summary>
    /// Length of metadata section in bytes.
    /// </summary>
    [FieldOffset(40)]
    public readonly int MetadataLength;

    /// <summary>
    /// Size of each index entry in bytes.
    /// </summary>
    [FieldOffset(44)]
    public readonly int IndexEntrySize;

    /// <summary>
    /// Size of each value entry in bytes.
    /// </summary>
    [FieldOffset(48)]
    public readonly int ValueEntrySize;

    /// <summary>
    /// Byte offset to revisions section (0 if no revisions).
    /// </summary>
    [FieldOffset(52)]
    public readonly int RevisionsOffset;

    /// <summary>
    /// Timestamp when file was created (UTC ticks).
    /// </summary>
    [FieldOffset(56)]
    public readonly long CreatedTimestamp;

    /// <summary>
    /// Initializes a new instance of the <see cref="AtbtHeader"/> struct.
    /// </summary>
#pragma warning disable S107 // Fixed 64-byte blittable binary header initializes all layout fields directly.
    public AtbtHeader(
        AtbtFeatures flags,
        long metadataOffset,
        long indexOffset,
        long valuesOffset,
        long footerOffset,
        int metadataLength,
        int indexEntrySize = AtbtConstants.IndexEntrySize,
        int valueEntrySize = AtbtConstants.ValueEntrySize,
        int revisionsOffset = 0)
    {
        Magic = AtbtConstants.Magic;
        FormatVersion = AtbtConstants.FormatVersion;
        Flags = flags;
        MetadataOffset = metadataOffset;
        IndexOffset = indexOffset;
        ValuesOffset = valuesOffset;
        FooterOffset = footerOffset;
        MetadataLength = metadataLength;
        IndexEntrySize = indexEntrySize;
        ValueEntrySize = valueEntrySize;
        RevisionsOffset = revisionsOffset;
        CreatedTimestamp = DateTime.UtcNow.Ticks;
    }

    internal AtbtHeader(
        AtbtFeatures flags,
        long metadataOffset,
        long indexOffset,
        long valuesOffset,
        long footerOffset,
        int metadataLength,
        int indexEntrySize,
        int valueEntrySize,
        int revisionsOffset,
        long createdTimestamp)
    {
        Magic = AtbtConstants.Magic;
        FormatVersion = AtbtConstants.FormatVersion;
        Flags = flags;
        MetadataOffset = metadataOffset;
        IndexOffset = indexOffset;
        ValuesOffset = valuesOffset;
        FooterOffset = footerOffset;
        MetadataLength = metadataLength;
        IndexEntrySize = indexEntrySize;
        ValueEntrySize = valueEntrySize;
        RevisionsOffset = revisionsOffset;
        CreatedTimestamp = createdTimestamp;
    }
#pragma warning restore S107

    /// <summary>
    /// Validates the header magic number and version.
    /// </summary>
    /// <remarks>
    /// Accepts versions >= 0x0100 and &lt;= current version for forward compatibility protection.
    /// </remarks>
    /// <returns>True if the header is valid.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsValid() =>
        Magic == AtbtConstants.Magic
        && FormatVersion >= 0x0100
        && FormatVersion <= AtbtConstants.FormatVersion;
}
