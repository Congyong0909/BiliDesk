using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BiliDesk.Models;
using BiliDesk.Services;

namespace BiliDesk.Views.TV;

internal sealed class TvLiveRecommendations
{
    private const int PageSize = 20;
    private readonly Func<int, LiveListOrder, Task<(bool Ok, string? Error, List<VideoItem>? Items)>> _getPage;
    private int _page;

    internal TvLiveRecommendations() : this((page, order) => Svc.Api.GetLiveListAsync(page, order: order)) { }

    internal TvLiveRecommendations(Func<int, LiveListOrder, Task<(bool, string?, List<VideoItem>?)>> getPage)
        => _getPage = getPage;

    internal IReadOnlyList<VideoItem> Rooms { get; private set; } = Array.Empty<VideoItem>();
    internal LiveListOrder Order { get; private set; } = LiveListOrder.Popular;
    internal bool HasMore { get; private set; }
    internal string? Error { get; private set; }
    internal (LiveListOrder Order, bool LoadMore)? Retry { get; private set; }

    internal async Task LoadAsync(LiveListOrder order, bool loadMore = false)
    {
        if (loadMore && (!HasMore || order != Order)) return;
        int page = loadMore ? _page + 1 : 1;
        var (ok, error, items) = await _getPage(page, order);
        if (!ok || items == null || (!loadMore && items.Count == 0))
        {
            string label = order == LiveListOrder.Latest ? "最新开播" : "人气直播";
            Error = $"{label}暂时无法加载，可重试。{error}";
            Retry = (order, loadMore);
            return;
        }

        Rooms = UniqueRooms(loadMore ? Rooms.Concat(items) : items).ToArray();
        HasMore = items.Count >= PageSize;
        Order = order;
        _page = page;
        Error = null;
        Retry = null;
    }

    internal static IEnumerable<VideoItem> UniqueRooms(IEnumerable<VideoItem> rooms) =>
        rooms.Where(room => room.RoomId > 0).DistinctBy(room => room.RoomId);

    internal IEnumerable<VideoItem> Excluding(IEnumerable<VideoItem> followedRooms)
    {
        var followedIds = followedRooms.Select(room => room.RoomId).ToHashSet();
        return Rooms.Where(room => !followedIds.Contains(room.RoomId));
    }
}
