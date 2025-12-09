using System;
using System.Security.Cryptography;

namespace AdaskoTheBeAsT.TimeSeries.Serialization;

/// <summary>
/// HMAC-SHA256 block protector with configurable tag length.
/// </summary>
public sealed class HmacSha256BlockProtector : IBlockProtector
{
    private readonly byte[] _key;
    private readonly int _tagLength;

    public HmacSha256BlockProtector(ReadOnlySpan<byte> key, int tagLength = 32)
    {
        if (key.IsEmpty)
        {
            throw new ArgumentException("HMAC key cannot be empty.", nameof(key));
        }

        if (tagLength <= 0 || tagLength > 32)
        {
            throw new ArgumentOutOfRangeException(nameof(tagLength), "Tag length must be between 1 and 32 bytes for SHA-256.");
        }

        _key = key.ToArray();
        _tagLength = tagLength;
    }

    public int TagLength => _tagLength;

    public IntegrityCheckResult Protect(ReadOnlySpan<byte> header, ReadOnlySpan<byte> payload, Span<byte> destination)
    {
        if (destination.Length < _tagLength)
        {
            throw new ArgumentException("Destination buffer is too small for the HMAC tag.", nameof(destination));
        }

        Span<byte> fullTag = stackalloc byte[32];
        using var hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, _key);
        hmac.AppendData(header);
        if (!payload.IsEmpty)
        {
            hmac.AppendData(payload);
        }

        var success = hmac.TryGetHashAndReset(fullTag, out var written) && written == fullTag.Length;
        if (!success)
        {
            fullTag = hmac.GetHashAndReset();
        }

        fullTag[.._tagLength].CopyTo(destination);
        return IntegrityCheckResult.Ok();
    }

    public IntegrityCheckResult Verify(ReadOnlySpan<byte> header, ReadOnlySpan<byte> payload, ReadOnlySpan<byte> expectedTag)
    {
        if (expectedTag.Length < _tagLength)
        {
            return IntegrityCheckResult.Failed(IntegrityFailureReason.MissingTag);
        }

        Span<byte> fullTag = stackalloc byte[32];
        using var hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, _key);
        hmac.AppendData(header);
        if (!payload.IsEmpty)
        {
            hmac.AppendData(payload);
        }

        var success = hmac.TryGetHashAndReset(fullTag, out var written) && written == fullTag.Length;
        if (!success)
        {
            fullTag = hmac.GetHashAndReset();
        }

        var actual = fullTag[.._tagLength];
        var expected = expectedTag[.._tagLength];

        return CryptographicOperations.FixedTimeEquals(actual, expected)
            ? IntegrityCheckResult.Ok()
            : IntegrityCheckResult.Failed(IntegrityFailureReason.TagMismatch);
    }
}
