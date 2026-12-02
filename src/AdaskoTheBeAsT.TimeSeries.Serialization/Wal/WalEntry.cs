using System;
using System.Collections.Immutable;
using System.Runtime.InteropServices;

namespace AdaskoTheBeAsT.TimeSeries.Serialization;

/// <summary>
/// Represents a WAL entry read from the log.
/// </summary>
[StructLayout(LayoutKind.Auto)]
public readonly struct WalEntry
{
    /// <summary>
    /// Entry header.
    /// </summary>
    public readonly WalEntryHeader Header;

    /// <summary>
    /// Entry payload (immutable).
    /// </summary>
    public readonly ImmutableArray<byte> Payload;

    /// <summary>
    /// Optional integrity tag (immutable).
    /// </summary>
    public readonly ImmutableArray<byte> IntegrityTag;

    /// <summary>
    /// Initializes a new instance of the <see cref="WalEntry"/> struct.
    /// </summary>
    public WalEntry(WalEntryHeader header, byte[] payload)
    {
        Header = header;
        Payload = [.. payload];
        IntegrityTag = [];
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="WalEntry"/> struct with an integrity tag.
    /// </summary>
    public WalEntry(WalEntryHeader header, byte[] payload, byte[] integrityTag)
    {
        Header = header;
        Payload = [.. payload];
        IntegrityTag = [.. integrityTag];
    }

    internal WalEntry(WalEntryHeader header, ImmutableArray<byte> payload, ImmutableArray<byte> integrityTag)
    {
        Header = header;
        Payload = payload;
        IntegrityTag = integrityTag;
    }

    /// <summary>
    /// Gets the timestamp as DateTime.
    /// </summary>
    public DateTime Timestamp => new(Header.TimestampTicks, DateTimeKind.Utc);
}
