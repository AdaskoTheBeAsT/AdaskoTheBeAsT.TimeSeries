using System;
using System.IO;
using System.Security.Cryptography;
using AwesomeAssertions;
using Xunit;

namespace AdaskoTheBeAsT.TimeSeries.Serialization.UnitTests.Wal;

#pragma warning disable SCS0018, SEC0116 // Every file is an owned synthetic test fixture.
public sealed class CompactionDigestTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), nameof(CompactionDigestTests), Guid.NewGuid().ToString("N"));

    public CompactionDigestTests()
    {
        Directory.CreateDirectory(_directory);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(131071)]
    [InlineData(131072)]
    [InlineData(131073)]
    [InlineData(1048583)]
    public void CompleteFileDigest_ShouldMatchStandardSha256IncludingFinalPartialBuffer(int length)
    {
        var bytes = new byte[length];
        for (var index = 0; index < bytes.Length; index++)
        {
            bytes[index] = (byte)(index % 251);
        }

        var path = Path.Combine(_directory, "digest");
        File.WriteAllBytes(path, bytes);
        CompactionJournal.FileDigest(path).Should().Equal(SHA256.HashData(bytes));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(131071)]
    [InlineData(131072)]
    [InlineData(262150)]
    public void ChangedByteAtAnyBufferBoundary_ShouldChangeDigest(int position)
    {
        var bytes = new byte[262151];
        var path = Path.Combine(_directory, "changed");
        File.WriteAllBytes(path, bytes);
        var expected = CompactionJournal.FileDigest(path);
        bytes[position] = 0x40;
        File.WriteAllBytes(path, bytes);
        CompactionJournal.FileDigest(path).Should().NotEqual(expected);
        CompactionJournal.FileDigest(path).Should().Equal(SHA256.HashData(bytes));
    }

    public void Dispose()
    {
        Directory.Delete(_directory, recursive: true);
    }
}

#pragma warning restore SCS0018, SEC0116
