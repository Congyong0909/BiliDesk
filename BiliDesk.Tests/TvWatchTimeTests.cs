using BiliDesk.Views.TV;

namespace BiliDesk.Tests;

public class TvWatchTimeTests
{
    [Fact]
    public void CountsTwoMinutesOfPlaybackEvenAtDoubleSpeed()
    {
        var watchTime = new TvWatchTime();
        for (var tick = 0; tick < 120_000; tick += 500)
            Assert.False(watchTime.Observe(tick, 400_000 + tick * 2, 2));
        Assert.True(watchTime.Observe(120_000, 640_000, 2));
    }

    [Fact]
    public void StallsAndSeeksDoNotAddWatchTime()
    {
        var watchTime = new TvWatchTime();
        watchTime.Observe(0, 0, 1);
        for (var tick = 500; tick <= 60_000; tick += 500)
            Assert.False(watchTime.Observe(tick, tick, 1));
        Assert.False(watchTime.Observe(60_500, 300_000, 1));
        Assert.False(watchTime.Observe(61_000, 300_000, 1));
        watchTime.Break();
        for (var tick = 125_000; tick < 185_000; tick += 500)
            Assert.False(watchTime.Observe(tick, 300_000 + tick - 125_000, 1));
        Assert.True(watchTime.Observe(185_000, 360_000, 1));
    }
}
