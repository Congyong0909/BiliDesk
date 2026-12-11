using System;

namespace BiliDesk.Views.TV;

internal sealed class TvWatchTime
{
    private const long AutoLikeAfterMs = 120_000;
    private long _watchedMs;
    private long _lastTick = -1;
    private long _lastPosition;

    internal void Break() => _lastTick = -1;

    internal bool Observe(long tick, long position, double rate)
    {
        if (_lastTick >= 0)
        {
            long elapsed = tick - _lastTick;
            long advance = position - _lastPosition;
            if (elapsed is > 0 and <= 1500 && advance > 0 && advance <= elapsed * Math.Max(1, rate) + 750)
                _watchedMs += elapsed;
        }
        _lastTick = tick;
        _lastPosition = position;
        return _watchedMs >= AutoLikeAfterMs;
    }
}
