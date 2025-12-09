using System;

namespace AdaskoTheBeAsT.TimeSeries.Serialization;

/// <summary>
/// Protects a block by producing and verifying an integrity tag.
/// </summary>
public interface IBlockProtector
{
    /// <summary>
    /// Length of the integrity tag in bytes (0 for no-op protector).
    /// </summary>
    int TagLength { get; }

    /// <summary>
    /// Produces an integrity tag for the provided header+payload spans.
    /// </summary>
    IntegrityCheckResult Protect(ReadOnlySpan<byte> header, ReadOnlySpan<byte> payload, Span<byte> destination);

    /// <summary>
    /// Verifies an integrity tag for the provided header+payload spans.
    /// </summary>
    IntegrityCheckResult Verify(ReadOnlySpan<byte> header, ReadOnlySpan<byte> payload, ReadOnlySpan<byte> expectedTag);
}
