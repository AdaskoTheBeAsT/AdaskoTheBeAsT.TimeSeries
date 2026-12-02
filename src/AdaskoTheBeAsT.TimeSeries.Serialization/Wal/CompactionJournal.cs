using System;
using System.Buffers;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;

namespace AdaskoTheBeAsT.TimeSeries.Serialization;

#pragma warning disable SCS0018, SEC0116 // Sidecar paths derive solely from the caller's storage base path.
internal sealed class CompactionJournal
{
    private const uint Magic = 0x4A435441;
    private const int BodySize = 89;
    private const int HeaderSize = BodySize + 32 + 4;
    private readonly string _path;
    private readonly IBlockProtector _protector;

    internal CompactionJournal(string basePath, IBlockProtector protector)
    {
        _path = basePath + ".compaction";
        _protector = protector;
    }

    internal static byte[] FileDigest(string path)
    {
#pragma warning disable SEC0112 // Caller-controlled storage generation path, identical to the previous File.OpenRead.
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan);
#pragma warning restore SEC0112
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
        try
        {
            int read;
            while ((read = stream.Read(buffer)) != 0)
            {
                hash.AppendData(buffer.AsSpan(0, read));
            }

            return hash.GetHashAndReset();
        }
        finally
        {
            // Pooled buffers must not retain another caller's stored data.
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    internal long RecoverCutoff(string optimizedPath, out byte[]? optimizedDigest)
    {
        optimizedDigest = null;
        if (!File.Exists(_path))
        {
            return 0;
        }

        var header = ReadHeader();
        var previous = BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(8));
        var cutoff = BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(16));
        if (previous < 0 || cutoff < previous || cutoff == long.MaxValue || header[24] > 1)
        {
            throw new InvalidDataException("Invalid compaction cutoff.");
        }

        if (File.Exists(optimizedPath))
        {
            var digest = FileDigest(optimizedPath);
            if (CryptographicOperations.FixedTimeEquals(digest, header.AsSpan(57, 32)))
            {
                optimizedDigest = digest;
                return cutoff;
            }

            if (header[24] == 1 && CryptographicOperations.FixedTimeEquals(digest, header.AsSpan(25, 32)))
            {
                optimizedDigest = digest;
                return previous;
            }
        }
        else if (header[24] == 0)
        {
            return previous;
        }

        throw new InvalidDataException("Optimized file does not match either journal generation.");
    }

    internal void Prepare(byte[]? previousDigest, ReadOnlySpan<byte> newDigest, long previousCutoff, long cutoff)
    {
        if (newDigest.Length != 32)
        {
            throw new ArgumentException("SHA-256 digest must be 32 bytes.", nameof(newDigest));
        }

        if (previousDigest != null && previousDigest.Length != 32)
        {
            throw new ArgumentException("Previous SHA-256 digest must be 32 bytes.", nameof(previousDigest));
        }

        var record = new byte[HeaderSize + _protector.TagLength];
        BinaryPrimitives.WriteUInt32LittleEndian(record, Magic);
        BinaryPrimitives.WriteInt32LittleEndian(record.AsSpan(4), 1);
        BinaryPrimitives.WriteInt64LittleEndian(record.AsSpan(8), previousCutoff);
        BinaryPrimitives.WriteInt64LittleEndian(record.AsSpan(16), cutoff);
        if (previousDigest != null)
        {
            record[24] = 1;
            previousDigest.CopyTo(record, 25);
        }

        newDigest.CopyTo(record.AsSpan(57, 32));
        SHA256.HashData(record.AsSpan(0, BodySize), record.AsSpan(BodySize, 32));
        BinaryPrimitives.WriteInt32LittleEndian(record.AsSpan(BodySize + 32), _protector.TagLength);
        if (_protector.TagLength > 0 && !_protector.Protect(
            record.AsSpan(0, HeaderSize),
            ReadOnlySpan<byte>.Empty,
            record.AsSpan(HeaderSize)).Success)
        {
            throw new CryptographicException("Cannot protect compaction journal.");
        }

        PublishRecord(record);
    }

    private byte[] ReadHeader()
    {
        using var stream = File.OpenRead(_path);
        if (stream.Length < HeaderSize || stream.Length > HeaderSize + WalConstants.MaxIntegrityTagLength)
        {
            throw new InvalidDataException("Invalid compaction journal length.");
        }

        var record = new byte[(int)stream.Length];
        stream.ReadExactly(record);
        var tagLength = BinaryPrimitives.ReadInt32LittleEndian(record.AsSpan(BodySize + 32));
        if (BinaryPrimitives.ReadUInt32LittleEndian(record) != Magic
            || BinaryPrimitives.ReadInt32LittleEndian(record.AsSpan(4)) != 1
            || tagLength != _protector.TagLength || record.Length != HeaderSize + tagLength)
        {
            throw new InvalidDataException("Invalid compaction journal header or protector.");
        }

        Span<byte> checksum = stackalloc byte[32];
        SHA256.HashData(record.AsSpan(0, BodySize), checksum);
        if (!CryptographicOperations.FixedTimeEquals(checksum, record.AsSpan(BodySize, 32))
            || (tagLength > 0 && !_protector.Verify(
                record.AsSpan(0, HeaderSize),
                ReadOnlySpan<byte>.Empty,
                record.AsSpan(HeaderSize)).Success))
        {
            throw new InvalidDataException("Compaction journal integrity check failed.");
        }

        return record;
    }

    private void PublishRecord(byte[] record)
    {
        var pending = _path + ".pending." + Guid.NewGuid().ToString("N");
        try
        {
            using (var stream = new FileStream(
                pending,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                4096,
                FileOptions.None))
            {
                stream.Write(record);
                stream.Flush(flushToDisk: true);
            }

            DurableFilePublication.Replace(pending, _path);
        }
        finally
        {
            if (File.Exists(pending))
            {
                File.Delete(pending);
            }
        }
    }
}

#pragma warning restore SCS0018, SEC0116
