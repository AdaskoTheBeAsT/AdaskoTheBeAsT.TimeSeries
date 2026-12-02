using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Hashing;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace AdaskoTheBeAsT.TimeSeries.Serialization;

/// <summary>
/// Writer with atomic append support for ATBT files.
/// </summary>
public sealed class TimeSeriesWriter : IDisposable
{
    private const int DefaultInitialCapacity = 1000;
    private const int GrowthFactor = 2;
    private const int MaxCapacity = int.MaxValue / AtbtConstants.ValueEntrySize;
    private const int GrowthChunkObservations = 4096;

    private readonly string _filePath;
    private readonly byte[] _valueBuffer;
    private readonly byte[] _indexBuffer;
    private readonly byte[] _footerBuffer;
    private readonly Dictionary<long, List<RevisionEntry>> _revisions;
    private readonly DurabilityOptions _durabilityOptions;
    private readonly FlushPolicy _flushPolicy;
    private readonly bool _enableFsync;
    private readonly TimeSpan _flushInterval;
    private FileStream _stream;
    private BinaryWriter _writer;
    private Crc64 _runningChecksum;
    private AtbtHeader _header;
    private long _currentObservationCount;
    private int _currentCapacity;
    private long _lastFlushTicks;
    private Exception? _fault;
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="TimeSeriesWriter"/> class.
    /// </summary>
    /// <param name="filePath">Path to the ATBT file.</param>
    /// <param name="createNew">Create a new file or open existing.</param>
    /// <param name="initialCapacity">Initial capacity for new files (default: 1000).</param>
    /// <param name="durabilityOptions">Durability controls for flush/fsync policy.</param>
    public TimeSeriesWriter(string filePath, bool createNew = false, int initialCapacity = DefaultInitialCapacity, DurabilityOptions? durabilityOptions = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        if (initialCapacity <= 0 || initialCapacity > MaxCapacity)
        {
            throw new ArgumentOutOfRangeException(nameof(initialCapacity), $"Initial capacity must be between 1 and {MaxCapacity}.");
        }

        _filePath = filePath;
        _durabilityOptions = durabilityOptions ?? DurabilityOptions.Default;
        _flushPolicy = _durabilityOptions.FlushPolicy;
        _enableFsync = _durabilityOptions.EnableFsync;
        _flushInterval = _durabilityOptions.FlushInterval;
        _valueBuffer = new byte[AtbtConstants.ValueEntrySize];
        _indexBuffer = new byte[AtbtConstants.IndexEntrySize];
        _footerBuffer = new byte[AtbtConstants.FooterSize];
        _revisions = new Dictionary<long, List<RevisionEntry>>();
        _runningChecksum = new Crc64();

        if (!createNew && !File.Exists(filePath))
        {
            throw new FileNotFoundException("ATBT file not found.", filePath);
        }

#pragma warning disable SCS0018 // Potential Path Traversal vulnerability was found where '{0}' in '{1}' may be tainted by user-controlled data from '{2}' in method '{3}'.
        _stream = new FileStream(
            filePath,
            createNew ? FileMode.Create : FileMode.Open,
            FileAccess.ReadWrite,
            FileShare.Read,
            4096,
            GetFileOptions());
#pragma warning restore SCS0018 // Potential Path Traversal vulnerability was found where '{0}' in '{1}' may be tainted by user-controlled data from '{2}' in method '{3}'.
        _writer = new BinaryWriter(_stream);

        try
        {
            if (createNew)
            {
                InitializeNewFile(initialCapacity);
            }
            else
            {
                LoadExistingHeader();
            }
        }
        catch
        {
            _writer.Dispose();
            _stream.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Gets the current observation count.
    /// </summary>
    public long ObservationCount => _currentObservationCount;

    /// <summary>
    /// Gets the current revision count.
    /// </summary>
    public int RevisionCount => _revisions.Values.Sum(list => list.Count);

    /// <summary>
    /// Adds a revision for a specific observation date.
    /// If the revision is the same as the last revision (ignoring revision date), it is not added.
    /// </summary>
    /// <param name="observationDate">The observation date to add a revision for.</param>
    /// <param name="revision">The revision entry to add.</param>
    /// <returns>True if the revision was added; false if it was a duplicate.</returns>
    public bool AddRevision(DateTime observationDate, in RevisionEntry revision)
    {
        ThrowIfUnavailable();

        var dateTicks = observationDate.Ticks;

        if (!_revisions.TryGetValue(dateTicks, out var revisionList))
        {
            revisionList = [];
            _revisions[dateTicks] = revisionList;
        }

        // Deduplication: check if the last revision is the same (ignoring revision date)
        if (revisionList.Count > 0 && revisionList[^1].EqualsIgnoringRevisionDate(revision))
        {
            return false;
        }

        if (revisionList.Count >= ushort.MaxValue)
        {
            throw new InvalidOperationException($"Cannot store more than {ushort.MaxValue} revisions for a single observation date.");
        }

        revisionList.Add(revision);
        return true;
    }

    /// <summary>
    /// Adds multiple revisions for a specific observation date.
    /// Duplicates (same content ignoring revision date) are skipped.
    /// </summary>
    /// <param name="observationDate">The observation date to add revisions for.</param>
    /// <param name="revisions">The revision entries to add.</param>
    /// <returns>Number of revisions actually added (excluding duplicates).</returns>
    public int AddRevisions(DateTime observationDate, ReadOnlySpan<RevisionEntry> revisions)
    {
        ThrowIfUnavailable();

        var added = 0;
        foreach (ref readonly var revision in revisions)
        {
            if (AddRevision(observationDate, in revision))
            {
                added++;
            }
        }

        return added;
    }

    /// <summary>
    /// Gets the revisions for a specific observation date.
    /// </summary>
    /// <param name="observationDate">The observation date.</param>
    /// <returns>Read-only list of revisions, or empty if none.</returns>
    public IReadOnlyList<RevisionEntry> GetRevisions(DateTime observationDate)
    {
        ThrowIfUnavailable();

        return _revisions.TryGetValue(observationDate.Ticks, out var list)
            ? list
            : [];
    }

    /// <summary>
    /// Appends a single observation - O(1) with fsync.
    /// </summary>
    /// <param name="date">Observation date.</param>
    /// <param name="value">Observation value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Append(DateTime date, decimal value)
    {
        ThrowIfUnavailable();
        EnsureCapacity(1);

        var valueOffset = checked(_header.ValuesOffset + (_currentObservationCount * AtbtConstants.ValueEntrySize));
        WriteValueEntry(valueOffset, date, value);

        var indexOffset = checked(_header.IndexOffset + 4 + (_currentObservationCount * AtbtConstants.IndexEntrySize));
        WriteIndexEntry(indexOffset, date, checked((int)(_currentObservationCount * AtbtConstants.ValueEntrySize)));

        _stream.Position = _header.IndexOffset;
        _writer.Write(checked((int)(_currentObservationCount + 1)));

        _currentObservationCount++;
        WriteFooter();

        FlushAccordingToPolicy();
    }

    /// <summary>
    /// Batch append for better performance.
    /// </summary>
    /// <param name="observations">Observations to append.</param>
    [SkipLocalsInit]
#pragma warning disable MA0051 // Method is too long
    public void AppendBatch(ReadOnlySpan<(DateTime Date, decimal Value)> observations)
#pragma warning restore MA0051 // Method is too long
    {
        ThrowIfUnavailable();

        if (observations.IsEmpty)
        {
            return;
        }

        EnsureCapacity(observations.Length);

        var startValueOffset = checked(_header.ValuesOffset + (_currentObservationCount * AtbtConstants.ValueEntrySize));
        var startIndexOffset = checked(_header.IndexOffset + 4 + (_currentObservationCount * AtbtConstants.IndexEntrySize));

        var totalValueBytes = checked(observations.Length * AtbtConstants.ValueEntrySize);
        var totalIndexBytes = checked(observations.Length * AtbtConstants.IndexEntrySize);

        var valueBuffer = ArrayPool<byte>.Shared.Rent(totalValueBytes);
        var indexBuffer = ArrayPool<byte>.Shared.Rent(totalIndexBytes);

        try
        {
            unsafe
            {
                fixed (byte* vPtr = valueBuffer)
                {
                    fixed (byte* iPtr = indexBuffer)
                    {
                        var vp = vPtr;
                        var ip = iPtr;

                        for (var i = 0; i < observations.Length; i++)
                        {
                            var (date, value) = observations[i];

                            *(long*)vp = date.Ticks;
                            *(decimal*)(vp + 8) = value;
                            vp += AtbtConstants.ValueEntrySize;

                            *(long*)ip = date.Ticks;
                            *(int*)(ip + 8) = checked((int)((_currentObservationCount + i) * AtbtConstants.ValueEntrySize));
                            ip += AtbtConstants.IndexEntrySize;
                        }
                    }
                }
            }

            _stream.Position = startValueOffset;
            _stream.Write(valueBuffer, 0, totalValueBytes);

            _runningChecksum.Append(valueBuffer.AsSpan(0, totalValueBytes));

            _stream.Position = startIndexOffset;
            _stream.Write(indexBuffer, 0, totalIndexBytes);

            _currentObservationCount += observations.Length;
            _stream.Position = _header.IndexOffset;
            _writer.Write(checked((int)_currentObservationCount));

            WriteFooter();

            FlushAccordingToPolicy();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(valueBuffer);
            ArrayPool<byte>.Shared.Return(indexBuffer);
        }
    }

    /// <summary>
    /// Batch append directly from blittable <see cref="ValueEntry"/> observations.
    /// Blits values directly to disk without an intermediate value serialization buffer.
    /// </summary>
    /// <param name="observations">Observations to append.</param>
    [SkipLocalsInit]
    public void AppendBatch(ReadOnlySpan<ValueEntry> observations)
    {
        ThrowIfUnavailable();

        if (observations.IsEmpty)
        {
            return;
        }

        EnsureCapacity(observations.Length);

        var startValueOffset = checked(_header.ValuesOffset + (_currentObservationCount * AtbtConstants.ValueEntrySize));
        var startIndexOffset = checked(_header.IndexOffset + 4 + (_currentObservationCount * AtbtConstants.IndexEntrySize));

        var valueBytes = MemoryMarshal.AsBytes(observations);
        var totalIndexBytes = checked(observations.Length * AtbtConstants.IndexEntrySize);
        var indexBuffer = ArrayPool<byte>.Shared.Rent(totalIndexBytes);

        try
        {
            unsafe
            {
                fixed (byte* iPtr = indexBuffer)
                {
                    var ip = iPtr;
                    for (var i = 0; i < observations.Length; i++)
                    {
                        *(long*)ip = observations[i].DateTicks;
                        *(int*)(ip + 8) = checked((int)((_currentObservationCount + i) * AtbtConstants.ValueEntrySize));
                        ip += AtbtConstants.IndexEntrySize;
                    }
                }
            }

            _stream.Position = startValueOffset;
            _stream.Write(valueBytes);
            _runningChecksum.Append(valueBytes);

            _stream.Position = startIndexOffset;
            _stream.Write(indexBuffer, 0, totalIndexBytes);

            _currentObservationCount += observations.Length;
            _stream.Position = _header.IndexOffset;
            _writer.Write(checked((int)_currentObservationCount));

            WriteFooter();
            FlushAccordingToPolicy();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(indexBuffer);
        }
    }

    /// <summary>
    /// Batch append from enumerable.
    /// </summary>
    /// <param name="observations">Observations to append.</param>
    public void AppendBatch(IEnumerable<(DateTime Date, decimal Value)> observations)
    {
        ThrowIfUnavailable();
        ArgumentNullException.ThrowIfNull(observations);
        var array = observations.ToArray();
        AppendBatch(array.AsSpan());
    }

    /// <summary>
    /// Flushes any pending revisions to the file.
    /// </summary>
    public void Flush()
    {
        ThrowIfUnavailable();

        if (_revisions.Count > 0)
        {
            WriteRevisionsSection();
        }

        FlushAccordingToPolicy(force: true);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        try
        {
            if (_fault == null)
            {
                if (_revisions.Count > 0)
                {
                    WriteRevisionsSection();
                }

                FlushAccordingToPolicy(force: true);
            }
        }
        finally
        {
            _writer?.Dispose();
            _stream?.Dispose();
        }
    }

    // Compaction transfers existing history verbatim. Public ingestion's
    // duplicate-content filtering must not discard previously exposed entries.
    internal void AddCompactedRevisionHistory(DateTime observationDate, ReadOnlySpan<RevisionEntry> revisions)
    {
        ThrowIfUnavailable();

        if (!_revisions.TryGetValue(observationDate.Ticks, out var history))
        {
            history = [];
            _revisions[observationDate.Ticks] = history;
        }

        if (history.Count + revisions.Length > ushort.MaxValue)
        {
            throw new InvalidOperationException($"Cannot store more than {ushort.MaxValue} revisions for a single observation date.");
        }

        foreach (ref readonly var revision in revisions)
        {
            history.Add(revision);
        }
    }

    private static unsafe void WriteFooter(
        Stream stream,
        in AtbtHeader header,
        long observationCount,
        ulong dataChecksum,
        Span<byte> footerBuffer)
    {
        Span<byte> headerBytes = stackalloc byte[AtbtConstants.HeaderSize];
        MemoryMarshal.Write(headerBytes, in header);
        var headerChecksum = Crc32.HashToUInt32(headerBytes);

        fixed (byte* ptr = footerBuffer)
        {
            *(long*)ptr = observationCount;
            *(long*)(ptr + 8) = DateTime.UtcNow.Ticks;
            *(ulong*)(ptr + 16) = dataChecksum;
            *(uint*)(ptr + 24) = headerChecksum;
            *(uint*)(ptr + 28) = AtbtConstants.MagicReversed;
        }

        stream.Position = header.FooterOffset;
        stream.Write(footerBuffer[..AtbtConstants.FooterSize]);
    }

    private static void TryDeleteTempFile(string tempPath)
    {
        if (!File.Exists(tempPath))
        {
            return;
        }

        try
        {
#pragma warning disable SCS0018
#pragma warning disable SEC0116
            File.Delete(tempPath);
#pragma warning restore SEC0116
#pragma warning restore SCS0018
        }
        catch (IOException ex)
        {
            _ = ex;
        }
    }

    private void ThrowIfUnavailable()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_fault != null)
        {
            throw new InvalidOperationException("The ATBT writer is faulted after a failed file growth operation.", _fault);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private unsafe void WriteValueEntry(long offset, DateTime date, decimal value)
    {
        fixed (byte* ptr = _valueBuffer)
        {
            *(long*)ptr = date.Ticks;
            *(decimal*)(ptr + 8) = value;
        }

        _stream.Position = offset;
        _stream.Write(_valueBuffer, 0, AtbtConstants.ValueEntrySize);
        _runningChecksum.Append(_valueBuffer);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private unsafe void WriteIndexEntry(long offset, DateTime date, int valueOffset)
    {
        fixed (byte* ptr = _indexBuffer)
        {
            *(long*)ptr = date.Ticks;
            *(int*)(ptr + 8) = valueOffset;
        }

        _stream.Position = offset;
        _stream.Write(_indexBuffer, 0, AtbtConstants.IndexEntrySize);
    }

    private void WriteFooter()
    {
        WriteFooter(_stream, _header, _currentObservationCount, _runningChecksum.GetCurrentHashAsUInt64(), _footerBuffer);
    }

    private void InitializeNewFile(int capacity)
    {
        _currentCapacity = capacity;
        long metadataOffset = AtbtConstants.HeaderSize;
        var metadataLength = 0;
        var indexOffset = metadataOffset + metadataLength;
        var valuesOffset = checked(indexOffset + 4 + ((long)capacity * AtbtConstants.IndexEntrySize));
        var footerOffset = checked(valuesOffset + ((long)capacity * AtbtConstants.ValueEntrySize));

        _header = new AtbtHeader(
            flags: AtbtFeatures.HasIndex | AtbtFeatures.IsSorted | AtbtFeatures.IsAppendOnly,
            metadataOffset: metadataOffset,
            indexOffset: indexOffset,
            valuesOffset: valuesOffset,
            footerOffset: footerOffset,
            metadataLength: metadataLength);

        Span<byte> headerBytes = stackalloc byte[AtbtConstants.HeaderSize];
        MemoryMarshal.Write(headerBytes, in _header);

        _stream.Write(headerBytes);

        _stream.Position = indexOffset;
        _writer.Write(0);

        _stream.SetLength(checked(footerOffset + AtbtConstants.FooterSize));

        _currentObservationCount = 0;
        WriteFooter();

        FlushAccordingToPolicy(force: true);
    }

    private void LoadExistingHeader()
    {
        var footer = ReadAndValidateExistingHeaderAndFooter();
        _currentObservationCount = footer.ObservationCount;

        var valuesEndOffset = ResolveValuesEndOffsetAndLoadRevisions();
        _currentCapacity = checked((int)((valuesEndOffset - _header.ValuesOffset) / AtbtConstants.ValueEntrySize));
        if (_currentObservationCount > _currentCapacity)
        {
            throw new InvalidDataException("ATBT observation count exceeds values capacity.");
        }

        SeedRunningChecksum();
    }

    private AtbtFooter ReadAndValidateExistingHeaderAndFooter()
    {
        if (_stream.Length < AtbtConstants.HeaderSize + AtbtConstants.FooterSize)
        {
            throw new InvalidDataException("ATBT file header is incomplete.");
        }

        Span<byte> headerBuffer = stackalloc byte[AtbtConstants.HeaderSize];
        _stream.Position = 0;
        _stream.ReadExactly(headerBuffer);
        _header = MemoryMarshal.Read<AtbtHeader>(headerBuffer);

        if (!_header.IsValid())
        {
            throw new InvalidDataException("Invalid ATBT file format.");
        }

        if (_header.FooterOffset < AtbtConstants.HeaderSize
            || _header.FooterOffset > _stream.Length - AtbtConstants.FooterSize)
        {
            throw new InvalidDataException("ATBT file footer is incomplete.");
        }

        if (_header.ValuesOffset < AtbtConstants.HeaderSize || _header.ValuesOffset > _header.FooterOffset)
        {
            throw new InvalidDataException("ATBT values offset is outside payload bounds.");
        }

        _stream.Position = _header.FooterOffset;
        Span<byte> footerBuffer = stackalloc byte[AtbtConstants.FooterSize];
        _stream.ReadExactly(footerBuffer);

        var footer = MemoryMarshal.Read<AtbtFooter>(footerBuffer);
        if (!footer.IsValid())
        {
            throw new InvalidDataException("Invalid ATBT footer format.");
        }

        if (footer.ObservationCount < 0 || footer.ObservationCount > MaxCapacity)
        {
            throw new InvalidDataException("Invalid ATBT observation count.");
        }

        return footer;
    }

    private long ResolveValuesEndOffsetAndLoadRevisions()
    {
        if (!_header.Flags.HasFlag(AtbtFeatures.HasRevisions) || _header.RevisionsOffset <= 0)
        {
            return _header.FooterOffset;
        }

        if (_header.RevisionsOffset < _header.ValuesOffset
            || _header.RevisionsOffset > _header.FooterOffset - sizeof(int))
        {
            throw new InvalidDataException("ATBT revisions offset is outside payload bounds.");
        }

        LoadExistingRevisions(_header.RevisionsOffset, _header.FooterOffset);
        return _header.RevisionsOffset;
    }

    private void LoadExistingRevisions(long revisionsOffset, long footerOffset)
    {
        _stream.Position = revisionsOffset;
        Span<byte> countBuffer = stackalloc byte[sizeof(int)];
        _stream.ReadExactly(countBuffer);
        var groupCount = MemoryMarshal.Read<int>(countBuffer);
        if (groupCount < 0)
        {
            throw new InvalidDataException("Invalid ATBT revision group count.");
        }

        Span<byte> groupHeader = stackalloc byte[AtbtConstants.ValueEntryWithRevisionBaseSize];
        for (var i = 0; i < groupCount; i++)
        {
            if (footerOffset - _stream.Position < AtbtConstants.ValueEntryWithRevisionBaseSize)
            {
                throw new InvalidDataException("ATBT revision group header exceeds payload bounds.");
            }

            _stream.ReadExactly(groupHeader);
            var dateTicks = MemoryMarshal.Read<long>(groupHeader);
            var revisionCount = MemoryMarshal.Read<ushort>(groupHeader.Slice(sizeof(long)));

            var groupBytes = checked(revisionCount * AtbtConstants.RevisionEntrySize);
            if (groupBytes > footerOffset - _stream.Position)
            {
                throw new InvalidDataException("ATBT revision group entries exceed payload bounds.");
            }

            var list = new List<RevisionEntry>(revisionCount);
            if (groupBytes > 0)
            {
                var buffer = ArrayPool<byte>.Shared.Rent(groupBytes);
                try
                {
                    var span = buffer.AsSpan(0, groupBytes);
                    _stream.ReadExactly(span);
                    var entries = MemoryMarshal.Cast<byte, RevisionEntry>(span);
                    for (var j = 0; j < entries.Length; j++)
                    {
                        list.Add(entries[j]);
                    }
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }
            }

            _revisions[dateTicks] = list;
        }
    }

    private void SeedRunningChecksum()
    {
        _runningChecksum.Reset();
        var remainingBytes = checked(_currentObservationCount * AtbtConstants.ValueEntrySize);
        if (remainingBytes == 0)
        {
            return;
        }

        _stream.Position = _header.ValuesOffset;
        var buffer = ArrayPool<byte>.Shared.Rent(AtbtConstants.DefaultBufferSize);
        try
        {
            while (remainingBytes > 0)
            {
                var toRead = (int)Math.Min(remainingBytes, buffer.Length);
                var slice = buffer.AsSpan(0, toRead);
                _stream.ReadExactly(slice);
                _runningChecksum.Append(slice);
                remainingBytes -= toRead;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private void EnsureCapacity(int additionalCount)
    {
        var requiredCapacity = checked(_currentObservationCount + additionalCount);
        if (requiredCapacity > MaxCapacity)
        {
            throw new InvalidOperationException($"ATBT observation count cannot exceed {MaxCapacity}.");
        }

        if (requiredCapacity <= _currentCapacity)
        {
            return;
        }

        var doubledCapacity = (long)_currentCapacity * GrowthFactor;
        var targetCapacity = Math.Min(MaxCapacity, Math.Max(doubledCapacity, requiredCapacity));
        GrowFile((int)targetCapacity);
    }

#pragma warning disable MA0051 // Method is too long
    private void GrowFile(int newCapacity)
#pragma warning restore MA0051
    {
        var existingCount = checked((int)_currentObservationCount);
        long metadataOffset = AtbtConstants.HeaderSize;
        var metadataLength = 0;
        var indexOffset = metadataOffset + metadataLength;
        var valuesOffset = checked(indexOffset + 4 + ((long)newCapacity * AtbtConstants.IndexEntrySize));
        var valuesEndOffset = checked(valuesOffset + ((long)newCapacity * AtbtConstants.ValueEntrySize));

        var revisionsSectionSize = CalculateRevisionsSectionSize();
        var hasRevisions = _revisions.Count > 0;
        var revisionsOffset = 0;
        long footerOffset;
        var flags = AtbtFeatures.HasIndex | AtbtFeatures.IsSorted | AtbtFeatures.IsAppendOnly;

        if (hasRevisions)
        {
            if (valuesEndOffset > int.MaxValue)
            {
                throw new InvalidOperationException("ATBT revisions offset exceeds 32-bit signed integer range.");
            }

            revisionsOffset = (int)valuesEndOffset;
            footerOffset = checked(valuesEndOffset + revisionsSectionSize);
            flags |= AtbtFeatures.HasRevisions;
        }
        else
        {
            footerOffset = valuesEndOffset;
        }

        var newHeader = new AtbtHeader(
            flags: flags,
            metadataOffset: metadataOffset,
            indexOffset: indexOffset,
            valuesOffset: valuesOffset,
            footerOffset: footerOffset,
            metadataLength: metadataLength,
            indexEntrySize: AtbtConstants.IndexEntrySize,
            valueEntrySize: AtbtConstants.ValueEntrySize,
            revisionsOffset: revisionsOffset,
            createdTimestamp: _header.CreatedTimestamp);

        var tempPath = $"{_filePath}.{Guid.NewGuid():N}.tmp";
        var newChecksum = new Crc64();
        var replacedOriginal = false;

        try
        {
            WriteGrownTempFile(tempPath, newHeader, existingCount, newChecksum);

            _writer.Dispose();
            _stream.Dispose();
            replacedOriginal = true;

            if (_enableFsync)
            {
                DurableFilePublication.Replace(tempPath, _filePath);
            }
            else
            {
#pragma warning disable SCS0018
                File.Move(tempPath, _filePath, overwrite: true);
#pragma warning restore SCS0018
            }

#pragma warning disable IDISP003 // Dispose previous before re-assigning
#pragma warning disable SCS0018 // Potential Path Traversal vulnerability was found where '{0}' in '{1}' may be tainted by user-controlled data from '{2}' in method '{3}'.
            _stream = new FileStream(
                _filePath,
                FileMode.Open,
                FileAccess.ReadWrite,
                FileShare.Read,
                4096,
                GetFileOptions());
#pragma warning restore SCS0018 // Potential Path Traversal vulnerability was found where '{0}' in '{1}' may be tainted by user-controlled data from '{2}' in method '{3}'.
            _writer = new BinaryWriter(_stream);
#pragma warning restore IDISP003 // Dispose previous before re-assigning

            _header = newHeader;
            _currentCapacity = newCapacity;
            _runningChecksum = newChecksum;
            _lastFlushTicks = Stopwatch.GetTimestamp();
        }
        catch (Exception ex)
        {
            if (replacedOriginal)
            {
                _fault = ex;
            }

            throw;
        }
        finally
        {
            TryDeleteTempFile(tempPath);
        }
    }

    private void WriteGrownTempFile(string tempPath, in AtbtHeader newHeader, int existingCount, Crc64 newChecksum)
    {
#pragma warning disable SCS0018 // Potential Path Traversal vulnerability was found where '{0}' in '{1}' may be tainted by user-controlled data from '{2}' in method '{3}'.
        // The temp file is unpublished until atomic replacement; buffer sequentially and fsync once at the end.
        using var tempStream = new FileStream(
            tempPath,
            FileMode.CreateNew,
            FileAccess.ReadWrite,
            FileShare.None,
            4096,
            FileOptions.None);
#pragma warning restore SCS0018 // Potential Path Traversal vulnerability was found where '{0}' in '{1}' may be tainted by user-controlled data from '{2}' in method '{3}'.
        using var tempWriter = new BinaryWriter(tempStream);

        tempStream.SetLength(checked(newHeader.FooterOffset + AtbtConstants.FooterSize));

        Span<byte> headerBytes = stackalloc byte[AtbtConstants.HeaderSize];
        MemoryMarshal.Write(headerBytes, in newHeader);
        tempStream.Position = 0;
        tempStream.Write(headerBytes);

        tempStream.Position = newHeader.IndexOffset;
        tempWriter.Write(existingCount);

        if (existingCount > 0)
        {
            CopyExistingValuesAndIndex(tempStream, newHeader, existingCount, newChecksum);
        }

        if (_revisions.Count > 0)
        {
            WriteRevisionsPayload(tempStream, tempWriter, newHeader.RevisionsOffset);
        }

        Span<byte> footerBuffer = stackalloc byte[AtbtConstants.FooterSize];
        WriteFooter(tempStream, in newHeader, existingCount, newChecksum.GetCurrentHashAsUInt64(), footerBuffer);
        tempStream.Flush(flushToDisk: _enableFsync);
    }

    private unsafe void CopyExistingValuesAndIndex(
        FileStream tempStream,
        in AtbtHeader newHeader,
        int existingCount,
        Crc64 newChecksum)
    {
        var chunkValuesBytes = GrowthChunkObservations * AtbtConstants.ValueEntrySize;
        var chunkIndexBytes = GrowthChunkObservations * AtbtConstants.IndexEntrySize;
        var valueBuffer = ArrayPool<byte>.Shared.Rent(chunkValuesBytes);
        var indexBuffer = ArrayPool<byte>.Shared.Rent(chunkIndexBytes);

        try
        {
            var copied = 0;
            while (copied < existingCount)
            {
                var batchCount = Math.Min(GrowthChunkObservations, existingCount - copied);
                var batchValueBytes = batchCount * AtbtConstants.ValueEntrySize;
                var batchIndexBytes = batchCount * AtbtConstants.IndexEntrySize;

                _stream.Position = checked(_header.ValuesOffset + ((long)copied * AtbtConstants.ValueEntrySize));
                _stream.ReadExactly(valueBuffer.AsSpan(0, batchValueBytes));

                fixed (byte* vPtr = valueBuffer)
                {
                    fixed (byte* iPtr = indexBuffer)
                    {
                        var vp = vPtr;
                        var ip = iPtr;
                        for (var i = 0; i < batchCount; i++)
                        {
                            *(long*)ip = *(long*)vp;
                            *(int*)(ip + 8) = checked((copied + i) * AtbtConstants.ValueEntrySize);
                            vp += AtbtConstants.ValueEntrySize;
                            ip += AtbtConstants.IndexEntrySize;
                        }
                    }
                }

                tempStream.Position = checked(newHeader.ValuesOffset + ((long)copied * AtbtConstants.ValueEntrySize));
                tempStream.Write(valueBuffer, 0, batchValueBytes);
                newChecksum.Append(valueBuffer.AsSpan(0, batchValueBytes));

                tempStream.Position = checked(newHeader.IndexOffset + 4 + ((long)copied * AtbtConstants.IndexEntrySize));
                tempStream.Write(indexBuffer, 0, batchIndexBytes);

                copied += batchCount;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(valueBuffer);
            ArrayPool<byte>.Shared.Return(indexBuffer);
        }
    }

    private long CalculateRevisionsSectionSize()
    {
        if (_revisions.Count == 0)
        {
            return 0;
        }

        long revisionsSectionSize = sizeof(int);
#pragma warning disable S3267 // Avoid LINQ Select allocation in serialization loop
        foreach (var list in _revisions.Values)
#pragma warning restore S3267
        {
            var count = list.Count;
            if (count > ushort.MaxValue)
            {
                throw new InvalidOperationException($"Cannot store more than {ushort.MaxValue} revisions for a single observation date.");
            }

            revisionsSectionSize = checked(
                revisionsSectionSize
                + AtbtConstants.ValueEntryWithRevisionBaseSize
                + ((long)count * AtbtConstants.RevisionEntrySize));
        }

        return revisionsSectionSize;
    }

    private void WriteRevisionsPayload(Stream targetStream, BinaryWriter targetWriter, long revisionsOffset)
    {
        var count = _revisions.Count;
        targetStream.Position = revisionsOffset;
        targetWriter.Write(count);

        var keys = ArrayPool<long>.Shared.Rent(count);
        try
        {
            var idx = 0;
            foreach (var key in _revisions.Keys)
            {
                keys[idx++] = key;
            }

            Array.Sort(keys, 0, count);

            for (var i = 0; i < count; i++)
            {
                var dateTicks = keys[i];
                var list = _revisions[dateTicks];
                targetWriter.Write(dateTicks);
                targetWriter.Write(checked((ushort)list.Count));
                var entryBytes = MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(list));
                targetStream.Write(entryBytes);
            }
        }
        finally
        {
            ArrayPool<long>.Shared.Return(keys);
        }
    }

    private void WriteRevisionsSection()
    {
        if (_revisions.Count == 0)
        {
            return;
        }

        var revisionsSectionSize = CalculateRevisionsSectionSize();
        var revisionsOffsetLong = checked(_header.ValuesOffset + ((long)_currentCapacity * AtbtConstants.ValueEntrySize));
        if (revisionsOffsetLong > int.MaxValue)
        {
            throw new InvalidOperationException("ATBT revisions offset exceeds 32-bit signed integer range.");
        }

        var revisionsOffset = (int)revisionsOffsetLong;
        var newFooterOffset = checked(revisionsOffsetLong + revisionsSectionSize);

        // Extend file to accommodate revisions section
        _stream.SetLength(checked(newFooterOffset + AtbtConstants.FooterSize));

        // Write revisions section
        WriteRevisionsPayload(_stream, _writer, revisionsOffsetLong);

        // Update header with revisions offset and new footer offset, preserving CreatedTimestamp
        var flags = _header.Flags | AtbtFeatures.HasRevisions;
        _header = new AtbtHeader(
            flags: flags,
            metadataOffset: _header.MetadataOffset,
            indexOffset: _header.IndexOffset,
            valuesOffset: _header.ValuesOffset,
            footerOffset: newFooterOffset,
            metadataLength: _header.MetadataLength,
            indexEntrySize: _header.IndexEntrySize,
            valueEntrySize: _header.ValueEntrySize,
            revisionsOffset: revisionsOffset,
            createdTimestamp: _header.CreatedTimestamp);

        // Write updated header
        Span<byte> headerBytes = stackalloc byte[AtbtConstants.HeaderSize];
        MemoryMarshal.Write(headerBytes, in _header);
        _stream.Position = 0;
        _stream.Write(headerBytes);

        // Write footer at new position
        WriteFooter();

        FlushAccordingToPolicy(force: true);
    }

    private FileOptions GetFileOptions()
    {
        if (_enableFsync && _durabilityOptions.UseWriteThrough)
        {
            return FileOptions.WriteThrough;
        }

        return FileOptions.None;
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
                _stream.Flush(flushToDisk: _enableFsync);
                _lastFlushTicks = nowTimestamp;
            }
        }
    }
}
