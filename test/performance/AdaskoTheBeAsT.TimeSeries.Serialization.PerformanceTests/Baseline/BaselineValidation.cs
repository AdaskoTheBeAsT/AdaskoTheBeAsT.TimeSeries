using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using BenchmarkDotNet.Attributes;

namespace AdaskoTheBeAsT.TimeSeries.Serialization.PerformanceTests;

/// <summary>Exercises lifecycle and state checks without relying on benchmark timing.</summary>
internal static class BaselineValidation
{
    internal static void Run()
    {
        var count = 0;
        foreach (var type in new[]
        {
            typeof(MemTableBenchmarks), typeof(LockFreeMemTableBenchmarks),
            typeof(TimeSeriesStoreBenchmarks), typeof(TimeSeriesStoreQueryBenchmarks),
            typeof(WalBenchmarks), typeof(WalRecoveryBenchmarks), typeof(WalTruncationBenchmarks),
            typeof(CompactionBenchmarks), typeof(CompactedStoreRecoveryBenchmarks), typeof(RevisionBenchmarks), typeof(StoreRevisionBenchmarks),
            typeof(RealDataBenchmarks), typeof(WriterGrowthBenchmarks), typeof(ConcurrentMemTableBenchmarks),
        })
        {
            foreach (var benchmark in type.GetMethods().Where(m => m.GetCustomAttribute<BenchmarkAttribute>() != null))
            {
                var instance = Activator.CreateInstance(type)!;
                foreach (var property in type.GetProperties())
                {
                    var parameters = property.GetCustomAttribute<ParamsAttribute>();
                    if (parameters != null)
                    {
                        property.SetValue(instance, parameters.Values[0]);
                    }
                }

                // A multi-worker immutable case also verifies the persistent-worker lifecycle.
                if (instance is ConcurrentMemTableBenchmarks concurrent)
                {
                    concurrent.WorkerCount = 4;
                    concurrent.Immutable = true;
                }

                RunLifecycle<GlobalSetupAttribute>(instance, benchmark.Name);
                try
                {
                    for (var iteration = 0; iteration < 2; iteration++)
                    {
                        RunLifecycle<IterationSetupAttribute>(instance, benchmark.Name);
                        try
                        {
                            var result = benchmark.Invoke(instance, null);
                            CheckResult(instance, benchmark.Name, result);
                        }
                        finally
                        {
                            RunLifecycle<IterationCleanupAttribute>(instance, benchmark.Name);
                        }
                    }
                }
                finally
                {
                    RunLifecycle<GlobalCleanupAttribute>(instance, benchmark.Name);
                }

                Console.WriteLine($"PASS {type.Name}.{benchmark.Name} (two independent iterations)");
                count++;
            }
        }

        var data = BenchmarkData.NbpData();
        Console.WriteLine($"Validated {count} benchmark lifecycles; NBP rows={data.Length}, dates={data[0].Date:yyyy-MM-dd}..{data[^1].Date:yyyy-MM-dd}.");
        ReportCorrectnessBlockers();
        ValidateInterruptedPublication();
    }

    private static void RunLifecycle<T>(object instance, string target) where T : Attribute
    {
        foreach (var method in instance.GetType().GetMethods())
        {
            var attribute = method.GetCustomAttribute<T>();
            if (attribute == null)
            {
                continue;
            }

            var attributeType = attribute.GetType();
            var multiple = attributeType.GetProperty("Targets")?.GetValue(attribute) as string[];
            if (multiple == null || multiple.Length == 0 || multiple.Contains(target))
            {
                method.Invoke(instance, null);
            }
        }
    }

    private static void CheckResult(object instance, string method, object? result)
    {
        var count = instance switch
        {
            MemTableBenchmarkBase table => table.ObservationCount,
            TimeSeriesStoreQueryBenchmarks query => query.ObservationCount,
            _ => 0,
        };
        if (method == nameof(MemTableBenchmarkBase.RandomReads1000)
            || method == nameof(TimeSeriesStoreQueryBenchmarks.MemoryReads1000)
            || method == nameof(TimeSeriesStoreQueryBenchmarks.FileReads1000)
            || method == nameof(TimeSeriesStoreQueryBenchmarks.RetainedReaderReads1000))
        {
            var expected = BenchmarkData.LookupIndices(count).Sum(i => (decimal)i);
            BenchmarkData.Require(result is decimal actual && actual == expected, "Read checksum mismatch.");
        }

        if (result is IReadOnlyList<RevisionEntry> revisions)
        {
            for (var i = 1; i < revisions.Count; i++)
            {
                // File revision order follows serialization order; these fixtures are descending too.
                BenchmarkData.Require(revisions[i - 1].RevisionDateTicks >= revisions[i].RevisionDateTicks,
                    "Revision ordering mismatch.");
            }
        }
    }

    private static void ReportCorrectnessBlockers()
    {
        using var directory = new BenchmarkDirectory();
        using var store = new TimeSeriesStore(directory.File("delete-only"), BenchmarkData.StoreOptions());
        store.Append(BenchmarkData.Epoch, 1m);
        store.Flush();
        store.Delete(0);
        store.Flush();
        BenchmarkData.Require(!store.TryGetValue(0, out _), "Delete-only compaction lost the tombstone.");
        Console.WriteLine("PASS delete-only compaction persistence.");

        using var revisionStore = new TimeSeriesStore(directory.File("revision"), BenchmarkData.StoreOptions());
        revisionStore.Append(BenchmarkData.Epoch, 1m);
        var revision = new RevisionEntry(BenchmarkData.Epoch, BenchmarkData.Epoch.AddSeconds(1),
            null, RevisionKinds.None, 2m);
        revisionStore.AddRevision(0, in revision);
        revisionStore.Flush();
        var history = revisionStore.GetRevisions(0);
        BenchmarkData.Require(history.Count == 1 && history[0].Equals(revision),
            "Compaction lost or changed exposed revision history.");
        Console.WriteLine("PASS compacted revision history.");
    }

    private static void ValidateInterruptedPublication()
    {
        using var directory = new BenchmarkDirectory();
        var path = directory.File("interrupted");
        using (var store = new TimeSeriesStore(path, BenchmarkData.StoreOptions()))
        {
            store.Append(BenchmarkData.Epoch, 100m);
            store.Append(BenchmarkData.Epoch.AddSeconds(1), 200m);
            store.Flush();
            store.Delete(0);
            store.Append(BenchmarkData.Epoch.AddSeconds(2), 300m);
        }

        var previousWal = File.ReadAllBytes(path + ".wal");
        using (var store = new TimeSeriesStore(path, BenchmarkData.StoreOptions()))
        {
            store.Flush();
        }

        // Recreate publication-before-cleanup using only this owned fixture.
        File.WriteAllBytes(path + ".wal", previousWal);
        using var recovered = new TimeSeriesStore(path, BenchmarkData.StoreOptions());
        BenchmarkData.Require(recovered.TryGetValue(0, out var first) && first == 200m
            && recovered.TryGetValue(1, out var second) && second == 300m
            && !recovered.TryGetValue(2, out _), "Interrupted publication replay changed positional rows.");
        Console.WriteLine("PASS interrupted publication with pre-cleanup WAL.");
    }
}
