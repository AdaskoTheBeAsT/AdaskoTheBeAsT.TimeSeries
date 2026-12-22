using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Xunit;

namespace AdaskoTheBeAsT.TimeSeries.Serialization.UnitTests.Wal;

#pragma warning disable SCS0018, SEC0116 // Tests own every path in their isolated temporary directory.
#pragma warning disable IDISP013 // Captured stores and signals stay alive until the worker tasks are joined.
public sealed class CompactionCoordinationTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), nameof(CompactionCoordinationTests), Guid.NewGuid().ToString("N"));

    public CompactionCoordinationTests()
    {
        Directory.CreateDirectory(_directory);
    }

    [Fact]
    public async Task QueriesAndAppend_ShouldWaitForPublicationAndUseNewPositionsAsync()
    {
        var date = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        using var store = CreateStore();
        store.Append(date, 100m);
        store.Append(date.AddDays(1), 200m);
        store.Flush();
        store.Delete(0);
        store.Append(date.AddDays(2), 300m);
        using var resume = new ManualResetEventSlim();
        var prepared = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var token = TestContext.Current.CancellationToken;
        store.CompactionObserver = PauseAtPreparation(prepared, resume, token);
        var compaction = Task.Run(store.Flush, token);
        Task[] workers = [];
        try
        {
            await prepared.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            var operations = CreatePublicationOperations(store, date);
            using var started = new CountdownEvent(operations.Length);
            workers =
            [
                .. operations.Select(operation => Task.Run(
                    () =>
                    {
                        started.Signal();
                        ArgumentNullException.ThrowIfNull(operation);
                        operation();
                    },
                    token)),
            ];
            started.Wait(TimeSpan.FromSeconds(10), token).Should().BeTrue();
            await AssertWorkersBlockedAsync(workers, token);

            resume.Set();
            await compaction.WaitAsync(TimeSpan.FromSeconds(10), token);
            await Task.WhenAll(workers).WaitAsync(TimeSpan.FromSeconds(10), token);
            store.CompactionObserver = null;
            store.Flush();
            store.GetAll().Select(row => row.Value).Should().Equal(200m, 300m, 400m);
        }
        finally
        {
            resume.Set();
#pragma warning disable xUnit1051 // Always join admitted workers during cleanup, even if the test was canceled.
            await compaction.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
            await Task.WhenAll(workers).WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
#pragma warning restore xUnit1051
        }
    }

    [Fact]
    public async Task ConcurrentBatches_ShouldReserveDistinctIndicesAsync()
    {
        using var store = CreateStore();
        var date = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var token = TestContext.Current.CancellationToken;
        var batches = Enumerable.Range(0, 4).Select(worker => Task.Run(
            () =>
            {
                var observations = Enumerable.Range(0, 50)
                    .Select(index => (date.AddSeconds((worker * 50) + index), (decimal)((worker * 50) + index)))
                    .ToArray();
                store.AppendBatch(observations);
            },
            token)).ToArray();
        await Task.WhenAll(batches).WaitAsync(TimeSpan.FromSeconds(10), token);
        store.Flush();
        store.GetAll().Select(row => row.Value).Order().Should().Equal(Enumerable.Range(0, 200).Select(value => (decimal)value));
    }

    [Fact]
    public async Task Dispose_ShouldDrainAdmittedCompactionBeforeReleasingResourcesAsync()
    {
        using var store = CreateStore();
        store.Append(DateTime.UtcNow, 100m);
        using var resume = new ManualResetEventSlim();
        var prepared = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var token = TestContext.Current.CancellationToken;
        store.CompactionObserver = PauseAtPreparation(prepared, resume, token);
        var compaction = Task.Run(store.Flush, token);
        var disposal = Task.CompletedTask;
        try
        {
            await prepared.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            disposal = Task.Run(store.Dispose, token);
            var waitForDisposal = () => disposal.WaitAsync(TimeSpan.FromMilliseconds(100), token);
            await waitForDisposal.Should().ThrowAsync<TimeoutException>();
            resume.Set();
            await compaction.WaitAsync(TimeSpan.FromSeconds(10), token);
            await disposal.WaitAsync(TimeSpan.FromSeconds(10), token);
            var appendAfterDispose = () => store.Append(DateTime.UtcNow, 200m);
            appendAfterDispose.Should().Throw<ObjectDisposedException>();
            var getRangeAfterDispose = () => store.GetRange(DateTime.MinValue, DateTime.MaxValue);
            getRangeAfterDispose.Should().Throw<ObjectDisposedException>();
        }
        finally
        {
            resume.Set();
#pragma warning disable xUnit1051 // Shutdown cleanup must join workers even if the test was canceled.
            await compaction.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
            await disposal.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
#pragma warning restore xUnit1051
        }
    }

    public void Dispose()
    {
        Directory.Delete(_directory, recursive: true);
    }

    private static Action[] CreatePublicationOperations(TimeSeriesStore store, DateTime date)
    {
        return
        [
            () => store.ObservationCount.Should().BeInRange(2, 3),
            () =>
            {
                var first = store.GetFirst();
                first.Should().NotBeNull();
                first.Value.Value.Should().Be(200m);
            },
            () =>
            {
                var latest = store.GetLatest();
                latest.Should().NotBeNull();
                latest.Value.Value.Should().BeOneOf(300m, 400m);
            },
            () => store.GetRange(date, date.AddDays(3))[0].Value.Should().Be(200m),
            () => store.GetAll()[0].Value.Should().Be(200m),
            () =>
            {
                store.TryGetValue(0, out var value).Should().BeTrue();
                value.Should().Be(200m);
            },
            () => store.Append(date.AddDays(3), 400m),
        ];
    }

    private static async Task AssertWorkersBlockedAsync(Task[] workers, CancellationToken token)
    {
        foreach (var worker in workers)
        {
            var waitForWorker = () => worker.WaitAsync(TimeSpan.FromMilliseconds(30), token);
            await waitForWorker.Should().ThrowAsync<TimeoutException>();
        }
    }

    private static Action<CompactionStage> PauseAtPreparation(TaskCompletionSource prepared, ManualResetEventSlim resume, CancellationToken token)
    {
        return stage =>
        {
            if (stage == CompactionStage.Prepared)
            {
                prepared.SetResult();
                if (!resume.Wait(TimeSpan.FromSeconds(10), token))
                {
                    throw new TimeoutException("Compaction coordination test timed out.");
                }
            }
        };
    }

    private TimeSeriesStore CreateStore()
    {
        return new TimeSeriesStore(
            Path.Combine(_directory, "store"),
            new TimeSeriesOptions { EnableBackgroundCompaction = false, CompactOnClose = false, WalSyncOnWrite = false });
    }
}

#pragma warning restore SCS0018, SEC0116
#pragma warning restore IDISP013
