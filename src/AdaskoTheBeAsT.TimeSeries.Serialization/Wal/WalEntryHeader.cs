using System.Runtime.InteropServices;

namespace AdaskoTheBeAsT.TimeSeries.Serialization;

/// <summary>
/// WAL entry header - fixed size prefix for each WAL record.
/// Size: 29 bytes.
/// </summary>
[StructLayout(LayoutKind.Explicit, Size = WalConstants.EntryHeaderSize, Pack = 1)]
public readonly struct WalEntryHeader(
    long sequenceNumber,
    WalEntryType entryType,
    int observationIndex,
    long timestampTicks,
    int payloadSize,
    uint checksum)
{
    /// <summary>
    /// Monotonically increasing sequence number.
    /// </summary>
    [FieldOffset(0)]
    public readonly long SequenceNumber = sequenceNumber;

    /// <summary>
    /// Type of operation.
    /// </summary>
    [FieldOffset(8)]
    public readonly WalEntryType EntryType = entryType;

    /// <summary>
    /// Index of the observation being modified.
    /// </summary>
    [FieldOffset(9)]
    public readonly int ObservationIndex = observationIndex;

    /// <summary>
    /// Timestamp when entry was written (UTC ticks).
    /// </summary>
    [FieldOffset(13)]
    public readonly long TimestampTicks = timestampTicks;

    /// <summary>
    /// Size of the payload in bytes.
    /// </summary>
    [FieldOffset(21)]
    public readonly int PayloadSize = payloadSize;

    /// <summary>
    /// CRC32 checksum of header + payload for integrity.
    /// </summary>
    [FieldOffset(25)]
    public readonly uint Checksum = checksum;
}
