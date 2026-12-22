using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Xunit;

namespace AdaskoTheBeAsT.TimeSeries.Serialization.UnitTests.Wal;

#pragma warning disable SCS0018, SEC0116 // Tests use only their owned temporary directory.
#pragma warning disable IDISP013 // Workers are joined before disposing captured services and signals.
public sealed class CompactionReaderTests : IDisposable
{
    private const string AtbtExtension = ".atbt";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), nameof(CompactionReaderTests), Guid.NewGuid().ToString("N"));

    public CompactionReaderTests()
    {
        Directory.CreateDirectory(_directory);
    }

    private string BasePath => Path.Combine(_directory, "store");

    [Fact]
    public void Queries_ShouldBorrowTheSameReaderUntilPublication()
    {
        using var service = CreateService();
        lock (service.SyncRoot)
        {
            service.PersistedReader.Should().BeNull();
        }

        service.AddValue(0, DateTime.UnixEpoch, 100m);
        service.ForceCompaction();
        lock (service.SyncRoot)
        {
            var reader = service.PersistedReader;
            reader.Should().NotBeNull();
            for (var i = 0; i < 20; i++)
            {
                service.TryGetLatestValue(0, out var value).Should().BeTrue();
                value.Should().Be(100m);
                service.TryGetLatestValueWithDate(0, out var date, out _).Should().BeTrue();
                date.Should().Be(DateTime.UnixEpoch);
                service.GetRevisions(0).Should().BeEmpty();
                service.PersistedReader.Should().BeSameAs(reader);
            }

            service.AddValue(1, DateTime.UnixEpoch.AddDays(1), 200m);
            service.CompactionObserver = stage =>
            {
                if (stage == CompactionStage.Prepared)
                {
                    service.PersistedReader.Should().BeSameAs(reader);
                }
                else if (stage == CompactionStage.Published)
                {
                    service.PersistedReader.Should().NotBeSameAs(reader);
                    service.TryGetLatestValue(1, out var value).Should().BeTrue();
                    value.Should().Be(200m);
                }
            };
            service.ForceCompaction();
            service.PersistedReader.ObservationCount.Should().Be(2);
        }
    }

    [Fact]
    public void PreparationFailure_ShouldKeepTheReaderAndLiveOverlayAvailable()
    {
        using var service = CreateService();
        service.AddValue(0, DateTime.UnixEpoch, 100m);
        service.ForceCompaction();
        service.AddValue(1, DateTime.UnixEpoch.AddDays(1), 200m);
        lock (service.SyncRoot)
        {
            var reader = service.PersistedReader;
            service.CompactionObserver = stage =>
            {
                if (stage == CompactionStage.Prepared)
                {
                    throw new IOException("Injected pre-publication failure.");
                }
            };
            var forceCompaction = service.ForceCompaction;
            forceCompaction.Should().Throw<IOException>();
            service.PersistedReader.Should().BeSameAs(reader);
            service.TryGetLatestValue(0, out var first).Should().BeTrue();
            service.TryGetLatestValue(1, out var second).Should().BeTrue();
            first.Should().Be(100m);
            second.Should().Be(200m);
            service.CompactionObserver = null;
            service.ForceCompaction();
            service.PersistedReader.ObservationCount.Should().Be(2);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublicationAndDisposal_ShouldDrainBorrowersBeforeRetirementAsync(bool dispose)
    {
        using var service = CreateService();
        service.AddValue(0, DateTime.UnixEpoch, 100m);
        service.ForceCompaction();
        service.AddValue(1, DateTime.UnixEpoch.AddDays(1), 200m);
        using var resume = new ManualResetEventSlim();
        var borrowed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var token = TestContext.Current.CancellationToken;
        var read = Task.Run(
            () =>
            {
                lock (service.SyncRoot)
                {
                    var reader = service.PersistedReader ?? throw new InvalidOperationException("Expected persisted reader.");
                    borrowed.SetResult();
                    if (!resume.Wait(TimeSpan.FromSeconds(10), token))
                    {
                        throw new TimeoutException("Reader test timed out.");
                    }

                    reader.GetAt(0).Value.Should().Be(100m);
                    service.PersistedReader.Should().BeSameAs(reader);
                }
            },
            token);
        var retirement = Task.CompletedTask;
        try
        {
            await borrowed.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            retirement = Task.Run(
                () =>
                {
                    started.SetResult();
                    if (dispose)
                    {
                        service.Dispose();
                    }
                    else
                    {
                        service.ForceCompaction();
                    }
                },
                token);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            var waitForRetirement = () => retirement.WaitAsync(TimeSpan.FromMilliseconds(100), token);
            await waitForRetirement.Should().ThrowAsync<TimeoutException>();
            resume.Set();
            await read.WaitAsync(TimeSpan.FromSeconds(10), token);
            await retirement.WaitAsync(TimeSpan.FromSeconds(10), token);
            AssertRetirementOutcome(service, dispose);
        }
        finally
        {
            resume.Set();
#pragma warning disable xUnit1051 // Cleanup always joins workers, even after cancellation.
            await read.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
            await retirement.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
#pragma warning restore xUnit1051
        }
    }

    [Fact]
    public void RepeatedPublicationAndReopen_ShouldReleaseFileHandles()
    {
        using (var service = CreateService())
        {
            for (var i = 0; i < 8; i++)
            {
                service.AddValue(i, DateTime.UnixEpoch.AddDays(i), i);
                service.ForceCompaction();
                service.TryGetLatestValue(i, out var value).Should().BeTrue();
                value.Should().Be(i);
            }
        }

        using (var stream = OpenExclusively(BasePath + AtbtExtension))
        {
            stream.Length.Should().BePositive();
        }

        using (var reopened = CreateService())
        {
            reopened.TryGetLatestValue(7, out var value).Should().BeTrue();
            value.Should().Be(7m);
        }

        using var released = OpenExclusively(BasePath + AtbtExtension);
        released.Length.Should().BePositive();
    }

    [Fact]
    public void InvalidInitialReader_ShouldFailClosedAndReleaseOwnedResources()
    {
        var path = BasePath + AtbtExtension;
        File.WriteAllBytes(path, new byte[AtbtConstants.HeaderSize + AtbtConstants.FooterSize]);
        var createService = () =>
        {
            using var service = CreateService();
        };
        createService.Should().Throw<InvalidDataException>();
        using var data = OpenExclusively(path);
        using var wal = OpenExclusively(BasePath + ".wal");
        data.Length.Should().BePositive();
        wal.Length.Should().BePositive();
    }

    [Fact]
    public void NewReaderFailure_ShouldFaultTheStoreAndPreserveWalUntilReopen()
    {
        using (var service = CreateService())
        {
            service.AddValue(0, DateTime.UnixEpoch, 100m);
            service.ForceCompaction();
            service.AddValue(1, DateTime.UnixEpoch.AddDays(1), 200m);
            service.CompactionObserver = stage =>
            {
                if (stage == CompactionStage.Prepared)
                {
                    var pending = Directory.GetFiles(_directory, "store.new.*.atbt");
                    pending.Should().ContainSingle();
                    File.WriteAllBytes(pending[0], new byte[AtbtConstants.HeaderSize + AtbtConstants.FooterSize]);
                }
            };
            var forceCompaction = service.ForceCompaction;
            forceCompaction.Should().Throw<InvalidDataException>();
            var tryGetLatestValue = () => service.TryGetLatestValue(0, out _);
            tryGetLatestValue.Should().Throw<InvalidOperationException>();
            var addValue = () => service.AddValue(2, DateTime.UnixEpoch, 300m);
            addValue.Should().Throw<InvalidOperationException>();
            forceCompaction.Should().Throw<InvalidOperationException>();
            var writeCheckpoint = () => service.WriteCheckpoint();
            writeCheckpoint.Should().Throw<InvalidOperationException>();
        }

        using (var wal = new WalFile(BasePath + ".wal"))
        {
            wal.ReadFrom(1).Should().Contain(entry => entry.Header.EntryType == WalEntryType.AddValue && entry.Header.ObservationIndex == 1);
        }

        // The prepared digest deliberately no longer matches the corrupt output.
        var reopen = () =>
        {
            using var reopened = CreateService();
        };
        reopen.Should().Throw<InvalidDataException>();
        using var released = OpenExclusively(BasePath + AtbtExtension);
        released.Length.Should().BePositive();
    }

    public void Dispose()
    {
        Directory.Delete(_directory, recursive: true);
    }

    private static void AssertRetirementOutcome(CompactionService service, bool dispose)
    {
        if (dispose)
        {
            var tryGetLatestValue = () => service.TryGetLatestValue(0, out _);
            tryGetLatestValue.Should().Throw<ObjectDisposedException>();
        }
        else
        {
            service.TryGetLatestValue(1, out var value).Should().BeTrue();
            value.Should().Be(200m);
        }
    }

    private static FileStream OpenExclusively(string path)
    {
#pragma warning disable SEC0112 // The test owns this path and verifies all competing handles were released.
        return new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
#pragma warning restore SEC0112
    }

    private CompactionService CreateService()
    {
        return new CompactionService(
            BasePath,
            new TimeSeriesOptions { EnableBackgroundCompaction = false, CompactOnClose = false, WalSyncOnWrite = false });
    }
}

#pragma warning restore SCS0018, SEC0116
#pragma warning restore IDISP013
