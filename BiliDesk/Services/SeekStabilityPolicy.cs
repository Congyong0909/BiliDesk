using System.Collections.Generic;

namespace BiliDesk.Services;

/// <summary>
/// 沿用上游 v2.0.2 的滑动窗口，在密集跳转时重建 DASH 输入，重新同步音视频时钟。
/// </summary>
public sealed class SeekStabilityPolicy
{
    /// <summary>统计窗口(毫秒): 12 秒内的连续原地跳转才视为"频繁"。</summary>
    public const long BurstWindowMs = 12_000;

    /// <summary>窗口内已原地跳转这么多次后, 下一次跳转改用重建 input。</summary>
    public const int InPlaceSeeksBeforeRebuild = 4;

    private readonly List<long> _inPlaceAt = new();

    /// <summary>窗口内已经原地 seek 过几次(诊断/单测用)。</summary>
    public int InPlaceCount(long nowMs)
    {
        Prune(nowMs);
        return _inPlaceAt.Count;
    }

    /// <summary>下一次跳转是否应当重建一条全新 input, 而不是继续原地 seek。</summary>
    public bool ShouldRebuildFresh(long nowMs)
    {
        Prune(nowMs);
        return _inPlaceAt.Count >= InPlaceSeeksBeforeRebuild;
    }

    /// <summary>记一次"已经在当前 input 上原地 seek 过"。</summary>
    public void NoteInPlaceSeek(long nowMs)
    {
        Prune(nowMs);
        _inPlaceAt.Add(nowMs);
    }

    /// <summary>换片/重建后清空记录。</summary>
    public void Reset() => _inPlaceAt.Clear();

    private void Prune(long nowMs)
    {
        // TickCount64 单调递增, 不会回绕。只保留窗口内的记录。
        for (var i = _inPlaceAt.Count - 1; i >= 0; i--)
        {
            if (nowMs - _inPlaceAt[i] > BurstWindowMs) _inPlaceAt.RemoveAt(i);
        }
    }
}
