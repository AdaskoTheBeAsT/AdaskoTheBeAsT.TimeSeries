using System.Runtime.InteropServices;

namespace AdaskoTheBeAsT.TimeSeries.Serialization;

/// <summary>
/// WAL file header - stored at the beginning of each WAL file.
/// Size: 32 bytes.
/// </summary>
[StructLayout(LayoutKind.Explicit, Size = WalConstants.FileHeaderSize, Pack = 1)]
public readonly struct WalFileHeader(
    long firstSequenceNumber,
    WalFileFeatures flags = WalFileFeatures.None,
    long reserved = 0)
{
    /// <summary>
    /// Magic bytes: "ATBW".
    /// </summary>
    [FieldOffset(0)]
    public readonly uint Magic = WalConstants.Magic;

    /// <summary>
    /// Format version.
    /// </summary>
    [FieldOffset(4)]
    public readonly ushort FormatVersion = WalConstants.FormatVersion;

    /// <summary>
    /// Reserved flags for future use.
    /// </summary>
    [FieldOffset(6)]
    public readonly ushort Flags = (ushort)flags;

    /// <summary>
    /// First sequence number in this WAL file.
    /// </summary>
    [FieldOffset(8)]
    public readonly long FirstSequenceNumber = firstSequenceNumber;

    /// <summary>
    /// Creation timestamp (UTC ticks).
    /// </summary>
    [FieldOffset(16)]
    public readonly long CreatedTicks = System.DateTime.UtcNow.Ticks;

    /// <summary>
    /// Reserved for future use.
    /// </summary>
    [FieldOffset(24)]
    public readonly long Reserved = reserved;

    /// <summary>
    /// Validates the header.
    /// </summary>
    /// <remarks>
    /// Accepts versions >= 0x0100 and &lt;= current version for forward compatibility protection.
    /// </remarks>
    public bool IsValid() =>
        Magic == WalConstants.Magic
        && FormatVersion >= 0x0100
        && FormatVersion <= WalConstants.FormatVersion;
}
