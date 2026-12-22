using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Xunit;

namespace AdaskoTheBeAsT.TimeSeries.Serialization.UnitTests.Wal;

#pragma warning disable SCS0018, SEC0116 // Tests own all files in their unique temporary directory.
public sealed class WalAcknowledgmentTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), nameof(WalAcknowledgmentTests), Guid.NewGuid().ToString("N"));

    public WalAcknowledgmentTests()
    {
        Directory.CreateDirectory(_directory);
    }

    [Fact]
    public void ProtectionFailureBeforeWriting_ShouldNotConsumeSequenceOrPreventRetry()
    {
        var path = Path.Combine(_directory, "protection.wal");
        var protector = new RejectingProtector();
        using var wal = new WalFile(path, new WalOptions { Integrity = new WalIntegrityOptions { BlockProtector = protector } });
        wal.AppendValue(0, DateTime.UtcNow, 100m).Should().Be(1);
        var length = wal.Size;
        protector.Reject = true;
        var act = () => wal.AppendValue(1, DateTime.UtcNow, 200m);
        act.Should().Throw<CryptographicException>();
        wal.CurrentSequenceNumber.Should().Be(1);
        wal.Size.Should().Be(length);
        protector.Reject = false;
        wal.AppendValue(1, DateTime.UtcNow, 300m).Should().Be(2);
        wal.ReadFrom(0).Should().HaveCount(2);
    }

    [Fact]
    public void SequenceOverflow_ShouldRejectBeforeWriting()
    {
        var path = Path.Combine(_directory, "overflow.wal");
        using var wal = new WalFile(path);
        wal.EnsureSequenceAtLeast(long.MaxValue);
        var length = wal.Size;
        var act = () => wal.AppendValue(0, DateTime.UtcNow, 100m);
        act.Should().Throw<OverflowException>();
        wal.CurrentSequenceNumber.Should().Be(long.MaxValue);
        wal.Size.Should().Be(length);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void WriteOrFsyncFailure_ShouldNotAcknowledgeOrAllowFurtherOperations(int boundary)
    {
        var path = Path.Combine(_directory, "failure.wal");
        using (var wal = new WalFile(path))
        {
            wal.AppendValue(0, DateTime.UtcNow, 100m).Should().Be(1);
            wal.WriteObserver = stage =>
            {
                if ((int)stage == boundary)
                {
                    throw new IOException("Injected write/fsync failure.");
                }
            };
            var appendValue = () => wal.AppendValue(1, DateTime.UtcNow, 200m);
            appendValue.Should().Throw<IOException>();
            wal.CurrentSequenceNumber.Should().Be(1);
            wal.LastCheckpointSequenceNumber.Should().Be(0);
            var appendDelete = () => wal.AppendDelete(0);
            appendDelete.Should().Throw<InvalidOperationException>();
            var writeCheckpoint = () => wal.WriteCheckpoint();
            writeCheckpoint.Should().Throw<InvalidOperationException>();
            var truncate = () => wal.TruncateTo(2);
            truncate.Should().Throw<InvalidOperationException>();
            var readFrom = () => wal.ReadFrom(0);
            readFrom.Should().Throw<InvalidOperationException>();
        }

        using var recovered = new WalFile(path);
        recovered.ReadFrom(0)[0].Header.ObservationIndex.Should().Be(0);
        recovered.AppendValue(2, DateTime.UtcNow, 300m).Should().Be(recovered.CurrentSequenceNumber);
    }

    [Fact]
    public async Task DurableAppend_ShouldCompleteOnlyAfterItsFlushReturnsAsync()
    {
        var path = Path.Combine(_directory, "barrier.wal");
        using var wal = new WalFile(path);
        using var resume = new ManualResetEventSlim();
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var token = TestContext.Current.CancellationToken;
        wal.WriteObserver = stage =>
        {
            if (stage == WalWriteStage.BeforeFlush)
            {
                reached.SetResult();
                if (!resume.Wait(TimeSpan.FromSeconds(10), token))
                {
                    throw new TimeoutException("Durability barrier test timed out.");
                }
            }
        };
        var append = Task.Run(() => wal.AppendValue(0, DateTime.UtcNow, 100m), token);
        try
        {
            await reached.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            append.IsCompleted.Should().BeFalse();
            wal.CurrentSequenceNumber.Should().Be(0);
            resume.Set();
            (await append.WaitAsync(TimeSpan.FromSeconds(10), token)).Should().Be(1);
            wal.CurrentSequenceNumber.Should().Be(1);
        }
        finally
        {
            resume.Set();
#pragma warning disable xUnit1051 // Join the admitted writer during cleanup even if the test was canceled.
            await append.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
#pragma warning restore xUnit1051
        }
    }

    [Fact]
    public void StoreWithUncertainWal_ShouldBlockQueriesCompactionAndLaterWrites()
    {
        var path = Path.Combine(_directory, "store");
        var options = new TimeSeriesOptions { EnableBackgroundCompaction = false, CompactOnClose = true };
        using (var store = new TimeSeriesStore(path, options))
        {
            store.Append(DateTime.UtcNow, 100m);
            store.WalWriteObserver = stage =>
            {
                if (stage == WalWriteStage.BeforeFlush)
                {
                    throw new IOException("Injected fsync failure.");
                }
            };
            var appendFailed = () => store.Append(DateTime.UtcNow, 200m);
            appendFailed.Should().Throw<IOException>();
            var appendBlocked = () => store.Append(DateTime.UtcNow, 300m);
            appendBlocked.Should().Throw<InvalidOperationException>();
            var getAllBlocked = () => store.GetAll();
            getAllBlocked.Should().Throw<InvalidOperationException>();
            var flushBlocked = store.Flush;
            flushBlocked.Should().Throw<InvalidOperationException>();
        }

        File.Exists(path + ".atbt").Should().BeFalse();
        using var recovered = new TimeSeriesStore(path, options);
        recovered.TryGetValue(0, out var value).Should().BeTrue();
        value.Should().Be(100m);
    }

    public void Dispose()
    {
        Directory.Delete(_directory, recursive: true);
    }

    private sealed class RejectingProtector : IBlockProtector
    {
        public bool Reject { get; set; }

        public int TagLength => 1;

        public IntegrityCheckResult Protect(ReadOnlySpan<byte> header, ReadOnlySpan<byte> payload, Span<byte> destination)
        {
            destination[0] = 0xAB;
            return Reject ? IntegrityCheckResult.Failed(IntegrityFailureReason.TagMismatch) : IntegrityCheckResult.Ok();
        }

        public IntegrityCheckResult Verify(ReadOnlySpan<byte> header, ReadOnlySpan<byte> payload, ReadOnlySpan<byte> expectedTag)
        {
            return expectedTag.Length == 1 && expectedTag[0] == 0xAB
                ? IntegrityCheckResult.Ok()
                : IntegrityCheckResult.Failed(IntegrityFailureReason.TagMismatch);
        }
    }
}

#pragma warning restore SCS0018, SEC0116
