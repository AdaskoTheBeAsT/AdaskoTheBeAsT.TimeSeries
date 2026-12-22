using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;

namespace AdaskoTheBeAsT.TimeSeries.Serialization.PerformanceTests;

// This harness kills only its own worker in an owned temporary directory.
internal static class CrashValidation
{
    private const string AcknowledgedStage = "Acknowledged";

    internal static void Run()
    {
        var count = 0;
        foreach (var hmac in new[] { false, true })
        {
            foreach (var stage in Enum.GetNames<WalWriteStage>().Append(AcknowledgedStage))
            {
                Validate(stage, hmac, persisted: false);
                count++;
            }

            foreach (var persisted in new[] { false, true })
            {
                foreach (var stage in Enum.GetNames<CompactionStage>())
                {
                    Validate(stage, hmac, persisted);
                    count++;
                }
            }
        }

        Console.WriteLine($"Validated {count} real process-termination cases.");
    }

    internal static void RunWorker(string[] args)
    {
        BenchmarkData.Require(args.Length == 5, "Invalid worker arguments.");
        var directory = System.IO.Path.GetFullPath(args[0]);
        var parent = System.IO.Path.GetFullPath(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "AtbtBaseline")) +
            System.IO.Path.DirectorySeparatorChar;
        BenchmarkData.Require(directory.StartsWith(parent, StringComparison.OrdinalIgnoreCase) &&
            Guid.TryParseExact(System.IO.Path.GetFileName(directory), "N", out _) &&
            File.ReadAllText(System.IO.Path.Combine(directory, "crash-owner")) == args[1], "Worker directory is not owned.");
        var stage = args[2];
        var hmac = bool.Parse(args[3]);
        var persisted = bool.Parse(args[4]);
        using var store = new TimeSeriesStore(System.IO.Path.Combine(directory, "store"),
            BenchmarkData.StoreOptions(BenchmarkDurability.WriteThrough, hmac));
        store.Append(BenchmarkData.Epoch, 100m);
        Console.WriteLine("ACK 1");
        Console.Out.Flush();

        if (Enum.TryParse<WalWriteStage>(stage, out var writeStage) || stage == AcknowledgedStage)
        {
            store.WalWriteObserver = observed =>
            {
                if (observed == writeStage && stage != AcknowledgedStage)
                {
                    StopAtBoundary();
                }
            };
            var sequence = store.Append(BenchmarkData.Epoch.AddSeconds(1), 200m);
            Console.WriteLine($"ACK {sequence.ToString(CultureInfo.InvariantCulture)}");
            Console.Out.Flush();
            StopAtBoundary();
            return;
        }

        store.Append(BenchmarkData.Epoch.AddSeconds(1), 200m);
        var revision = new RevisionEntry(BenchmarkData.Epoch.AddSeconds(1), BenchmarkData.Epoch.AddDays(1),
            null, RevisionKinds.None, 210m);
        store.AddRevision(1, in revision);
        if (persisted)
        {
            store.Flush();
        }

        store.Append(BenchmarkData.Epoch.AddSeconds(2), 300m);
        store.Delete(0);
        Console.WriteLine($"ACK {store.CurrentSequenceNumber.ToString(CultureInfo.InvariantCulture)}");
        Console.Out.Flush();
        var compactionStage = Enum.Parse<CompactionStage>(stage);
        store.CompactionObserver = observed =>
        {
            if (observed == compactionStage)
            {
                StopAtBoundary();
            }
        };
        store.Flush();
        throw new InvalidOperationException("Worker did not reach the selected boundary.");
    }

    private static void StopAtBoundary()
    {
        Console.WriteLine("READY");
        Console.Out.Flush();
        Thread.Sleep(Timeout.Infinite);
    }

    private static void Validate(string stage, bool hmac, bool persisted)
    {
        using var directory = new BenchmarkDirectory();
        var owner = Guid.NewGuid().ToString("N");
        File.WriteAllText(directory.File("crash-owner"), owner);
        var start = CreateWorkerStartInfo(directory.Path, owner, stage, hmac, persisted);
        var acknowledged = RunCrashWorkerUntilBoundary(start);

        BenchmarkData.Require(acknowledged > 0, "No durable acknowledgment was observed.");
        var options = BenchmarkData.StoreOptions(BenchmarkDurability.WriteThrough, hmac);
        var storePath = directory.File("store");
        VerifyRecoveredStore(storePath, stage, acknowledged, options);

        using var reopened = new TimeSeriesStore(storePath, options);
        BenchmarkData.Require(reopened.CurrentSequenceNumber >= acknowledged, "A second recovery lost its cutoff.");
        Console.WriteLine($"PASS crash {stage}, HMAC={hmac}, persisted={persisted}");
    }

    private static ProcessStartInfo CreateWorkerStartInfo(
        string directoryPath,
        string owner,
        string stage,
        bool hmac,
        bool persisted)
    {
        var processPath = Environment.ProcessPath
            ?? throw new InvalidOperationException("Current process path is unavailable.");
        var start = new ProcessStartInfo(processPath)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        if (string.Equals(Path.GetFileNameWithoutExtension(processPath), "dotnet", StringComparison.OrdinalIgnoreCase))
        {
            start.ArgumentList.Add(typeof(Program).Assembly.Location);
        }

        string[] arguments =
        [
            "--crash-worker",
            directoryPath,
            owner,
            stage,
            hmac.ToString(CultureInfo.InvariantCulture),
            persisted.ToString(CultureInfo.InvariantCulture),
        ];
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        return start;
    }

    private static long RunCrashWorkerUntilBoundary(ProcessStartInfo start)
    {
        using var child = Process.Start(start) ?? throw new InvalidOperationException("Crash worker did not start.");
        long acknowledged = 0;
        try
        {
            while (true)
            {
                var line = child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult()
                    ?? throw new InvalidOperationException("Crash worker exited before its boundary.");

                if (line == "READY")
                {
                    break;
                }

                if (line.StartsWith("ACK ", StringComparison.Ordinal))
                {
                    acknowledged = long.Parse(line.AsSpan(4), CultureInfo.InvariantCulture);
                }
            }
        }
        finally
        {
            if (!child.HasExited)
            {
                child.Kill(entireProcessTree: true);
            }

            BenchmarkData.Require(child.WaitForExit(30000), "Crash worker did not terminate.");
        }

        return acknowledged;
    }

    private static void VerifyRecoveredStore(
        string storePath,
        string stage,
        long acknowledged,
        TimeSeriesOptions options)
    {
        using var recovered = new TimeSeriesStore(storePath, options);
        BenchmarkData.Require(recovered.CurrentSequenceNumber >= acknowledged, "Acknowledged sequence was lost.");
        recovered.Flush();
        var values = recovered.GetAll().Select(row => row.Value).ToArray();
        if (Enum.TryParse<CompactionStage>(stage, out _))
        {
            BenchmarkData.Require(values.SequenceEqual([200m, 300m]), "Crash recovery duplicated or misdirected rows.");
            BenchmarkData.Require(recovered.GetRevisions(0).Single().Value == 210m, "Acknowledged history was lost.");
        }
        else
        {
            BenchmarkData.Require(values.Length is 1 or 2 && values[0] == 100m &&
                (values.Length == 1 || values[1] == 200m), "Acknowledged value or record ordering was lost.");
            BenchmarkData.Require(stage != AcknowledgedStage || values.Length == 2, "Second acknowledged value was lost.");
        }
    }
}
