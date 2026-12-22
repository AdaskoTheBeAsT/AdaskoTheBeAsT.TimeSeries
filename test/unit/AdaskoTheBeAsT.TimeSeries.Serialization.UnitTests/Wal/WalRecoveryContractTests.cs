using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using AwesomeAssertions;
using Xunit;

namespace AdaskoTheBeAsT.TimeSeries.Serialization.UnitTests.Wal;

#pragma warning disable SCS0018, SEC0112, SEC0116 // Every file belongs to this test's unique temporary directory.
public sealed class WalRecoveryContractTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), nameof(WalRecoveryContractTests), Guid.NewGuid().ToString("N"));

    public WalRecoveryContractTests()
    {
        Directory.CreateDirectory(_directory);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(false, 28)]
    [InlineData(false, 29)]
    [InlineData(false, 52)]
    [InlineData(true, 1)]
    [InlineData(true, 28)]
    [InlineData(true, 29)]
    [InlineData(true, 52)]
    [InlineData(true, 53)]
    [InlineData(true, 68)]
    public void IncompleteTail_ShouldBeRemovedBeforeAcknowledgingAnotherAppend(bool protectedWal, int tailBytes)
    {
        var path = Path.Combine(_directory, "tail.wal");
        var options = CreateOptions(protectedWal);
        var date = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        using (var wal = new WalFile(path, options))
        {
            wal.AppendValue(0, date, 100m);
            wal.AppendValue(1, date.AddDays(1), 200m);
        }

        var bytes = File.ReadAllBytes(path);
        var entryLength = WalConstants.EntryHeaderSize + 24 + options.Integrity.BlockProtector.TagLength;
        File.WriteAllBytes(path, bytes[..(WalConstants.FileHeaderSize + entryLength + tailBytes)]);
        using (var recovered = new WalFile(path, options))
        {
            recovered.CurrentSequenceNumber.Should().Be(1);
            recovered.Size.Should().Be(WalConstants.FileHeaderSize + entryLength);
            recovered.AppendValue(1, date.AddDays(1), 300m).Should().Be(2);
        }

        using var reopened = new WalFile(path, options);
        var entries = reopened.ReadFrom(0);
        entries.Select(entry => entry.Header.SequenceNumber).Should().Equal(1, 2);
        entries[1].Header.ObservationIndex.Should().Be(1);
        MemoryMarshal.Read<decimal>(entries[1].Payload.AsSpan().Slice(8)).Should().Be(300m);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void CompleteChecksumFailure_ShouldRejectTheWholeRecoveryWithoutChangingTheFile(int position)
    {
        var path = Path.Combine(_directory, "checksum.wal");
        var options = CreateOptions(protectedWal: false);
        using (var wal = new WalFile(path, options))
        {
            for (var index = 0; index < 3; index++)
            {
                wal.AppendValue(index, DateTime.UtcNow, index + 100m);
            }
        }

        var bytes = File.ReadAllBytes(path);
        bytes[WalConstants.FileHeaderSize + (position * (WalConstants.EntryHeaderSize + 24)) + WalConstants.EntryHeaderSize + 8] ^= 0x40;
        File.WriteAllBytes(path, bytes);
        var act = () =>
        {
            using var recovered = new WalFile(path, options);
        };
        act.Should().Throw<InvalidDataException>();
        File.ReadAllBytes(path).Should().Equal(bytes);
        using var released = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        released.Length.Should().Be(bytes.Length);
    }

    [Fact]
    public void WrongHmacKey_ShouldRejectCompleteRecordsRatherThanRecoveringAnEmptyWal()
    {
        var path = Path.Combine(_directory, "key.wal");
        var options = CreateOptions(protectedWal: true);
        using (var wal = new WalFile(path, options))
        {
            wal.AppendValue(0, DateTime.UtcNow, 100m);
        }

        options.Integrity.BlockProtector = new HmacSha256BlockProtector([9, 8, 7, 6], tagLength: 16);
        var act = () =>
        {
            using var recovered = new WalFile(path, options);
        };
        act.Should().Throw<InvalidDataException>();
    }

    [Theory]
    [InlineData(6, 0x80)]
    [InlineData(8, 0)]
    [InlineData(24, 65)]
    public void InvalidFileMetadata_ShouldFailClosed(int offset, byte value)
    {
        var path = Path.Combine(_directory, "metadata.wal");
        using (var wal = new WalFile(path))
        {
            wal.AppendValue(0, DateTime.UtcNow, 100m);
        }

        var bytes = File.ReadAllBytes(path);
        bytes[offset] = value;
        File.WriteAllBytes(path, bytes);
        var act = () =>
        {
            using var recovered = new WalFile(path);
        };
        act.Should().Throw<InvalidDataException>();
        File.ReadAllBytes(path).Should().Equal(bytes);
    }

    public void Dispose()
    {
        Directory.Delete(_directory, recursive: true);
    }

    private static WalOptions CreateOptions(bool protectedWal)
    {
        return new WalOptions
        {
            Integrity = new WalIntegrityOptions
            {
                BlockProtector = protectedWal
                    ? new HmacSha256BlockProtector(new byte[] { 1, 2, 3, 4 }, tagLength: 16)
                    : NoOpBlockProtector.Instance,
            },
        };
    }
}

#pragma warning restore SCS0018, SEC0112, SEC0116
