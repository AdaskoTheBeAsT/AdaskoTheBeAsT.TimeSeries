using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Hashing;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;

namespace AdaskoTheBeAsT.TimeSeries.Serialization;

/// <summary>
/// Write-Ahead Log file for durable, append-only writes.
/// </summary>
#pragma warning disable SCS0018 // Path traversal - file path is validated by caller
public sealed class WalFile : IDisposable
#pragma warning restore SCS0018
{
    private readonly FileStream _stream;
    private readonly Lock _writeLock = new();
    private readonly WalOptions _walOptions;
    private readonly DurabilityOptions _durabilityOptions;
    private readonly IBlockProtector _blockProtector;
    private readonly FlushPolicy _flushPolicy;
    private readonly TimeSpan _flushInterval;
    private readonly bool _enableFsync;
    private bool _checksumEnabled;
    private int _integrityTagLength;
    private WalFileFeatures _fileFlags;
    private long _lastFlushTicks;
    private long _currentSequenceNumber;
    private long _lastCheckpointSequenceNumber;
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="WalFile"/> class.
    /// </summary>
    /// <param name="filePath">Path to WAL file.</param>
    /// <param name="syncOnWrite">Whether to fsync after each write for durability.</param>
    public WalFile(string filePath, bool syncOnWrite = true)
        : this(
            filePath,
            new WalOptions
            {
                Durability = new DurabilityOptions
                {
                    FlushPolicy = syncOnWrite ? FlushPolicy.EveryWrite : FlushPolicy.None,
                    EnableFsync = syncOnWrite,
                    UseWriteThrough = syncOnWrite,
                    FlushInterval = TimeSpan.Zero,
                },
                Integrity = WalIntegrityOptions.Default.Clone(),
            })
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="WalFile"/> class with detailed options.
    /// </summary>
    /// <param name="filePath">Path to WAL file.</param>
    /// <param name="options">Combined WAL options.</param>
    public WalFile(string filePath, WalOptions? options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        _walOptions = (options ?? WalOptions.Default).Clone();
        _durabilityOptions = _walOptions.Durability ?? DurabilityOptions.Default;
        _blockProtector = _walOptions.Integrity.BlockProtector ?? NoOpBlockProtector.Instance;
        _checksumEnabled = _walOptions.Integrity.EnableChecksums;
        _integrityTagLength = Math.Min(_blockProtector.TagLength, WalConstants.MaxIntegrityTagLength);
        if (_blockProtector.TagLength > WalConstants.MaxIntegrityTagLength)
        {
            throw new ArgumentOutOfRangeException(nameof(options), $"Integrity tag length {_blockProtector.TagLength} exceeds maximum {WalConstants.MaxIntegrityTagLength}.");
        }

        _flushPolicy = _durabilityOptions.FlushPolicy;
        _flushInterval = _durabilityOptions.FlushInterval;
        _enableFsync = _durabilityOptions.EnableFsync;
        _fileFlags = BuildFlags();
        var isNew = !File.Exists(filePath);

#pragma warning disable SCS0018 // Path traversal
        _stream = new FileStream(
            filePath,
            isNew ? FileMode.CreateNew : FileMode.Open,
            FileAccess.ReadWrite,
            FileShare.Read,
            bufferSize: 4096,
            GetFileOptions());
#pragma warning restore SCS0018

        if (isNew)
        {
            InitializeNewFile();
        }
        else
        {
            LoadExistingFile();
        }
    }

    /// <summary>
    /// Gets the current sequence number (last written).
    /// </summary>
    public long CurrentSequenceNumber => _currentSequenceNumber;

    /// <summary>
    /// Gets the last checkpoint sequence number.
    /// </summary>
    public long LastCheckpointSequenceNumber => _lastCheckpointSequenceNumber;

    /// <summary>
    /// Gets the current file size in bytes.
    /// </summary>
    public long Size => _stream.Length;

    /// <summary>
    /// Appends a value entry to the WAL.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public long AppendValue(int observationIndex, DateTime date, decimal value)
    {
        Span<byte> payload = stackalloc byte[24]; // DateTicks(8) + Value(16)
        MemoryMarshal.Write(payload, date.Ticks);
        MemoryMarshal.Write(payload.Slice(8), value);
        return AppendEntry(WalEntryType.AddValue, observationIndex, payload);
    }

    /// <summary>
    /// Appends a revision entry to the WAL.
    /// </summary>
    public long AppendRevision(int observationIndex, in RevisionEntry revision)
    {
        Span<byte> payload = stackalloc byte[AtbtConstants.RevisionEntrySize];
        unsafe
        {
            fixed (byte* ptr = payload)
            {
                RevisionEntrySerializer.Write(ptr, in revision);
            }
        }

        return AppendEntry(WalEntryType.AddRevision, observationIndex, payload);
    }

    /// <summary>
    /// Appends a delete marker to the WAL.
    /// </summary>
    public long AppendDelete(int observationIndex)
    {
        return AppendEntry(WalEntryType.DeleteValue, observationIndex, ReadOnlySpan<byte>.Empty);
    }

    /// <summary>
    /// Writes a checkpoint marker.
    /// </summary>
    public long WriteCheckpoint()
    {
        var seqNum = AppendEntry(WalEntryType.Checkpoint, -1, ReadOnlySpan<byte>.Empty);
        _lastCheckpointSequenceNumber = seqNum;
        return seqNum;
    }

    /// <summary>
    /// Reads all entries from a sequence number.
    /// </summary>
    public IReadOnlyList<WalEntry> ReadFrom(long fromSequenceNumber)
    {
        var results = new List<WalEntry>();

        lock (_writeLock)
        {
            ReadFromInternal(fromSequenceNumber, results);
        }

        return results;
    }

    /// <summary>
    /// Truncates WAL up to (but not including) the given sequence number.
    /// Creates a new WAL file with only entries >= truncateUpTo.
    /// </summary>
    public void TruncateTo(long keepFromSequenceNumber)
    {
        lock (_writeLock)
        {
            var entriesToKeep = new List<WalEntry>();
            ReadFromInternal(keepFromSequenceNumber, entriesToKeep);

            // Rewrite file with only kept entries
            _stream.Position = WalConstants.FileHeaderSize;
            _stream.SetLength(WalConstants.FileHeaderSize);

            foreach (var entry in entriesToKeep)
            {
                WriteEntryDirect(entry.Header, entry.Payload.AsSpan(), entry.IntegrityTag.AsSpan());
            }

            FlushAccordingToPolicy();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _stream.Dispose();
    }

    private static uint ComputeChecksum(ReadOnlySpan<byte> headerWithoutChecksum, ReadOnlySpan<byte> payload)
    {
        var crc = new Crc32();
        crc.Append(headerWithoutChecksum);
        if (!payload.IsEmpty)
        {
            crc.Append(payload);
        }

        return crc.GetCurrentHashAsUInt32();
    }

#pragma warning disable MA0051 // Method is too long
    private void ReadFromInternal(long fromSequenceNumber, List<WalEntry> results)
    {
        _stream.Position = WalConstants.FileHeaderSize;

        var headerBuffer = new byte[WalConstants.EntryHeaderSize];

        while (_stream.Position < _stream.Length)
        {
            var startPos = _stream.Position;
            var bytesRead = _stream.Read(headerBuffer, 0, WalConstants.EntryHeaderSize);

            if (bytesRead < WalConstants.EntryHeaderSize)
            {
                break; // Incomplete entry (crash during write)
            }

            var header = MemoryMarshal.Read<WalEntryHeader>(headerBuffer);

            // Validate payload size to prevent reading corrupted data
            if (header.PayloadSize < 0 || header.PayloadSize > WalConstants.MaxPayloadSize)
            {
                break; // Corrupted entry - invalid payload size
            }

            var entrySize = WalConstants.EntryHeaderSize + header.PayloadSize + _integrityTagLength;
            var newPos = startPos + entrySize;
            if (newPos > _stream.Length)
            {
                break; // Corrupted entry - payload or tag extends beyond file
            }

            if (header.SequenceNumber < fromSequenceNumber)
            {
                _stream.Position = newPos;
                continue;
            }

            byte[] payload = [];
            if (header.PayloadSize > 0)
            {
                payload = new byte[header.PayloadSize];
                bytesRead = _stream.Read(payload, 0, header.PayloadSize);
                if (bytesRead < header.PayloadSize)
                {
                    break; // Incomplete entry
                }
            }

            byte[] integrityTag = [];
            if (_integrityTagLength > 0)
            {
                integrityTag = new byte[_integrityTagLength];
                bytesRead = _stream.Read(integrityTag, 0, _integrityTagLength);
                if (bytesRead < _integrityTagLength)
                {
                    break; // Incomplete integrity trailer
                }
            }

            if (_checksumEnabled)
            {
                // Verify checksum (header without checksum field = 25 bytes)
                var expectedChecksum = ComputeChecksum(headerBuffer.AsSpan(0, 25), payload);
                if (expectedChecksum != header.Checksum)
                {
                    break; // Corrupted entry
                }
            }

            if (_integrityTagLength > 0)
            {
                var verifyResult = _blockProtector.Verify(headerBuffer, payload, integrityTag);
                if (!verifyResult.Success)
                {
                    break; // Integrity failure
                }
            }

            results.Add(new WalEntry(header, payload, integrityTag));
        }
    }
#pragma warning restore MA0051 // Method is too long

    private long AppendEntry(WalEntryType entryType, int observationIndex, ReadOnlySpan<byte> payload)
    {
        if (payload.Length > WalConstants.MaxPayloadSize)
        {
            throw new ArgumentException(
                $"Payload size {payload.Length} exceeds maximum {WalConstants.MaxPayloadSize}",
                nameof(payload));
        }

        lock (_writeLock)
        {
            var seqNum = ++_currentSequenceNumber;
            var timestamp = DateTime.UtcNow.Ticks;

            // Compute checksum (header without checksum field + payload)
            Span<byte> headerForChecksum = stackalloc byte[25];
            MemoryMarshal.Write(headerForChecksum, seqNum);
            headerForChecksum[8] = (byte)entryType;
            MemoryMarshal.Write(headerForChecksum.Slice(9), observationIndex);
            MemoryMarshal.Write(headerForChecksum.Slice(13), timestamp);
            MemoryMarshal.Write(headerForChecksum.Slice(21), payload.Length);

            var checksum = _checksumEnabled
                ? ComputeChecksum(headerForChecksum, payload)
                : 0u;

            var header = new WalEntryHeader(seqNum, entryType, observationIndex, timestamp, payload.Length, checksum);
            Span<byte> headerBytes = stackalloc byte[WalConstants.EntryHeaderSize];
            MemoryMarshal.Write(headerBytes, in header);

            _stream.Position = _stream.Length;

            if (_integrityTagLength > 0)
            {
                Span<byte> tagBuffer = _integrityTagLength <= 64
                    ? stackalloc byte[_integrityTagLength]
                    : new byte[_integrityTagLength];

                var protectResult = _blockProtector.Protect(headerBytes, payload, tagBuffer);
                if (!protectResult.Success)
                {
                    throw new CryptographicException($"Failed to produce integrity tag: {protectResult.Reason}.");
                }

                WriteEntryDirect(header, payload, tagBuffer[.._integrityTagLength]);
            }
            else
            {
                WriteEntryDirect(header, payload, ReadOnlySpan<byte>.Empty);
            }

            FlushAccordingToPolicy();

            return seqNum;
        }
    }

    private void WriteEntryDirect(in WalEntryHeader header, ReadOnlySpan<byte> payload, ReadOnlySpan<byte> integrityTag)
    {
        Span<byte> headerBytes = stackalloc byte[WalConstants.EntryHeaderSize];
        MemoryMarshal.Write(headerBytes, in header);
        _stream.Write(headerBytes);

        if (!payload.IsEmpty)
        {
            _stream.Write(payload);
        }

        if (!integrityTag.IsEmpty)
        {
            _stream.Write(integrityTag);
        }
    }

    private void InitializeNewFile()
    {
        var header = new WalFileHeader(firstSequenceNumber: 1, flags: _fileFlags, reserved: _integrityTagLength);
        Span<byte> headerBytes = stackalloc byte[WalConstants.FileHeaderSize];
        MemoryMarshal.Write(headerBytes, in header);

        _stream.Write(headerBytes);
        FlushAccordingToPolicy(force: true);

        _currentSequenceNumber = 0;
        _lastCheckpointSequenceNumber = 0;
    }

#pragma warning disable MA0051 // Method is too long
    private void LoadExistingFile()
    {
        Span<byte> headerBytes = stackalloc byte[WalConstants.FileHeaderSize];
        var bytesRead = _stream.Read(headerBytes);

        if (bytesRead < WalConstants.FileHeaderSize)
        {
            throw new InvalidDataException("WAL file header is incomplete.");
        }

        var header = MemoryMarshal.Read<WalFileHeader>(headerBytes);

        if (!header.IsValid())
        {
            throw new InvalidDataException("Invalid WAL file format.");
        }

        _fileFlags = (WalFileFeatures)header.Flags;
        _integrityTagLength = _fileFlags.HasFlag(WalFileFeatures.HasIntegrityTrailer)
            ? (int)Math.Clamp(header.Reserved, 0, WalConstants.MaxIntegrityTagLength)
            : 0;

        var checksumFlag = _fileFlags.HasFlag(WalFileFeatures.ChecksumEnabled) || _fileFlags == WalFileFeatures.None;
        _checksumEnabled = checksumFlag || _walOptions.Integrity.EnableChecksums;

        if (_integrityTagLength == 0 && _blockProtector.TagLength > 0)
        {
            throw new InvalidOperationException("WAL file was created without integrity trailers; configure options without a block protector.");
        }

        if (_integrityTagLength > 0 && _blockProtector.TagLength == 0)
        {
            throw new InvalidOperationException("WAL file requires an integrity protector but none was provided.");
        }

        if (_integrityTagLength > 0 && _blockProtector.TagLength != _integrityTagLength)
        {
            throw new InvalidOperationException("Integrity tag length mismatch between WAL file and configured protector.");
        }

        if (_fileFlags.HasFlag(WalFileFeatures.UsesHmac) && _blockProtector is not HmacSha256BlockProtector)
        {
            throw new InvalidOperationException("WAL file was created with HMAC protection; configure an HmacSha256BlockProtector with the correct key.");
        }

        // Scan to find last valid sequence number and checkpoint
        _currentSequenceNumber = header.FirstSequenceNumber - 1;
        _lastCheckpointSequenceNumber = 0;

        var entries = new List<WalEntry>();
        ReadFromInternal(0, entries);

#pragma warning disable S3267 // Loop cannot be simplified - need to update multiple state variables
        foreach (var entry in entries)
        {
            _currentSequenceNumber = entry.Header.SequenceNumber;
            if (entry.Header.EntryType == WalEntryType.Checkpoint)
            {
                _lastCheckpointSequenceNumber = entry.Header.SequenceNumber;
            }
        }
#pragma warning restore S3267
    }
#pragma warning restore MA0051 // Method is too long

    private FileOptions GetFileOptions()
    {
        if (_enableFsync && _durabilityOptions.UseWriteThrough)
        {
            return FileOptions.WriteThrough;
        }

        return FileOptions.None;
    }

    private WalFileFeatures BuildFlags()
    {
        var flags = WalFileFeatures.None;

        if (_checksumEnabled)
        {
            flags |= WalFileFeatures.ChecksumEnabled;
        }

        if (_integrityTagLength > 0)
        {
            flags |= WalFileFeatures.HasIntegrityTrailer;

            if (_blockProtector is HmacSha256BlockProtector)
            {
                flags |= WalFileFeatures.UsesHmac;
            }
        }

        return flags;
    }

    private void FlushAccordingToPolicy(bool force = false)
    {
        if (_flushPolicy == FlushPolicy.None && !force)
        {
            return;
        }

        if (force || _flushPolicy == FlushPolicy.EveryWrite)
        {
            _stream.Flush(flushToDisk: _enableFsync);
            _lastFlushTicks = DateTime.UtcNow.Ticks;
            return;
        }

        if (_flushPolicy == FlushPolicy.Batch)
        {
            if (_flushInterval <= TimeSpan.Zero)
            {
                return;
            }

            var nowTicks = DateTime.UtcNow.Ticks;
            if (_lastFlushTicks == 0 || new TimeSpan(nowTicks - _lastFlushTicks) >= _flushInterval)
            {
                _stream.Flush(flushToDisk: _enableFsync);
                _lastFlushTicks = nowTicks;
            }
        }
    }
}
