using BiliDesk.Services;
using Xunit;

namespace BiliDesk.Tests;

public class SeekLandingActivityTests
{
    [Fact]
    public void RecoversOnlyAfterTwelveSecondsWithoutInputOrPictureActivity()
    {
        var activity = new SeekLandingActivity();

        Assert.False(activity.Observe(1_000, 10, 20, 30));
        Assert.False(activity.ShouldSample(1_999));
        Assert.True(activity.ShouldSample(2_000));
        Assert.False(activity.Observe(12_999, 10, 20, 30));
        Assert.True(activity.Observe(13_000, 10, 20, 30));
    }

    [Fact]
    public void IncomingDataOrANewFrameRestartsTheIdleWindow()
    {
        var activity = new SeekLandingActivity();

        Assert.False(activity.Observe(1_000, 10, 20, 30));
        Assert.False(activity.Observe(12_000, 11, 20, 30));
        Assert.False(activity.Observe(23_000, 11, 21, 30));
        Assert.False(activity.Observe(34_000, 11, 21, 31));
        Assert.False(activity.Observe(45_000, 11, 21, 31));
        Assert.True(activity.Observe(46_000, 11, 21, 31));
    }

    [Fact]
    public void UnavailableStatisticsDoNotTriggerEarlyRecovery()
    {
        var activity = new SeekLandingActivity();

        Assert.False(activity.Observe(1_000, 10, 20, 30));
        Assert.False(activity.Observe(13_000, 0, 0, 0));
        Assert.False(activity.Observe(25_000, 10, 20, 30));
    }
}
