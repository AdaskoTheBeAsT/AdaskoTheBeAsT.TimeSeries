using System;
using System.IO;
using System.Linq;
using AwesomeAssertions;
using Xunit;

namespace AdaskoTheBeAsT.TimeSeries.Serialization.UnitTests.IO;

#pragma warning disable SCS0018, SEC0116 // Test stores are confined to an owned temporary directory.
public sealed class StoreQueryContractTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), nameof(StoreQueryContractTests), Guid.NewGuid().ToString("N"));

    public StoreQueryContractTests()
    {
        Directory.CreateDirectory(_directory);
    }

    private static DateTime Epoch => new(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    // These characterize legacy behavior; they are not the desired new contract.
    [Fact]
    public void LegacyQueries_ShouldExposeTheirCurrentVisibilityDifferences()
    {
        using var store = CreateStore();
        store.Append(Epoch, 100m);
        store.Append(Epoch.AddDays(1), 200m);
        store.GetAll().Should().BeEmpty();
        store.GetRange(Epoch, Epoch.AddDays(1)).Select(row => row.Value).Should().Equal(100m, 200m);
        store.Flush();
        store.Append(Epoch.AddDays(2), 300m);
        store.ObservationCount.Should().Be(2);
        store.GetAll().Select(row => row.Value).Should().Equal(100m, 200m);
        store.Delete(0);
        store.TryGetValue(0, out _).Should().BeFalse();
        var first = store.GetFirst();
        first.Should().NotBeNull();
        first.Value.Value.Should().Be(100m);
        store.GetRange(Epoch, Epoch.AddDays(2)).Select(row => row.Value).Should().Equal(100m, 200m, 300m);
    }

    [Fact]
    public void LegacyDuplicateDateRange_ShouldChangeItsMultiplicityAfterFlush()
    {
        using var store = CreateStore();
        store.Append(Epoch, 100m);
        store.Append(Epoch, 200m);
        store.GetRange(Epoch, Epoch).Select(row => row.Value).Should().Equal(200m);
        store.Flush();
        store.GetRange(Epoch, Epoch).Select(row => row.Value).Should().Equal(100m, 200m);
        store.TryGetValue(0, out var first).Should().BeTrue();
        store.TryGetValue(1, out var second).Should().BeTrue();
        first.Should().Be(100m);
        second.Should().Be(200m);
    }

    [Fact]
    public void LegacyOutOfOrderDates_ShouldLoseRangeMatchesAfterFlush()
    {
        using var store = CreateStore();
        store.Append(Epoch.AddDays(2), 300m);
        store.Append(Epoch, 100m);
        store.Append(Epoch.AddDays(1), 200m);
        store.GetRange(Epoch.AddDays(1), Epoch.AddDays(2)).Select(row => row.Value).Should().Equal(200m, 300m);
        var first = store.GetFirst();
        first.Should().NotBeNull();
        first.Value.Value.Should().Be(300m);
        var latest = store.GetLatest();
        latest.Should().NotBeNull();
        latest.Value.Value.Should().Be(200m);
        store.Flush();
        store.GetRange(Epoch.AddDays(1), Epoch.AddDays(2)).Select(row => row.Value).Should().Equal(200m);
        store.TryGetValue(0, out var value).Should().BeTrue();
        value.Should().Be(300m);
    }

    [Fact]
    public void LegacyDuplicateDateHistory_ShouldBeSharedAndMultiplyOnLaterCompaction()
    {
        using var store = CreateStore();
        store.Append(Epoch, 100m);
        store.Append(Epoch, 200m);
        var revision = new RevisionEntry(Epoch, Epoch.AddDays(1), embargoDate: null, RevisionKinds.None, 210m);
        store.AddRevision(1, in revision);
        store.Flush();
        store.GetRevisions(0).Should().ContainSingle();
        store.GetRevisions(1).Should().ContainSingle();
        store.Append(Epoch.AddDays(2), 300m);
        store.Flush();
        store.GetRevisions(0).Should().HaveCount(2);
        store.GetRevisions(1).Should().HaveCount(2);
    }

    [Fact]
    public void LegacyEqualTimestampRevisionOrder_ShouldDependOnFlushBoundaries()
    {
        using var store = CreateStore();
        store.Append(Epoch, 100m);
        var first = new RevisionEntry(Epoch, Epoch.AddDays(1), embargoDate: null, RevisionKinds.None, 150m);
        store.AddRevision(0, in first);
        store.Flush();
        var second = new RevisionEntry(Epoch, Epoch.AddDays(1), embargoDate: null, RevisionKinds.None, 200m);
        store.AddRevision(0, in second);
        store.GetRevisions(0).Select(revision => revision.Value).Should().Equal(200m, 150m);
        store.Flush();
        store.GetRevisions(0).Select(revision => revision.Value).Should().Equal(200m, 150m);

        using var uninterrupted = CreateStore("uninterrupted");
        uninterrupted.Append(Epoch, 100m);
        uninterrupted.AddRevision(0, in first);
        uninterrupted.AddRevision(0, in second);
        uninterrupted.GetRevisions(0).Select(revision => revision.Value).Should().Equal(150m, 200m);
        uninterrupted.Flush();
        uninterrupted.GetRevisions(0).Select(revision => revision.Value).Should().Equal(150m, 200m);
    }

    public void Dispose()
    {
        Directory.Delete(_directory, recursive: true);
    }

    private TimeSeriesStore CreateStore(string name = "store")
    {
        return new TimeSeriesStore(
            Path.Combine(_directory, name),
            new TimeSeriesOptions { EnableBackgroundCompaction = false, CompactOnClose = false, WalSyncOnWrite = false });
    }
}

#pragma warning restore SCS0018, SEC0116
