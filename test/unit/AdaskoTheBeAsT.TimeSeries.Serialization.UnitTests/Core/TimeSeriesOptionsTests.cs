using System;
using AwesomeAssertions;
using Xunit;

namespace AdaskoTheBeAsT.TimeSeries.Serialization.UnitTests.Core;

public sealed class TimeSeriesOptionsTests
{
    [Fact]
    public void Default_ShouldHaveExpectedDurabilityAndMemTableSettings()
    {
        var options = TimeSeriesOptions.Default;

        options.WalSyncOnWrite.Should().BeTrue();
        options.WalDurabilityOptions.FlushPolicy.Should().Be(FlushPolicy.EveryWrite);
        options.WalIntegrityOptions.EnableChecksums.Should().BeTrue();
        options.MemTableFlushThresholdBytes.Should().Be(4 * 1024 * 1024);
        options.MemTableMaxEntries.Should().Be(10_000);
    }

    [Fact]
    public void HighThroughput_ShouldDisableSyncAndUseLargeThresholds()
    {
        var options = TimeSeriesOptions.HighThroughput;

        options.WalSyncOnWrite.Should().BeFalse();
        options.WalDurabilityOptions.FlushPolicy.Should().Be(FlushPolicy.None);
        options.MemTableFlushThresholdBytes.Should().Be(16 * 1024 * 1024);
        options.MemTableMaxEntries.Should().Be(50_000);
    }

    [Fact]
    public void HighDurability_ShouldEnableSyncAndTightThresholds()
    {
        var options = TimeSeriesOptions.HighDurability;

        options.WalSyncOnWrite.Should().BeTrue();
        options.WalDurabilityOptions.FlushPolicy.Should().Be(FlushPolicy.EveryWrite);
        options.MemTableFlushThresholdBytes.Should().Be(1024 * 1024);
        options.MemTableMaxEntries.Should().Be(1_000);
        options.CompactOnClose.Should().BeTrue();
    }
}
