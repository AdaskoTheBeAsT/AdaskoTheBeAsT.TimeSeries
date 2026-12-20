using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using BenchmarkDotNet.Attributes;

namespace AdaskoTheBeAsT.TimeSeries.Serialization.PerformanceTests;

[MemoryDiagnoser]
[BenchmarkCategory("Baseline")]
public class ConcurrentMemTableBenchmarks : BenchmarkFixture
{
#pragma warning disable CS8618 // Initialized in [GlobalSetup]
    private IBenchmarkMemTable _table;
    private PersistentWorkers _workers;
#pragma warning restore CS8618
    private decimal[] _results = [];
    private long[] _allocated = [];
    private readonly List<long> _workerAllocations = new();

    [Params(false, true)]
    public bool Immutable { get; set; }

    [Params(1, 4, 8)]
    public int WorkerCount { get; set; }

    [Params(50, 90)]
    public int ReadPercent { get; set; }

    [Params(false, true)]
    public bool HotKeys { get; set; }

    // Independent worker counters complement MemoryDiagnoser's aggregate allocation metric.
    public long WorkerAllocatedBytes { get; private set; }

    [GlobalSetup]
    public void Setup()
    {
        _results = new decimal[WorkerCount];
        _allocated = new long[WorkerCount];
        _workers = new PersistentWorkers(WorkerCount, RunWorker);
    }

    [IterationSetup]
    public void Reset()
    {
        _table?.Dispose();
        _table = Immutable ? new ImmutableBenchmarkTable() : new LockedBenchmarkTable();
        for (var i = 0; i < 10000; i++)
        {
            _table.AddValue(i, BenchmarkData.Epoch.AddSeconds(i), i, i + 1);
        }
    }

    [Benchmark]
    public decimal Mixed1000OperationsPerWorker()
    {
        _workers.Run();
        decimal sum = 0;
        long allocated = 0;
        for (var i = 0; i < WorkerCount; i++)
        {
            sum += _results[i];
            allocated += _allocated[i];
        }

        WorkerAllocatedBytes = allocated;
        return sum;
    }

    [IterationCleanup]
    public void Validate()
    {
        BenchmarkData.Require(_table.EntryCount == 10000, "Concurrent overwrite workload changed size.");
        BenchmarkData.Require(_table.TryGetLatestValue(9999, out var value) && value == 9999,
            "Untouched concurrent value changed.");
        _workerAllocations.Add(WorkerAllocatedBytes);
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        try
        {
            var diagnostics = Environment.GetEnvironmentVariable("ATBT_BASELINE_DIAGNOSTICS");
            if (!string.IsNullOrEmpty(diagnostics))
            {
                BenchmarkData.Require(Path.IsPathFullyQualified(diagnostics), "Diagnostics path must be absolute.");
                Directory.CreateDirectory(diagnostics);
                var name = $"workers-immutable-{Immutable}-count-{WorkerCount}-reads-{ReadPercent}-hot-{HotKeys}-{Environment.ProcessId}.json";
                File.WriteAllText(Path.Combine(diagnostics, name), JsonSerializer.Serialize(new
                {
                    Immutable,
                    WorkerCount,
                    ReadPercent,
                    HotKeys,
                    OperationsPerInvocation = WorkerCount * 1000,
                    Note = "Worker-thread allocations per invocation, including warmup and diagnostic invocations. Separate from BDN aggregate Allocated.",
                    WorkerAllocatedBytes = _workerAllocations,
                }));
            }
        }
        finally
        {
            Dispose();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _workers?.Dispose();
            _table?.Dispose();
        }

        base.Dispose(disposing);
    }

    private void RunWorker(int worker)
    {
        var before = GC.GetAllocatedBytesForCurrentThread();
        decimal sum = 0;
        for (var i = 0; i < 1000; i++)
        {
            var index = HotKeys ? i % 16 : worker * 1000 + i;
            if (i % 100 < ReadPercent)
            {
                _table.TryGetLatestValue(index, out var value);
                sum += value;
            }
            else
            {
                // Repeated hot-key writes must change values too, not become no-ops.
                _table.AddValue(index, BenchmarkData.Epoch.AddSeconds(index), worker * 1000 + i + 0.5m,
                    10001 + worker * 1000 + i);
            }
        }

        _results[worker] = sum;
        _allocated[worker] = GC.GetAllocatedBytesForCurrentThread() - before;
    }
}

internal sealed class PersistentWorkers : IDisposable
{
    private readonly Barrier _start;
    private readonly Barrier _finish;
    private readonly Thread[] _threads;
    private readonly Action<int> _operation;
    private int _stop;
    private Exception? _error;
    private bool _disposed;

    internal PersistentWorkers(int count, Action<int> operation)
    {
        _start = new Barrier(count + 1);
        _finish = new Barrier(count + 1);
        _operation = operation;
        _threads = new Thread[count];
        for (var i = 0; i < count; i++)
        {
            var worker = i;
            _threads[i] = new Thread(() => Work(worker)) { IsBackground = true };
            _threads[i].Start();
        }
    }

    internal void Run()
    {
        _start.SignalAndWait();
        _finish.SignalAndWait();
        if (_error != null)
        {
            throw new InvalidOperationException("Concurrent benchmark worker failed.", _error);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        Volatile.Write(ref _stop, 1);
        _start.SignalAndWait();
        foreach (var thread in _threads)
        {
            thread.Join();
        }

        _start.Dispose();
        _finish.Dispose();
        _disposed = true;
    }

    private void Work(int worker)
    {
        while (true)
        {
            _start.SignalAndWait();
            if (Volatile.Read(ref _stop) != 0)
            {
                return;
            }

            try
            {
                _operation(worker);
            }
            catch (Exception exception)
            {
                Interlocked.Exchange(ref _error, exception);
            }
            finally
            {
                _finish.SignalAndWait();
            }
        }
    }
}
