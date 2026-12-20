using System;
using System.Buffers;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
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
    private const int ScanBufferSize = 256 * 1024;
    private const int BufferedStreamSize = 64 * 1024;
    private const int StackRecordBufferSize = 256;
    private const int MaxKnownRecordSize = WalConstants.EntryHeaderSize + AtbtConstants.RevisionEntrySize + WalConstants.MaxIntegrityTagLength;

    private readonly string _filePath;
    private readonly Lock _writeLock = new();
    private readonly Crc32 _writeCrc = new();
    private readonly DurabilityOptions _durabilityOptions;
    private readonly IBlockProtector _blockProtector;
    private readonly FlushPolicy _flushPolicy;
    private readonly TimeSpan _flushInterval;
    private readonly bool _enableFsync;
    private FileStream _stream;
    private bool _checksumEnabled;
    private int _integrityTagLength;
    private WalFileFeatures _fileFlags;
    private long _lastFlushTicks;
    private long _currentSequenceNumber;
    private long _firstSequenceNumber = 1;
    private long _lastCheckpointSequenceNumber;
    private long _writeOffset;
    private bool _streamAtEnd;
    private bool _hasBufferedWrites;
    private bool _pendingInitialScan;
    private bool _streamClosed;
    private bool _disposed;
    private Exception? _writeFailure;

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
            },
            deferScan: false)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="WalFile"/> class with detailed options.
    /// </summary>
    /// <param name="filePath">Path to WAL file.</param>
    /// <param name="options">Combined WAL options.</param>
    public WalFile(string filePath, WalOptions? options)
        : this(filePath, options, deferScan: false)
    {
    }

    internal WalFile(string filePath, WalOptions? options, bool deferScan)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        _filePath = filePath;
        var walOptions = (options ?? WalOptions.Default).Clone();
        _durabilityOptions = walOptions.Durability ?? DurabilityOptions.Default;
        _blockProtector = walOptions.Integrity.BlockProtector ?? NoOpBlockProtector.Instance;
        _checksumEnabled = walOptions.Integrity.EnableChecksums;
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
            GetStreamBufferSize(),
            GetFileOptions());
#pragma warning restore SCS0018

        try
        {
            if (isNew)
            {
                InitializeNewFile();
            }
            else
            {
                LoadExistingFile(scanEntries: !deferScan);
            }
        }
        catch
        {
            _stream.Dispose();
            throw;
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
    public long Size
    {
        get
        {
            lock (_writeLock)
            {
                ThrowIfUnavailable();
                return _writeOffset;
            }
        }
    }

    internal long RecoveryFloor => _firstSequenceNumber - 1;

    internal bool IsFaulted => _writeFailure != null;

    internal Action<WalWriteStage>? WriteObserver { get; set; }

    /// <summary>
    /// Appends a value entry to the WAL.
    /// </summary>
    /// <param name="observationIndex">Position of the observation.</param>
    /// <param name="date">Observation date.</param>
    /// <param name="value">Observation value.</param>
    [SkipLocalsInit]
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
    /// <param name="observationIndex">Position of the observation.</param>
    /// <param name="revision">Revision to append.</param>
    [SkipLocalsInit]
    public long AppendRevision(int observationIndex, in RevisionEntry revision)
    {
        Span<byte> payload = stackalloc byte[AtbtConstants.RevisionEntrySize];
        RevisionEntrySerializer.Write(payload, in revision);
        return AppendEntry(WalEntryType.AddRevision, observationIndex, payload);
    }

    /// <summary>
    /// Appends a delete marker to the WAL.
    /// </summary>
    /// <param name="observationIndex">Position to delete.</param>
    public long AppendDelete(int observationIndex)
    {
        return AppendEntry(WalEntryType.DeleteValue, observationIndex, ReadOnlySpan<byte>.Empty);
    }

    /// <summary>
    /// Writes a checkpoint marker.
    /// </summary>
    public long WriteCheckpoint()
    {
        lock (_writeLock)
        {
            var seqNum = AppendEntry(WalEntryType.Checkpoint, -1, ReadOnlySpan<byte>.Empty);
            _lastCheckpointSequenceNumber = seqNum;
            return seqNum;
        }
    }

    /// <summary>
    /// Reads all entries from a sequence number.
    /// </summary>
    /// <param name="fromSequenceNumber">First sequence number to include.</param>
    public IReadOnlyList<WalEntry> ReadFrom(long fromSequenceNumber)
    {
        var results = new List<WalEntry>();

        lock (_writeLock)
        {
            ThrowIfUnavailable();
            var collector = new ListCollectorVisitor(results);
            _ = ScanEntries(fromSequenceNumber, ref collector, out _, out _);
        }

        return results;
    }

    /// <summary>
    /// Truncates WAL up to (but not including) the given sequence number.
    /// Creates a new WAL file with only entries >= truncateUpTo.
    /// </summary>
    /// <param name="keepFromSequenceNumber">First sequence number to retain.</param>
    public void TruncateTo(long keepFromSequenceNumber)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(keepFromSequenceNumber);
        lock (_writeLock)
        {
            ThrowIfUnavailable();
            PublishTruncatedWal(keepFromSequenceNumber);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_writeLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (_streamClosed)
            {
                return;
            }

            try
            {
                if (_writeFailure == null && (_flushPolicy != FlushPolicy.None || _hasBufferedWrites))
                {
                    _stream.Flush(flushToDisk: _flushPolicy != FlushPolicy.None && _enableFsync);
                    _hasBufferedWrites = false;
                }
            }
            finally
            {
                _streamClosed = true;
                _stream.Dispose();
            }
        }
    }

    internal void ScanAndRecover<TVisitor>(long fromSequenceNumber, ref TVisitor visitor, long minimumSequenceNumber)
        where TVisitor : struct, IWalEntryVisitor
    {
        lock (_writeLock)
        {
            ThrowIfUnavailable();
            if (_pendingInitialScan)
            {
                _pendingInitialScan = false;
                var validEnd = ScanEntries(fromSequenceNumber, ref visitor, out var lastSeq, out var lastCkpt);
                if (validEnd < _stream.Length)
                {
                    // Only a physically incomplete final record can be repaired. A complete
                    // invalid record throws above and leaves the file unchanged.
                    _stream.SetLength(validEnd);
                    _stream.Flush(flushToDisk: true);
                }

                _writeOffset = validEnd;
                _streamAtEnd = false;
                _currentSequenceNumber = Math.Max(lastSeq, minimumSequenceNumber);
                _lastCheckpointSequenceNumber = lastCkpt;
                return;
            }

            _currentSequenceNumber = Math.Max(_currentSequenceNumber, minimumSequenceNumber);
        }
    }

    internal void EnsureSequenceAtLeast(long sequenceNumber)
    {
        lock (_writeLock)
        {
            ThrowIfUnavailable();
            _currentSequenceNumber = Math.Max(_currentSequenceNumber, sequenceNumber);
        }
    }

    [SkipLocalsInit]
#pragma warning disable MA0051 // Method is too long
    internal long AppendValuesBatch(
        int startIndex,
        ReadOnlySpan<(DateTime Date, decimal Value)> observations,
        out long firstSequenceNumber)
    {
        if (observations.IsEmpty)
        {
            firstSequenceNumber = 0;
            return _currentSequenceNumber;
        }

        ArgumentOutOfRangeException.ThrowIfNegative(startIndex);

        if (WriteObserver != null)
        {
            firstSequenceNumber = 0;
            long lastSeq = 0;
            for (var i = 0; i < observations.Length; i++)
            {
                var (date, value) = observations[i];
                lastSeq = AppendValue(startIndex + i, date, value);
                if (i == 0)
                {
                    firstSequenceNumber = lastSeq;
                }
            }

            return lastSeq;
        }

        lock (_writeLock)
        {
            ThrowIfUnavailable();

            var entrySize = WalConstants.EntryHeaderSize + 24 + _integrityTagLength;
            var totalBytesLong = (long)observations.Length * entrySize;
            var chunkCapacityEntries = Math.Max(1, Math.Min(observations.Length, ScanBufferSize / entrySize));
            var bufferSize = checked(chunkCapacityEntries * entrySize);
            var rented = ArrayPool<byte>.Shared.Rent(bufferSize);

            var seqNum = _currentSequenceNumber;
            firstSequenceNumber = checked(seqNum + 1);
            var timestamp = DateTime.UtcNow.Ticks;

            try
            {
                var processed = 0;
                while (processed < observations.Length)
                {
                    var batchCount = Math.Min(chunkCapacityEntries, observations.Length - processed);
                    var offset = 0;

                    for (var i = 0; i < batchCount; i++)
                    {
                        seqNum = checked(seqNum + 1);
                        var (date, value) = observations[processed + i];
                        var obsIndex = checked(startIndex + processed + i);
                        var record = rented.AsSpan(offset, entrySize);

                        AssembleRecord(
                            record,
                            seqNum,
                            WalEntryType.AddValue,
                            obsIndex,
                            timestamp,
                            date.Ticks,
                            value);

                        offset += entrySize;
                    }

                    WriteBufferChunk(rented.AsSpan(0, offset));
                    processed += batchCount;
                }

                FlushAccordingToPolicy();
                _currentSequenceNumber = seqNum;
                _ = totalBytesLong;
                return seqNum;
            }
            catch (Exception ex)
            {
                _writeFailure = ex;
                throw;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rented, clearArray: true);
            }
        }
    }
#pragma warning restore MA0051

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void ThrowIfUnavailable()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_writeFailure != null)
        {
            throw new InvalidOperationException("WAL append outcome is uncertain. Close and reopen to recover.", _writeFailure);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint ComputeChecksum(ReadOnlySpan<byte> headerWithoutChecksum, ReadOnlySpan<byte> payload, Crc32 crc)
    {
        crc.Reset();
        crc.Append(headerWithoutChecksum);
        if (!payload.IsEmpty)
        {
            crc.Append(payload);
        }

        return crc.GetCurrentHashAsUInt32();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ValidateEntryHeader(in WalEntryHeader header, long previousSequence)
    {
        var expectedPayloadSize = header.EntryType switch
        {
            WalEntryType.AddValue => 24,
            WalEntryType.AddRevision => AtbtConstants.RevisionEntrySize,
            WalEntryType.DeleteValue or WalEntryType.Checkpoint => 0,
            _ => throw new InvalidDataException("Unknown WAL entry type."),
        };
        var validObservationIndex = header.EntryType == WalEntryType.Checkpoint
            ? header.ObservationIndex == -1
            : header.ObservationIndex >= 0;
        if (header.PayloadSize != expectedPayloadSize ||
            header.SequenceNumber <= previousSequence ||
            header.TimestampTicks < DateTime.MinValue.Ticks ||
            header.TimestampTicks > DateTime.MaxValue.Ticks ||
            !validObservationIndex)
        {
            throw new InvalidDataException("Invalid WAL entry header.");
        }
    }

    private static void ValidateFileHeaderAndFeatures(in WalFileHeader header, WalFileFeatures fileFlags)
    {
        if (!header.IsValid())
        {
            throw new InvalidDataException("Invalid WAL file format.");
        }

        const WalFileFeatures knownFlags = WalFileFeatures.ChecksumEnabled | WalFileFeatures.HasIntegrityTrailer | WalFileFeatures.UsesHmac;
        var validTrailer = fileFlags.HasFlag(WalFileFeatures.HasIntegrityTrailer)
            ? header.Reserved is > 0 and <= WalConstants.MaxIntegrityTagLength
            : header.Reserved == 0 && !fileFlags.HasFlag(WalFileFeatures.UsesHmac);
        if ((fileFlags & ~knownFlags) != WalFileFeatures.None ||
            header.FirstSequenceNumber < 1 ||
            !validTrailer)
        {
            throw new InvalidDataException("Invalid WAL file features, sequence floor or trailer length.");
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void AssembleRecord(
        Span<byte> record,
        long seqNum,
        WalEntryType entryType,
        int observationIndex,
        long timestamp,
        long dateTicks,
        decimal value)
    {
        MemoryMarshal.Write(record, seqNum);
        record[8] = (byte)entryType;
        MemoryMarshal.Write(record.Slice(9), observationIndex);
        MemoryMarshal.Write(record.Slice(13), timestamp);
        MemoryMarshal.Write(record.Slice(21), 24);

        var payload = record.Slice(WalConstants.EntryHeaderSize, 24);
        MemoryMarshal.Write(payload, dateTicks);
        MemoryMarshal.Write(payload.Slice(8), value);

        var checksum = _checksumEnabled
            ? ComputeChecksum(record[..25], payload, _writeCrc)
            : 0u;
        MemoryMarshal.Write(record.Slice(25), checksum);

        if (_integrityTagLength > 0)
        {
            var tagSpan = record.Slice(WalConstants.EntryHeaderSize + 24, _integrityTagLength);
            var protectResult = _blockProtector.Protect(record[..WalConstants.EntryHeaderSize], payload, tagSpan);
            if (!protectResult.Success)
            {
                throw new CryptographicException($"Failed to produce integrity tag: {protectResult.Reason}.");
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void WriteBufferChunk(ReadOnlySpan<byte> data)
    {
        if (_flushPolicy == FlushPolicy.EveryWrite && !_hasBufferedWrites)
        {
            RandomAccess.Write(_stream.SafeFileHandle, data, _writeOffset);
            _writeOffset += data.Length;
            _streamAtEnd = false;
            return;
        }

        if (!_streamAtEnd)
        {
            _stream.Position = _writeOffset;
            _streamAtEnd = true;
        }

        _stream.Write(data);
        _writeOffset += data.Length;
        _hasBufferedWrites = true;
    }

#pragma warning disable SCS0018, SEC0116 // Replacement paths derive from the already validated WAL path.
    private void PublishTruncatedWal(long keepFrom)
    {
        var pending = _filePath + ".pending." + Guid.NewGuid().ToString("N");
        var effectiveFirstSeq = Math.Max(keepFrom, 1);
        var writeBuffer = ArrayPool<byte>.Shared.Rent(ScanBufferSize);
        try
        {
            var newLength = WritePendingTruncatedWal(pending, keepFrom, effectiveFirstSeq, writeBuffer);

            _streamClosed = true;
            _stream.Dispose();
            try
            {
                DurableFilePublication.Replace(pending, _filePath);
#pragma warning disable IDISP003 // The previous stream was disposed before attempting atomic replacement.
                _stream = new FileStream(
                    _filePath,
                    FileMode.Open,
                    FileAccess.ReadWrite,
                    FileShare.Read,
                    GetStreamBufferSize(),
                    GetFileOptions());
#pragma warning restore IDISP003
                _streamClosed = false;
                _firstSequenceNumber = effectiveFirstSeq;
                _currentSequenceNumber = Math.Max(_currentSequenceNumber, effectiveFirstSeq - 1);
                _writeOffset = newLength;
                _streamAtEnd = false;
                _hasBufferedWrites = false;
            }
            catch (Exception ex)
            {
                // A failed durability barrier or reopen leaves an uncertain WAL.
                // The original stream is already closed; require recovery.
                _writeFailure = ex;
                throw;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(writeBuffer, clearArray: true);
            if (File.Exists(pending))
            {
                File.Delete(pending);
            }
        }
    }

    private long WritePendingTruncatedWal(string pendingPath, long keepFrom, long effectiveFirstSeq, byte[] writeBuffer)
    {
        using var output = new FileStream(
            pendingPath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            BufferedStreamSize,
            FileOptions.None);
        var header = new WalFileHeader(effectiveFirstSeq, _fileFlags, _integrityTagLength);
        Span<byte> headerBytes = stackalloc byte[WalConstants.FileHeaderSize];
        MemoryMarshal.Write(headerBytes, in header);
        output.Write(headerBytes);

        var streamWriter = new RetainedEntryStreamVisitor(output, writeBuffer);
        _ = ScanEntries(keepFrom, ref streamWriter, out _, out _);
        streamWriter.Flush();
        output.Flush(flushToDisk: true);
        return output.Length;
    }
#pragma warning restore SCS0018, SEC0116

#pragma warning disable MA0051 // Method is too long
    private long ScanEntries<TVisitor>(
        long fromSequenceNumber,
        ref TVisitor visitor,
        out long lastSequenceNumber,
        out long lastCheckpointSequenceNumber)
        where TVisitor : struct, IWalEntryVisitor
    {
        if (_hasBufferedWrites)
        {
            _stream.Flush(flushToDisk: false);
            _hasBufferedWrites = false;
        }

        var fileLength = _stream.Length;
        var validEnd = (long)WalConstants.FileHeaderSize;
        var previousSequence = _firstSequenceNumber - 1;
        lastSequenceNumber = previousSequence;
        lastCheckpointSequenceNumber = 0;

        if (fileLength <= WalConstants.FileHeaderSize)
        {
            return validEnd;
        }

        var buffer = ArrayPool<byte>.Shared.Rent(ScanBufferSize);
        var checksum = new Crc32();
        var filePos = (long)WalConstants.FileHeaderSize;
        var buffered = 0;
        var pos = 0;

        try
        {
            while (true)
            {
                var available = RefillScanBuffer(buffer, fileLength, ref filePos, ref pos, ref buffered);
                if (available < WalConstants.EntryHeaderSize)
                {
                    break;
                }

                var headerSpan = buffer.AsSpan(pos, WalConstants.EntryHeaderSize);
                var header = MemoryMarshal.Read<WalEntryHeader>(headerSpan);
                ValidateEntryHeader(in header, previousSequence);

                var entrySize = WalConstants.EntryHeaderSize + header.PayloadSize + _integrityTagLength;
                if (available < entrySize)
                {
                    break;
                }

                var payloadSpan = buffer.AsSpan(pos + WalConstants.EntryHeaderSize, header.PayloadSize);
                var integrityTagSpan = buffer.AsSpan(pos + WalConstants.EntryHeaderSize + header.PayloadSize, _integrityTagLength);
                VerifyEntryIntegrity(headerSpan, payloadSpan, integrityTagSpan, header.Checksum, checksum);

                previousSequence = header.SequenceNumber;
                lastSequenceNumber = header.SequenceNumber;
                if (header.EntryType == WalEntryType.Checkpoint)
                {
                    lastCheckpointSequenceNumber = header.SequenceNumber;
                }

                pos += entrySize;
                validEnd += entrySize;

                if (header.SequenceNumber >= fromSequenceNumber)
                {
                    visitor.Visit(in header, payloadSpan, integrityTagSpan);
                }
            }

            return validEnd;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }
#pragma warning restore MA0051

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int RefillScanBuffer(
        byte[] buffer,
        long fileLength,
        ref long filePos,
        ref int pos,
        ref int buffered)
    {
        var available = buffered - pos;
        if (available >= MaxKnownRecordSize || filePos >= fileLength)
        {
            return available;
        }

        if (available > 0 && pos > 0)
        {
            buffer.AsSpan(pos, available).CopyTo(buffer);
        }

        buffered = available;
        pos = 0;

        while (buffered < buffer.Length && filePos < fileLength)
        {
            var toRead = (int)Math.Min(buffer.Length - buffered, fileLength - filePos);
            var read = RandomAccess.Read(_stream.SafeFileHandle, buffer.AsSpan(buffered, toRead), filePos);
            if (read <= 0)
            {
                break;
            }

            buffered += read;
            filePos += read;
        }

        return buffered - pos;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void VerifyEntryIntegrity(
        ReadOnlySpan<byte> headerSpan,
        ReadOnlySpan<byte> payloadSpan,
        ReadOnlySpan<byte> integrityTagSpan,
        uint headerChecksum,
        Crc32 checksum)
    {
        if (_checksumEnabled)
        {
            var expectedChecksum = ComputeChecksum(headerSpan[..25], payloadSpan, checksum);
            if (expectedChecksum != headerChecksum)
            {
                throw new InvalidDataException("WAL entry checksum mismatch.");
            }
        }

        if (_integrityTagLength > 0)
        {
            var verifyResult = _blockProtector.Verify(headerSpan, payloadSpan, integrityTagSpan);
            if (!verifyResult.Success)
            {
                throw new InvalidDataException("WAL entry integrity verification failed.");
            }
        }
    }

    [SkipLocalsInit]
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
            ThrowIfUnavailable();
            if (entryType != WalEntryType.Checkpoint)
            {
                ArgumentOutOfRangeException.ThrowIfNegative(observationIndex);
            }

            var seqNum = checked(_currentSequenceNumber + 1);
            var totalLen = WalConstants.EntryHeaderSize + payload.Length + _integrityTagLength;
            var rented = totalLen > StackRecordBufferSize ? ArrayPool<byte>.Shared.Rent(totalLen) : null;
            var record = rented is null
                ? stackalloc byte[StackRecordBufferSize]
                : rented.AsSpan();

            try
            {
                var recordSlice = record[..totalLen];
                EncodeRecord(seqNum, entryType, observationIndex, DateTime.UtcNow.Ticks, payload, recordSlice);
                WriteEncodedRecord(recordSlice, payload.Length);
            }
            finally
            {
                if (rented != null)
                {
                    ArrayPool<byte>.Shared.Return(rented, clearArray: true);
                }
            }

            _currentSequenceNumber = seqNum;
            return seqNum;
        }
    }

    private void WriteEncodedRecord(ReadOnlySpan<byte> recordSlice, int payloadLength)
    {
        try
        {
            if (WriteObserver is { } observer)
            {
                if (!_streamAtEnd)
                {
                    _stream.Position = _writeOffset;
                    _streamAtEnd = true;
                }

                var payloadSlice = recordSlice.Slice(WalConstants.EntryHeaderSize, payloadLength);
                var tagSlice = recordSlice.Slice(WalConstants.EntryHeaderSize + payloadLength, _integrityTagLength);
                WriteObservedEntry(recordSlice[..WalConstants.EntryHeaderSize], payloadSlice, tagSlice, observer);
                _writeOffset += recordSlice.Length;
                _hasBufferedWrites = true;
            }
            else
            {
                WriteBufferChunk(recordSlice);
            }

            FlushAccordingToPolicy();
        }
        catch (Exception ex)
        {
            // Header/payload/tag or fsync may have reached disk despite failure.
            // Do not append behind an uncertain tail or publish a cutoff over it.
            _writeFailure = ex;
            throw;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void EncodeRecord(
        long seqNum,
        WalEntryType entryType,
        int observationIndex,
        long timestamp,
        ReadOnlySpan<byte> payload,
        Span<byte> recordSlice)
    {
        MemoryMarshal.Write(recordSlice, seqNum);
        recordSlice[8] = (byte)entryType;
        MemoryMarshal.Write(recordSlice.Slice(9), observationIndex);
        MemoryMarshal.Write(recordSlice.Slice(13), timestamp);
        MemoryMarshal.Write(recordSlice.Slice(21), payload.Length);

        var payloadSlice = recordSlice.Slice(WalConstants.EntryHeaderSize, payload.Length);
        if (!payload.IsEmpty)
        {
            payload.CopyTo(payloadSlice);
        }

        var checksum = _checksumEnabled
            ? ComputeChecksum(recordSlice[..25], payloadSlice, _writeCrc)
            : 0u;
        MemoryMarshal.Write(recordSlice.Slice(25), checksum);

        if (_integrityTagLength > 0)
        {
            var tagSlice = recordSlice.Slice(WalConstants.EntryHeaderSize + payload.Length, _integrityTagLength);
            var protectResult = _blockProtector.Protect(recordSlice[..WalConstants.EntryHeaderSize], payloadSlice, tagSlice);
            if (!protectResult.Success)
            {
                throw new CryptographicException($"Failed to produce integrity tag: {protectResult.Reason}.");
            }
        }
    }

    private void WriteObservedEntry(ReadOnlySpan<byte> header, ReadOnlySpan<byte> payload, ReadOnlySpan<byte> integrityTag, Action<WalWriteStage> observer)
    {
        ArgumentNullException.ThrowIfNull(observer);
        _stream.Write(header);
        observer(WalWriteStage.HeaderWritten);
        _stream.Write(payload);
        observer(WalWriteStage.PayloadWritten);
        _stream.Write(integrityTag);
        observer(WalWriteStage.TagWritten);
    }

    private void InitializeNewFile()
    {
        var header = new WalFileHeader(firstSequenceNumber: 1, flags: _fileFlags, reserved: _integrityTagLength);
        Span<byte> headerBytes = stackalloc byte[WalConstants.FileHeaderSize];
        MemoryMarshal.Write(headerBytes, in header);

        _stream.Write(headerBytes);
        _writeOffset = WalConstants.FileHeaderSize;
        _streamAtEnd = true;
        _hasBufferedWrites = true;
        FlushAccordingToPolicy(force: true);

        _currentSequenceNumber = 0;
        _lastCheckpointSequenceNumber = 0;
    }

    private void LoadExistingFile(bool scanEntries)
    {
        var fileLength = _stream.Length;
        if (fileLength < WalConstants.FileHeaderSize)
        {
            throw new InvalidDataException("WAL file header is incomplete.");
        }

        Span<byte> headerBytes = stackalloc byte[WalConstants.FileHeaderSize];
        _stream.Position = 0;
        _stream.ReadExactly(headerBytes);

        var header = MemoryMarshal.Read<WalFileHeader>(headerBytes);
        _fileFlags = (WalFileFeatures)header.Flags;
        ValidateFileHeaderAndFeatures(in header, _fileFlags);

        _integrityTagLength = _fileFlags.HasFlag(WalFileFeatures.HasIntegrityTrailer)
            ? (int)header.Reserved
            : 0;
        _checksumEnabled = _fileFlags.HasFlag(WalFileFeatures.ChecksumEnabled);
        ValidateProtectorCompatibility();

        _firstSequenceNumber = header.FirstSequenceNumber;
        _currentSequenceNumber = header.FirstSequenceNumber - 1;
        _lastCheckpointSequenceNumber = 0;
        _writeOffset = fileLength;
        _streamAtEnd = false;

        if (!scanEntries)
        {
            _pendingInitialScan = true;
            return;
        }

        var noOp = default(NoOpVisitor);
        var validEnd = ScanEntries(long.MaxValue, ref noOp, out var lastSeq, out var lastCkpt);
        if (validEnd < fileLength)
        {
            // Only a physically incomplete final record can be repaired. A complete
            // invalid record throws above and leaves the file unchanged.
            _stream.SetLength(validEnd);
            _stream.Flush(flushToDisk: true);
        }

        _writeOffset = validEnd;
        _streamAtEnd = false;
        _currentSequenceNumber = lastSeq;
        _lastCheckpointSequenceNumber = lastCkpt;
    }

    private void ValidateProtectorCompatibility()
    {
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
    }

    private int GetStreamBufferSize() =>
        _flushPolicy == FlushPolicy.EveryWrite ? 4096 : BufferedStreamSize;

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
            WriteObserver?.Invoke(WalWriteStage.BeforeFlush);
            if (_hasBufferedWrites || _enableFsync)
            {
                _stream.Flush(flushToDisk: _enableFsync);
                _hasBufferedWrites = false;
            }

            WriteObserver?.Invoke(WalWriteStage.AfterFlush);
            _lastFlushTicks = Stopwatch.GetTimestamp();
            return;
        }

        if (_flushPolicy == FlushPolicy.Batch)
        {
            var nowTimestamp = Stopwatch.GetTimestamp();
            if (_flushInterval <= TimeSpan.Zero
                || _lastFlushTicks == 0
                || Stopwatch.GetElapsedTime(_lastFlushTicks, nowTimestamp) >= _flushInterval)
            {
                WriteObserver?.Invoke(WalWriteStage.BeforeFlush);
                _stream.Flush(flushToDisk: _enableFsync);
                _hasBufferedWrites = false;
                WriteObserver?.Invoke(WalWriteStage.AfterFlush);
                _lastFlushTicks = nowTimestamp;
            }
        }
    }

    private readonly struct NoOpVisitor : IWalEntryVisitor
    {
        public void Visit(in WalEntryHeader header, ReadOnlySpan<byte> payload, ReadOnlySpan<byte> integrityTag)
        {
        }
    }

    private readonly struct ListCollectorVisitor(List<WalEntry> results) : IWalEntryVisitor
    {
        public void Visit(in WalEntryHeader header, ReadOnlySpan<byte> payload, ReadOnlySpan<byte> integrityTag)
        {
            var payloadArray = payload.IsEmpty
                ? ImmutableArray<byte>.Empty
                : ImmutableCollectionsMarshal.AsImmutableArray(payload.ToArray());
            var tagArray = integrityTag.IsEmpty
                ? ImmutableArray<byte>.Empty
                : ImmutableCollectionsMarshal.AsImmutableArray(integrityTag.ToArray());
            results.Add(new WalEntry(header, payloadArray, tagArray));
        }
    }

    private struct RetainedEntryStreamVisitor(FileStream output, byte[] buffer) : IWalEntryVisitor
    {
        private int _offset;

        public void Visit(in WalEntryHeader header, ReadOnlySpan<byte> payload, ReadOnlySpan<byte> integrityTag)
        {
            var entrySize = WalConstants.EntryHeaderSize + payload.Length + integrityTag.Length;
            if (_offset + entrySize > buffer.Length)
            {
                Flush();
            }

            var dst = buffer.AsSpan(_offset, entrySize);
            MemoryMarshal.Write(dst, in header);
            if (!payload.IsEmpty)
            {
                payload.CopyTo(dst.Slice(WalConstants.EntryHeaderSize, payload.Length));
            }

            if (!integrityTag.IsEmpty)
            {
                integrityTag.CopyTo(dst.Slice(WalConstants.EntryHeaderSize + payload.Length, integrityTag.Length));
            }

            _offset += entrySize;
        }

        public void Flush()
        {
            if (_offset > 0)
            {
                output.Write(buffer, 0, _offset);
                _offset = 0;
            }
        }
    }
}
