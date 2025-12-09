using System;
using System.Buffers;
using System.Collections.Generic;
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

    private readonly FileStream _stream;
    private readonly BinaryWriter _writer;
    private readonly Crc64 _runningChecksum;
    private readonly byte[] _valueBuffer;
    private readonly byte[] _indexBuffer;
    private readonly byte[] _footerBuffer;
    private readonly Dictionary<long, List<RevisionEntry>> _revisions;
    private readonly DurabilityOptions _durabilityOptions;
    private readonly FlushPolicy _flushPolicy;
    private readonly bool _enableFsync;
    private readonly TimeSpan _flushInterval;
    private AtbtHeader _header;
    private long _currentObservationCount;
    private int _currentCapacity;
    private long _lastFlushTicks;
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
        if (initialCapacity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(initialCapacity), "Initial capacity must be positive.");
        }

        _durabilityOptions = durabilityOptions ?? DurabilityOptions.Default;
        _flushPolicy = _durabilityOptions.FlushPolicy;
        _enableFsync = _durabilityOptions.EnableFsync;
        _flushInterval = _durabilityOptions.FlushInterval;
        _valueBuffer = new byte[AtbtConstants.ValueEntrySize];
        _indexBuffer = new byte[AtbtConstants.IndexEntrySize];
        _footerBuffer = new byte[AtbtConstants.FooterSize];
        _revisions = new Dictionary<long, List<RevisionEntry>>();
        _runningChecksum = new Crc64();

        if (createNew)
        {
#pragma warning disable SCS0018 // Potential Path Traversal vulnerability was found where '{0}' in '{1}' may be tainted by user-controlled data from '{2}' in method '{3}'.
            _stream = new FileStream(
                filePath,
                FileMode.Create,
                FileAccess.ReadWrite,
                FileShare.Read,
                4096,
                GetFileOptions());
#pragma warning restore SCS0018 // Potential Path Traversal vulnerability was found where '{0}' in '{1}' may be tainted by user-controlled data from '{2}' in method '{3}'.
            _writer = new BinaryWriter(_stream);
            InitializeNewFile(initialCapacity);
        }
        else
        {
            if (!File.Exists(filePath))
            {
                throw new FileNotFoundException("ATBT file not found.", filePath);
            }

#pragma warning disable SCS0018 // Potential Path Traversal vulnerability was found where '{0}' in '{1}' may be tainted by user-controlled data from '{2}' in method '{3}'.
            _stream = new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.ReadWrite,
                FileShare.Read,
                4096,
                GetFileOptions());
#pragma warning restore SCS0018 // Potential Path Traversal vulnerability was found where '{0}' in '{1}' may be tainted by user-controlled data from '{2}' in method '{3}'.
            _writer = new BinaryWriter(_stream);
            LoadExistingHeader();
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
        EnsureCapacity(1);

        var valueOffset = _header.ValuesOffset + (_currentObservationCount * AtbtConstants.ValueEntrySize);
        WriteValueEntry(valueOffset, date, value);

        var indexOffset = _header.IndexOffset + 4 + (_currentObservationCount * AtbtConstants.IndexEntrySize);
        WriteIndexEntry(indexOffset, date, (int)(_currentObservationCount * AtbtConstants.ValueEntrySize));

        _stream.Position = _header.IndexOffset;
        _writer.Write((int)(_currentObservationCount + 1));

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
        if (observations.IsEmpty)
        {
            return;
        }

        EnsureCapacity(observations.Length);

        var startValueOffset = _header.ValuesOffset + (_currentObservationCount * AtbtConstants.ValueEntrySize);
        var startIndexOffset = _header.IndexOffset + 4 + (_currentObservationCount * AtbtConstants.IndexEntrySize);

        var totalValueBytes = observations.Length * AtbtConstants.ValueEntrySize;
        var totalIndexBytes = observations.Length * AtbtConstants.IndexEntrySize;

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
                            *(int*)(ip + 8) = (int)((_currentObservationCount + i) * AtbtConstants.ValueEntrySize);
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
            _writer.Write((int)_currentObservationCount);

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
    /// Batch append from enumerable.
    /// </summary>
    /// <param name="observations">Observations to append.</param>
    public void AppendBatch(IEnumerable<(DateTime Date, decimal Value)> observations)
    {
        ArgumentNullException.ThrowIfNull(observations);
        var array = observations.ToArray();
        AppendBatch(array.AsSpan());
    }

    /// <summary>
    /// Flushes any pending revisions to the file.
    /// </summary>
    public void Flush()
    {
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

        if (_revisions.Count > 0)
        {
            WriteRevisionsSection();
        }

        FlushAccordingToPolicy(force: true);
        _writer?.Dispose();
        _stream?.Dispose();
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

    private unsafe void WriteFooter()
    {
        fixed (byte* ptr = _footerBuffer)
        {
            *(long*)ptr = _currentObservationCount;
            *(long*)(ptr + 8) = DateTime.UtcNow.Ticks;
            *(ulong*)(ptr + 16) = _runningChecksum.GetCurrentHashAsUInt64();
            *(uint*)(ptr + 24) = 0;
            *(uint*)(ptr + 28) = AtbtConstants.MagicReversed;
        }

        _stream.Position = _header.FooterOffset;
        _stream.Write(_footerBuffer, 0, AtbtConstants.FooterSize);
    }

    private void InitializeNewFile(int capacity)
    {
        _currentCapacity = capacity;
        var metadataOffset = AtbtConstants.HeaderSize;
        var metadataLength = 0;
        var indexOffset = metadataOffset + metadataLength;
        var valuesOffset = indexOffset + 4 + (capacity * AtbtConstants.IndexEntrySize);
        var footerOffset = valuesOffset + (capacity * AtbtConstants.ValueEntrySize);

        _header = new AtbtHeader(
            flags: AtbtFeatures.HasIndex | AtbtFeatures.IsSorted | AtbtFeatures.IsAppendOnly,
            metadataOffset: metadataOffset,
            indexOffset: indexOffset,
            valuesOffset: valuesOffset,
            footerOffset: footerOffset,
            metadataLength: metadataLength);

        var headerBytes = new byte[AtbtConstants.HeaderSize];
        MemoryMarshal.Write(headerBytes, in _header);

        _stream.Write(headerBytes, 0, AtbtConstants.HeaderSize);

        _stream.Position = indexOffset;
        _writer.Write(0);

        _stream.SetLength(footerOffset + AtbtConstants.FooterSize);

        WriteFooter();

        FlushAccordingToPolicy(force: true);
        _currentObservationCount = 0;
    }

    private void LoadExistingHeader()
    {
        var headerBuffer = new byte[AtbtConstants.HeaderSize];
        var bytesRead = _stream.Read(headerBuffer, 0, AtbtConstants.HeaderSize);

        if (bytesRead < AtbtConstants.HeaderSize)
        {
            throw new InvalidDataException("ATBT file header is incomplete.");
        }

        _header = MemoryMarshal.Read<AtbtHeader>(headerBuffer);

        if (!_header.IsValid())
        {
            throw new InvalidDataException("Invalid ATBT file format.");
        }

        _stream.Position = _header.FooterOffset;
        var footerBuffer = new byte[AtbtConstants.FooterSize];
        bytesRead = _stream.Read(footerBuffer, 0, AtbtConstants.FooterSize);

        if (bytesRead < AtbtConstants.FooterSize)
        {
            throw new InvalidDataException("ATBT file footer is incomplete.");
        }

        var footer = MemoryMarshal.Read<AtbtFooter>(footerBuffer);
        _currentObservationCount = footer.ObservationCount;

        // Calculate current capacity from file layout
        var valuesSize = _header.FooterOffset - _header.ValuesOffset;
        _currentCapacity = (int)(valuesSize / AtbtConstants.ValueEntrySize);
    }

    private void EnsureCapacity(int additionalCount)
    {
        var requiredCapacity = _currentObservationCount + additionalCount;
        if (requiredCapacity <= _currentCapacity)
        {
            return;
        }

        // Calculate new capacity (at least double, or enough for required)
        var newCapacity = Math.Max(_currentCapacity * GrowthFactor, (int)requiredCapacity);
        GrowFile(newCapacity);
    }

#pragma warning disable MA0051 // Method is too long
    private void GrowFile(int newCapacity)
    {
#pragma warning restore MA0051
        // Read existing data
        var existingCount = (int)_currentObservationCount;
        var existingValues = new (DateTime Date, decimal Value)[existingCount];

        if (existingCount > 0)
        {
            var valueBytes = new byte[existingCount * AtbtConstants.ValueEntrySize];
            _stream.Position = _header.ValuesOffset;
            _ = _stream.Read(valueBytes, 0, valueBytes.Length);

            unsafe
            {
                fixed (byte* ptr = valueBytes)
                {
                    var p = ptr;
                    for (var i = 0; i < existingCount; i++)
                    {
                        var ticks = *(long*)p;
                        var value = *(decimal*)(p + 8);
                        existingValues[i] = (new DateTime(ticks, DateTimeKind.Utc), value);
                        p += AtbtConstants.ValueEntrySize;
                    }
                }
            }
        }

        // Reset checksum for rewriting
        _runningChecksum.Reset();

        // Calculate new layout
        _currentCapacity = newCapacity;
        var metadataOffset = AtbtConstants.HeaderSize;
        var metadataLength = 0;
        var indexOffset = metadataOffset + metadataLength;
        var valuesOffset = indexOffset + 4 + (newCapacity * AtbtConstants.IndexEntrySize);
        var footerOffset = valuesOffset + (newCapacity * AtbtConstants.ValueEntrySize);

        _header = new AtbtHeader(
            flags: AtbtFeatures.HasIndex | AtbtFeatures.IsSorted | AtbtFeatures.IsAppendOnly,
            metadataOffset: metadataOffset,
            indexOffset: indexOffset,
            valuesOffset: valuesOffset,
            footerOffset: footerOffset,
            metadataLength: metadataLength);

        // Extend file
        _stream.SetLength(footerOffset + AtbtConstants.FooterSize);

        // Write new header
        var headerBytes = new byte[AtbtConstants.HeaderSize];
        MemoryMarshal.Write(headerBytes, in _header);
        _stream.Position = 0;
        _stream.Write(headerBytes, 0, AtbtConstants.HeaderSize);

        // Write observation count
        _stream.Position = indexOffset;
        _writer.Write(existingCount);

        // Rewrite values and index entries
        _currentObservationCount = 0;
        if (existingCount > 0)
        {
            AppendBatchInternal(existingValues.AsSpan());
        }

        FlushAccordingToPolicy(force: true);
    }

#pragma warning disable MA0051 // Method is too long
    private void AppendBatchInternal(ReadOnlySpan<(DateTime Date, decimal Value)> observations)
    {
#pragma warning restore MA0051
        if (observations.IsEmpty)
        {
            return;
        }

        var startValueOffset = _header.ValuesOffset + (_currentObservationCount * AtbtConstants.ValueEntrySize);
        var startIndexOffset = _header.IndexOffset + 4 + (_currentObservationCount * AtbtConstants.IndexEntrySize);

        var totalValueBytes = observations.Length * AtbtConstants.ValueEntrySize;
        var totalIndexBytes = observations.Length * AtbtConstants.IndexEntrySize;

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
                            *(int*)(ip + 8) = (int)((_currentObservationCount + i) * AtbtConstants.ValueEntrySize);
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
            _writer.Write((int)_currentObservationCount);

            WriteFooter();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(valueBuffer);
            ArrayPool<byte>.Shared.Return(indexBuffer);
        }
    }

#pragma warning disable MA0051 // Method is too long
    private void WriteRevisionsSection()
    {
#pragma warning restore MA0051
        if (_revisions.Count == 0)
        {
            return;
        }

        // Calculate revisions section size:
        // - RevisionGroupCount (4 bytes)
        // - For each group: DateTicks (8 bytes) + RevisionCount (2 bytes) + RevisionEntry[] (43 bytes each)
        var revisionsSectionSize = 4; // group count
        foreach (var kvp in _revisions)
        {
            revisionsSectionSize += 8 + 2 + (kvp.Value.Count * AtbtConstants.RevisionEntrySize);
        }

        // Calculate new file layout with revisions section between Values and Footer
        var revisionsOffset = (int)(_header.ValuesOffset + (_currentCapacity * AtbtConstants.ValueEntrySize));
        var newFooterOffset = revisionsOffset + revisionsSectionSize;

        // Extend file to accommodate revisions section
        _stream.SetLength(newFooterOffset + AtbtConstants.FooterSize);

        // Write revisions section
        _stream.Position = revisionsOffset;
        _writer.Write(_revisions.Count); // number of revision groups

        foreach (var kvp in _revisions.OrderBy(x => x.Key))
        {
            _writer.Write(kvp.Key); // DateTicks
            _writer.Write((ushort)kvp.Value.Count); // RevisionCount

            foreach (var revision in kvp.Value)
            {
                var revisionBytes = new byte[AtbtConstants.RevisionEntrySize];
                MemoryMarshal.Write(revisionBytes, in revision);
                _stream.Write(revisionBytes, 0, AtbtConstants.RevisionEntrySize);
            }
        }

        // Update header with revisions offset and new footer offset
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
            revisionsOffset: revisionsOffset);

        // Write updated header
        var headerBytes = new byte[AtbtConstants.HeaderSize];
        MemoryMarshal.Write(headerBytes, in _header);
        _stream.Position = 0;
        _stream.Write(headerBytes, 0, AtbtConstants.HeaderSize);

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
