using System;
using AwesomeAssertions;
using Xunit;

namespace AdaskoTheBeAsT.TimeSeries.Serialization.UnitTests;

#pragma warning disable S6640 // Tests intentionally exercise the binary serializer's raw-pointer API.
public class RevisionEntrySerializerTests
{
    [Fact]
    public unsafe void Write_ShouldWriteCorrectBytes()
    {
        // Arrange
        var releaseDate = new DateTime(2025, 1, 15, 10, 0, 0, DateTimeKind.Utc);
        var revisionDate = new DateTime(2025, 1, 16, 12, 0, 0, DateTimeKind.Utc);
        DateTime? embargoDate = new DateTime(2025, 2, 1, 0, 0, 0, DateTimeKind.Utc);
        const RevisionKinds flags = RevisionKinds.EmbargoDateSet;
        const decimal value = 123.456m;

        var entry = new RevisionEntry(releaseDate, revisionDate, embargoDate, flags, value);
        var buffer = new byte[AtbtConstants.RevisionEntrySize];

        // Act
        int bytesWritten;
        fixed (byte* ptr = buffer)
        {
            bytesWritten = RevisionEntrySerializer.Write(ptr, in entry);
        }

        // Assert
        bytesWritten.Should().Be(AtbtConstants.RevisionEntrySize);
    }

    [Fact]
    public unsafe void ReadAndWrite_ShouldRoundTrip()
    {
        // Arrange
        var releaseDate = new DateTime(2025, 1, 15, 10, 0, 0, DateTimeKind.Utc);
        var revisionDate = new DateTime(2025, 1, 16, 12, 0, 0, DateTimeKind.Utc);
        DateTime? embargoDate = new DateTime(2025, 2, 1, 0, 0, 0, DateTimeKind.Utc);
        const RevisionKinds flags = RevisionKinds.EmbargoDateSet;
        const decimal value = 123.456m;

        var original = new RevisionEntry(releaseDate, revisionDate, embargoDate, flags, value);
        var buffer = new byte[AtbtConstants.RevisionEntrySize];

        // Act
        fixed (byte* ptr = buffer)
        {
            RevisionEntrySerializer.Write(ptr, in original);
        }

        RevisionEntry roundTripped;
        fixed (byte* ptr = buffer)
        {
            roundTripped = RevisionEntrySerializer.Read(ptr);
        }

        // Assert
        roundTripped.ReleaseDate.Should().Be(original.ReleaseDate);
        roundTripped.RevisionDate.Should().Be(original.RevisionDate);
        roundTripped.EmbargoDate.Should().Be(original.EmbargoDate);
        roundTripped.Flags.Should().Be(original.Flags);
        roundTripped.Value.Should().Be(original.Value);
    }

    [Fact]
    public void WriteSpan_ShouldThrow_WhenDestinationTooSmall()
    {
        // Arrange
        var entry = new RevisionEntry(DateTime.UtcNow, DateTime.UtcNow, embargoDate: null, RevisionKinds.None, 100m);
        var buffer = new byte[10]; // Too small

        // Act
        var act = () => RevisionEntrySerializer.Write(buffer.AsSpan(), in entry);

        // Assert
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void ReadSpan_ShouldThrow_WhenSourceTooSmall()
    {
        // Arrange
        var buffer = new byte[10]; // Too small

        // Act
        var act = () => RevisionEntrySerializer.Read(buffer.AsSpan());

        // Assert
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void WriteAndReadSpan_ShouldRoundTrip()
    {
        // Arrange
        var releaseDate = new DateTime(2025, 1, 15, 10, 0, 0, DateTimeKind.Utc);
        var revisionDate = new DateTime(2025, 1, 16, 12, 0, 0, DateTimeKind.Utc);
        const decimal value = 123.456m;

        var original = new RevisionEntry(releaseDate, revisionDate, embargoDate: null, RevisionKinds.None, value);
        var buffer = new byte[AtbtConstants.RevisionEntrySize];

        // Act
        RevisionEntrySerializer.Write(buffer.AsSpan(), in original);
        var roundTripped = RevisionEntrySerializer.Read(buffer.AsSpan());

        // Assert
        roundTripped.ReleaseDate.Should().Be(original.ReleaseDate);
        roundTripped.RevisionDate.Should().Be(original.RevisionDate);
        roundTripped.Value.Should().Be(original.Value);
    }
}
