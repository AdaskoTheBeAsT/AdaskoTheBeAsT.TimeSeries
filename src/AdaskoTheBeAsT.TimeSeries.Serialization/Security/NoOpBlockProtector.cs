using System;

namespace AdaskoTheBeAsT.TimeSeries.Serialization;

/// <summary>
/// No-op protector used when integrity trailers are disabled.
/// </summary>
public sealed class NoOpBlockProtector : IBlockProtector
{
    private NoOpBlockProtector()
    {
    }

    public static NoOpBlockProtector Instance { get; } = new();

    public int TagLength => 0;

    public IntegrityCheckResult Protect(ReadOnlySpan<byte> header, ReadOnlySpan<byte> payload, Span<byte> destination)
    {
        if (destination.Length > 0)
        {
            destination.Clear();
        }

        return IntegrityCheckResult.Ok();
    }

    public IntegrityCheckResult Verify(ReadOnlySpan<byte> header, ReadOnlySpan<byte> payload, ReadOnlySpan<byte> expectedTag)
    {
        return expectedTag.Length == 0
            ? IntegrityCheckResult.Ok()
            : IntegrityCheckResult.Failed(IntegrityFailureReason.MissingTag);
    }
}
