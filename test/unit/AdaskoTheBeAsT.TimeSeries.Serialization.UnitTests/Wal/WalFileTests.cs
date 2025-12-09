using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using AwesomeAssertions;
using Xunit;

namespace AdaskoTheBeAsT.TimeSeries.Serialization.UnitTests.Wal;

#pragma warning disable SCS0018 // Path traversal - test code
#pragma warning disable SEC0116 // Path tampering - test code
public sealed class WalFileTests : IDisposable
{
    private readonly string _testDirectory;

    public WalFileTests()
    {
        _testDirectory = Path.Combine(Path.GetTempPath(), "WalFileTests", Guid.NewGuid().ToString());
        Directory.CreateDirectory(_testDirectory);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_testDirectory))
            {
                Directory.Delete(_testDirectory, recursive: true);
            }
        }
        catch
        {
            // Ignore cleanup errors
        }
    }

    [Fact]
    public void Constructor_NewFile_ShouldCreateValidWalFile()
    {
        // Arrange
        var filePath = GetTestFilePath();

        // Act
        using var wal = new WalFile(filePath, syncOnWrite: false);

        // Assert
        wal.CurrentSequenceNumber.Should().Be(0);
        wal.LastCheckpointSequenceNumber.Should().Be(0);
        wal.Size.Should().Be(WalConstants.FileHeaderSize);
    }

    [Fact]
    public void AppendValue_ShouldIncrementSequenceNumber()
    {
        // Arrange
        var filePath = GetTestFilePath();
        using var wal = new WalFile(filePath, syncOnWrite: false);
        var date = new DateTime(2024, 1, 15, 10, 30, 0, DateTimeKind.Utc);

        // Act
        var seq1 = wal.AppendValue(0, date, 123.45m);
        var seq2 = wal.AppendValue(1, date.AddDays(1), 678.90m);

        // Assert
        seq1.Should().Be(1);
        seq2.Should().Be(2);
        wal.CurrentSequenceNumber.Should().Be(2);
    }

    [Fact]
    public void AppendRevision_ShouldStoreRevisionEntry()
    {
        // Arrange
        var filePath = GetTestFilePath();
        using var wal = new WalFile(filePath, syncOnWrite: false);
        var revision = new RevisionEntry(
            releaseDate: DateTime.UtcNow,
            revisionDate: DateTime.UtcNow,
            embargoDate: null,
            flags: RevisionKinds.None,
            value: 99.99m);

        // Act
        var seqNum = wal.AppendRevision(5, in revision);

        // Assert
        seqNum.Should().Be(1);
        wal.Size.Should().BeGreaterThan(WalConstants.FileHeaderSize);
    }

    [Fact]
    public void AppendDelete_ShouldStoreDeleteMarker()
    {
        // Arrange
        var filePath = GetTestFilePath();
        using var wal = new WalFile(filePath, syncOnWrite: false);

        // Act
        var seqNum = wal.AppendDelete(10);

        // Assert
        seqNum.Should().Be(1);
    }

    [Fact]
    public void WriteCheckpoint_ShouldUpdateLastCheckpointSequenceNumber()
    {
        // Arrange
        var filePath = GetTestFilePath();
        using var wal = new WalFile(filePath, syncOnWrite: false);
        wal.AppendValue(0, DateTime.UtcNow, 1.0m);
        wal.AppendValue(1, DateTime.UtcNow, 2.0m);

        // Act
        var checkpointSeq = wal.WriteCheckpoint();

        // Assert
        checkpointSeq.Should().Be(3);
        wal.LastCheckpointSequenceNumber.Should().Be(3);
    }

    [Fact]
    public void ReadFrom_ShouldReturnAllEntriesFromSequenceNumber()
    {
        // Arrange
        var filePath = GetTestFilePath();
        var date = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        using (var wal = new WalFile(filePath, syncOnWrite: false))
        {
            wal.AppendValue(0, date, 100m);
            wal.AppendValue(1, date.AddDays(1), 200m);
            wal.AppendValue(2, date.AddDays(2), 300m);
        }

        // Act
        using var wal2 = new WalFile(filePath, syncOnWrite: false);
        var entries = wal2.ReadFrom(0);

        // Assert
        entries.Should().HaveCount(3);
        entries[0].Header.SequenceNumber.Should().Be(1);
        entries[0].Header.EntryType.Should().Be(WalEntryType.AddValue);
        entries[0].Header.ObservationIndex.Should().Be(0);
    }

    [Fact]
    public void ReadFrom_WithOffset_ShouldSkipEarlierEntries()
    {
        // Arrange
        var filePath = GetTestFilePath();
        var date = DateTime.UtcNow;

        using (var wal = new WalFile(filePath, syncOnWrite: false))
        {
            wal.AppendValue(0, date, 100m);
            wal.AppendValue(1, date, 200m);
            wal.AppendValue(2, date, 300m);
        }

        // Act
        using var wal2 = new WalFile(filePath, syncOnWrite: false);
        var entries = wal2.ReadFrom(2);

        // Assert
        entries.Should().HaveCount(2);
        entries[0].Header.SequenceNumber.Should().Be(2);
        entries[1].Header.SequenceNumber.Should().Be(3);
    }

    [Fact]
    public void TruncateTo_ShouldRemoveOlderEntries()
    {
        // Arrange
        var filePath = GetTestFilePath();
        var date = DateTime.UtcNow;

        using var wal = new WalFile(filePath, syncOnWrite: false);
        wal.AppendValue(0, date, 100m);
        wal.AppendValue(1, date, 200m);
        wal.AppendValue(2, date, 300m);
        wal.AppendValue(3, date, 400m);

        // Act
        wal.TruncateTo(3);

        // Assert
        var entries = wal.ReadFrom(0);
        entries.Should().HaveCount(2);
        entries[0].Header.SequenceNumber.Should().Be(3);
        entries[1].Header.SequenceNumber.Should().Be(4);
    }

    [Fact]
    public void Reopen_ShouldRestoreState()
    {
        // Arrange
        var filePath = GetTestFilePath();
        var date = DateTime.UtcNow;

        using (var wal = new WalFile(filePath, syncOnWrite: false))
        {
            wal.AppendValue(0, date, 100m);
            wal.AppendValue(1, date, 200m);
            wal.WriteCheckpoint();
            wal.AppendValue(2, date, 300m);
        }

        // Act
        using var wal2 = new WalFile(filePath, syncOnWrite: false);

        // Assert
        wal2.CurrentSequenceNumber.Should().Be(4);
        wal2.LastCheckpointSequenceNumber.Should().Be(3);
    }

    [Fact]
    public void ReadFrom_ShouldVerifyChecksum()
    {
        // Arrange
        var filePath = GetTestFilePath();
        var date = DateTime.UtcNow;

        using (var wal = new WalFile(filePath, syncOnWrite: false))
        {
            wal.AppendValue(0, date, 100m);
        }

        // Corrupt the file
        var bytes = File.ReadAllBytes(filePath);
        bytes[WalConstants.FileHeaderSize + 10] ^= 0xFF; // Flip some bits
        File.WriteAllBytes(filePath, bytes);

        // Act
        using var wal2 = new WalFile(filePath, syncOnWrite: false);
        var entries = wal2.ReadFrom(0);

        // Assert - corrupted entry should be skipped
        entries.Should().BeEmpty();
    }

    [Fact]
    public void WalEntryHeader_ShouldHaveCorrectSize()
    {
        // Assert
        Marshal.SizeOf<WalEntryHeader>().Should().Be(WalConstants.EntryHeaderSize);
    }

    [Fact]
    public void WalFileHeader_ShouldHaveCorrectSize()
    {
        // Assert
        Marshal.SizeOf<WalFileHeader>().Should().Be(WalConstants.FileHeaderSize);
    }

    [Fact]
    public void ReadFrom_ShouldHandleCorruptedPayloadSize()
    {
        // Arrange
        var filePath = GetTestFilePath();
        var date = DateTime.UtcNow;

        using (var wal = new WalFile(filePath, syncOnWrite: false))
        {
            wal.AppendValue(0, date, 100m);
        }

        // Corrupt the payload size field (offset 21 in entry header, after file header)
        var bytes = File.ReadAllBytes(filePath);
        var payloadSizeOffset = WalConstants.FileHeaderSize + 21;

        // Set an absurdly large payload size
        bytes[payloadSizeOffset] = 0xFF;
        bytes[payloadSizeOffset + 1] = 0xFF;
        bytes[payloadSizeOffset + 2] = 0xFF;
        bytes[payloadSizeOffset + 3] = 0x7F;
        File.WriteAllBytes(filePath, bytes);

        // Act
        using var wal2 = new WalFile(filePath, syncOnWrite: false);
        var entries = wal2.ReadFrom(0);

        // Assert - entry with invalid payload size should be skipped
        entries.Should().BeEmpty();
    }

    [Fact]
    public void Constructor_WithTruncatedHeaderFile_ShouldThrow()
    {
        // Arrange
        var filePath = GetTestFilePath();

        // Create a file with incomplete header
        File.WriteAllBytes(filePath, new byte[WalConstants.FileHeaderSize / 2]);

        // Act & Assert
#pragma warning disable IDISP005 // Return type should indicate that the value should be disposed
        Assert.Throws<InvalidDataException>(() => new WalFile(filePath, syncOnWrite: false));
#pragma warning restore IDISP005
    }

    [Fact]
    public void TruncateTo_ShouldHandleEmptyResult()
    {
        // Arrange
        var filePath = GetTestFilePath();
        var date = DateTime.UtcNow;

        using var wal = new WalFile(filePath, syncOnWrite: false);
        wal.AppendValue(0, date, 100m);
        wal.AppendValue(1, date, 200m);

        // Act - truncate to a sequence number beyond all entries
        wal.TruncateTo(100);

        // Assert
        var entries = wal.ReadFrom(0);
        entries.Should().BeEmpty();
    }

    [Fact]
    public void ReadFrom_WithPayloadExtendingBeyondFile_ShouldStopReading()
    {
        // Arrange
        var filePath = GetTestFilePath();
        var date = DateTime.UtcNow;

        using (var wal = new WalFile(filePath, syncOnWrite: false))
        {
            wal.AppendValue(0, date, 100m);
        }

        // Truncate the file to cut off part of the payload
        var bytes = File.ReadAllBytes(filePath);
        File.WriteAllBytes(filePath, bytes[..(bytes.Length - 5)]);

        // Act
        using var wal2 = new WalFile(filePath, syncOnWrite: false);
        var entries = wal2.ReadFrom(0);

        // Assert - incomplete entry should be skipped
        entries.Should().BeEmpty();
    }

    [Fact]
    public void AppendAndRead_ShouldWorkWithNoFlushPolicy()
    {
        // Arrange
        var filePath = GetTestFilePath();
        var options = new WalOptions
        {
            Durability = new DurabilityOptions
            {
                FlushPolicy = FlushPolicy.None,
                EnableFsync = false,
                UseWriteThrough = false,
                FlushInterval = TimeSpan.Zero,
            },
            Integrity = WalIntegrityOptions.Default.Clone(),
        };

        using (var wal = new WalFile(filePath, options))
        {
            wal.AppendValue(0, DateTime.UtcNow, 42m);
        }

        // Act
        using var wal2 = new WalFile(filePath, options);
        var entries = wal2.ReadFrom(0);

        // Assert
        entries.Should().HaveCount(1);
        entries[0].Payload.Length.Should().BeGreaterThan(0);
    }

    [Fact]
    public void ReadFrom_ShouldHonorHmacIntegrity()
    {
        // Arrange
        var filePath = GetTestFilePath();
        var date = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var key = RandomNumberGenerator.GetBytes(32);
        var options = new WalOptions
        {
            Durability = new DurabilityOptions
            {
                FlushPolicy = FlushPolicy.None,
                EnableFsync = false,
                UseWriteThrough = false,
                FlushInterval = TimeSpan.Zero,
            },
            Integrity = new WalIntegrityOptions
            {
                EnableChecksums = true,
                BlockProtector = new HmacSha256BlockProtector(key, tagLength: 16),
            },
        };

        using (var wal = new WalFile(filePath, options))
        {
            wal.AppendValue(0, date, 123.45m);
        }

        // Act
        using var wal2 = new WalFile(filePath, options);
        var entries = wal2.ReadFrom(0);

        // Assert
        entries.Should().HaveCount(1);
        entries[0].Header.SequenceNumber.Should().Be(1);
    }

    [Fact]
    public void ReadFrom_ShouldFailOnHmacMismatch()
    {
        // Arrange
        var filePath = GetTestFilePath();
        var date = DateTime.UtcNow;
        var key = RandomNumberGenerator.GetBytes(32);
        var options = new WalOptions
        {
            Durability = new DurabilityOptions
            {
                FlushPolicy = FlushPolicy.None,
                EnableFsync = false,
                UseWriteThrough = false,
                FlushInterval = TimeSpan.Zero,
            },
            Integrity = new WalIntegrityOptions
            {
                EnableChecksums = true,
                BlockProtector = new HmacSha256BlockProtector(key, tagLength: 16),
            },
        };

        using (var wal = new WalFile(filePath, options))
        {
            wal.AppendValue(0, date, 100m);
        }

        // Corrupt the integrity tag (flip last byte)
        var bytes = File.ReadAllBytes(filePath);
        bytes[^1] ^= 0xFF;
        File.WriteAllBytes(filePath, bytes);

        // Act
        using var wal2 = new WalFile(filePath, options);
        var entries = wal2.ReadFrom(0);

        // Assert
        entries.Should().BeEmpty();
    }

    [Fact]
    public void Constructor_ShouldEnforceProtectorWhenRequiredByFile()
    {
        // Arrange
        var filePath = GetTestFilePath();
        var key = RandomNumberGenerator.GetBytes(16);
        var optionsWithHmac = new WalOptions
        {
            Durability = new DurabilityOptions
            {
                FlushPolicy = FlushPolicy.None,
                EnableFsync = false,
                UseWriteThrough = false,
                FlushInterval = TimeSpan.Zero,
            },
            Integrity = new WalIntegrityOptions
            {
                EnableChecksums = true,
                BlockProtector = new HmacSha256BlockProtector(key, tagLength: 8),
            },
        };

        using (var wal = new WalFile(filePath, optionsWithHmac))
        {
            wal.AppendValue(0, DateTime.UtcNow, 10m);
        }

        // Act & Assert
#pragma warning disable IDISP005 // Return type should indicate that the value should be disposed
        Assert.Throws<InvalidOperationException>(
            () => new WalFile(
                filePath,
                new WalOptions
                {
                    Durability = new DurabilityOptions
                    {
                        FlushPolicy = FlushPolicy.None,
                        EnableFsync = false,
                        UseWriteThrough = false,
                        FlushInterval = TimeSpan.Zero,
                    },
                    Integrity = WalIntegrityOptions.Default.Clone(),
                }));
#pragma warning restore IDISP005
    }

    private string GetTestFilePath() =>
        Path.Combine(_testDirectory, $"test_{Guid.NewGuid()}.wal");
}
#pragma warning restore SEC0116
#pragma warning restore SCS0018
