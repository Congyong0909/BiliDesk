using BiliDesk.Helpers;
using BiliDesk.Services;

namespace BiliDesk.Tests;

public class DanmakuLimitTests
{
    [Fact]
    public void DenseOpeningDoesNotCrowdOutLaterSegments()
    {
        var first = Enumerable.Range(0, 8_000).Select(i => new RawDanmaku(i / 25.0, $"开场 {i}", 1));
        var later = Enumerable.Range(0, 150).Select(i => new RawDanmaku(720 + i, $"后半段 {i}", 1));

        var limited = ApiClient.LimitDanmaku(first.Concat(later), 6000);

        Assert.Equal(6000, limited.Count);
        Assert.Equal(150, limited.Count(item => item.Time >= 720));
        Assert.Equal(869, limited[^1].Time);
        Assert.Equal(limited.OrderBy(item => item.Time).Select(item => item.Time), limited.Select(item => item.Time));
    }
}
