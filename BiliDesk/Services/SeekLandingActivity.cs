namespace BiliDesk.Services;

/// <summary>检测流已经接收跳转，但输入和画面长时间都没有进展的情况。</summary>
internal struct SeekLandingActivity
{
    internal const long IdleLimitMs = 12_000;
    private const long SampleIntervalMs = 1_000;
    private long _sampledAt;
    private long? _activityAt;
    private (int InputBytes, int DemuxBytes, int Pictures) _lastSample;

    internal bool ShouldSample(long now) => now - _sampledAt >= SampleIntervalMs;

    internal bool Observe(long now, int inputBytes, int demuxBytes, int pictures)
    {
        _sampledAt = now;
        // 没有有效统计时交给原有的等待上限，不能把全零误判为断流。
        if ((inputBytes <= 0 && demuxBytes <= 0) || pictures <= 0)
        {
            _activityAt = null;
            return false;
        }

        var sample = (inputBytes, demuxBytes, pictures);
        if (_activityAt == null || sample != _lastSample)
        {
            _lastSample = sample;
            _activityAt = now;
        }

        return now - _activityAt.Value >= IdleLimitMs;
    }
}
