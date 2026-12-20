using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace AdaskoTheBeAsT.TimeSeries.Serialization.PerformanceTests;

public enum BenchmarkDurability
{
    Buffered,
    Fsync,
    WriteThrough,
}

public abstract class BenchmarkFixture : IDisposable
{
    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
    }
}

internal static class BenchmarkData
{
    internal static readonly DateTime Epoch = new(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    internal static (DateTime Date, decimal Value)[] Observations(int count, int start = 0) =>
        Enumerable.Range(start, count).Select(i => (Epoch.AddSeconds(i), (decimal)i)).ToArray();

    internal static DurabilityOptions Durability(BenchmarkDurability mode) => new()
    {
        FlushPolicy = mode == BenchmarkDurability.Buffered ? FlushPolicy.None : FlushPolicy.EveryWrite,
        EnableFsync = mode != BenchmarkDurability.Buffered,
        UseWriteThrough = mode == BenchmarkDurability.WriteThrough,
    };

    internal static WalIntegrityOptions Integrity(bool hmac) => new()
    {
        EnableChecksums = true,
        // Synthetic benchmark-only key, never a credential.
        BlockProtector = hmac ? new HmacSha256BlockProtector(new byte[32]) : NoOpBlockProtector.Instance,
    };

    internal static TimeSeriesOptions StoreOptions(
        BenchmarkDurability mode = BenchmarkDurability.Buffered, bool hmac = false) => new()
    {
        EnableBackgroundCompaction = false,
        CompactOnClose = false,
        MemTableMaxEntries = int.MaxValue,
        MemTableFlushThresholdBytes = long.MaxValue,
        WalMaxSizeBytes = long.MaxValue,
        WalDurabilityOptions = Durability(mode),
        WalIntegrityOptions = Integrity(hmac),
    };

    internal static WalOptions WalOptions(
        BenchmarkDurability mode = BenchmarkDurability.Buffered, bool hmac = false) => new()
    {
        Durability = Durability(mode),
        Integrity = Integrity(hmac),
    };

    internal static void WriteFile(string path, (DateTime Date, decimal Value)[] data)
    {
        using var writer = new TimeSeriesWriter(path, createNew: true,
            initialCapacity: Math.Max(data.Length, 1),
            durabilityOptions: Durability(BenchmarkDurability.Buffered));
        writer.AppendBatch(data.AsSpan());
    }

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "Source ownership transfers to the reader on success; the catch disposes on failure.")]
    internal static TimeSeriesReader Reader(string path)
    {
        var source = new MemoryMappedByteSource(path);
        try
        {
            return new TimeSeriesReader(source, ownsSource: true);
        }
        catch
        {
            source.Dispose();
            throw;
        }
    }

    internal static int[] LookupIndices(int count, int operations = 1000)
    {
#pragma warning disable S2245 // Deterministic PRNG seed for reproducible non-cryptographic benchmark lookup indices.
        var random = new Random(1729);
#pragma warning restore S2245
        return Enumerable.Range(0, operations).Select(_ => random.Next(count)).ToArray();
    }

    internal static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    internal static (DateTime Date, decimal Value)[] NbpData()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !Directory.Exists(Path.Combine(root.FullName, "Content")))
        {
            root = root.Parent;
        }

        var content = root == null ? throw new DirectoryNotFoundException("Local Content fixtures are required.")
            : Path.Combine(root.FullName, "Content");
        var files = Directory.GetFiles(content, "nbp_usd_pln_*_q*.json").OrderBy(p => p, StringComparer.Ordinal).ToArray();
        Require(files.Length > 0, "No quarterly NBP JSON fixtures found.");
        var values = new SortedDictionary<DateTime, decimal>();
        foreach (var file in files)
        {
            using var json = JsonDocument.Parse(File.ReadAllText(file));
            Require(json.RootElement.GetProperty("code").GetString() == "USD", "Unexpected fixture currency.");
            foreach (var rate in json.RootElement.GetProperty("rates").EnumerateArray())
            {
                var effectiveDate = rate.GetProperty("effectiveDate").GetString()
                    ?? throw new InvalidDataException("Missing effectiveDate.");
                var date = DateTime.ParseExact(effectiveDate,
                    "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
                var value = rate.GetProperty("mid").GetDecimal();
                Require(!values.TryGetValue(date, out var previous) || previous == value, "Conflicting fixture dates.");
                values[date] = value;
            }
        }

        Require(values.Count > 0, "Fixtures contain no observations.");
        return values.Select(kv => (kv.Key, kv.Value)).ToArray();
    }
}

internal sealed class BenchmarkDirectory : IDisposable
{
    private bool _disposed;
    internal BenchmarkDirectory()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "AtbtBaseline", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    internal string Path { get; }

    internal string File(string name) => System.IO.Path.Combine(Path, name);

    public void Dispose()
    {
        if (!_disposed)
        {
            // Only this invocation's freshly created, isolated benchmark directory.
            Directory.Delete(Path, recursive: true);
            _disposed = true;
        }
    }
}
