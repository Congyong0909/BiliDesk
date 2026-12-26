using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BiliDesk.Models;
using BiliDesk.Views.TV;
using Xunit;

namespace BiliDesk.Tests;

public class TvLiveRecommendationsTests
{
    [Fact]
    public async Task OrderChangeRestartsAtPageOneAndPaginationUsesTheNewOrder()
    {
        var requests = new List<(int Page, LiveListOrder Order)>();
        var feed = new TvLiveRecommendations((page, order) =>
        {
            requests.Add((page, order));
            int first = order == LiveListOrder.Popular ? 1 : page == 1 ? 21 : 40;
            return Page(first);
        });

        await feed.LoadAsync(LiveListOrder.Popular);
        await feed.LoadAsync(LiveListOrder.Latest);
        await feed.LoadAsync(feed.Order, loadMore: true);

        Assert.Equal(new[] { (1, LiveListOrder.Popular), (1, LiveListOrder.Latest), (2, LiveListOrder.Latest) }, requests);
        Assert.Equal(Enumerable.Range(21, 39).Select(id => (long)id), feed.Rooms.Select(room => room.RoomId));
    }

    [Fact]
    public async Task FailedOrderChangePreservesTheDisplayedRoomsAndSelectedOrder()
    {
        var feed = new TvLiveRecommendations((_, order) => order == LiveListOrder.Popular ? Page(1) : Failed());
        await feed.LoadAsync(LiveListOrder.Popular);
        var displayed = feed.Rooms;

        await feed.LoadAsync(LiveListOrder.Latest);

        Assert.Same(displayed, feed.Rooms);
        Assert.Equal(LiveListOrder.Popular, feed.Order);
        Assert.Equal((LiveListOrder.Latest, false), feed.Retry);
        Assert.True(feed.HasMore);
    }

    [Fact]
    public async Task FailedPaginationRetriesTheSamePageAndExcludesFollowedRooms()
    {
        var requests = new List<int>();
        var feed = new TvLiveRecommendations((page, _) =>
        {
            requests.Add(page);
            return requests.Count == 2 ? Failed() : Page(page == 1 ? 1 : 20, page == 1 ? 20 : 2);
        });
        await feed.LoadAsync(LiveListOrder.Popular);
        await feed.LoadAsync(feed.Order, loadMore: true);
        Assert.Equal((LiveListOrder.Popular, true), feed.Retry);
        Assert.Equal(20, feed.Rooms.Count);

        await feed.LoadAsync(feed.Order, loadMore: true);
        var followed = TvLiveRecommendations.UniqueRooms(new[] { new VideoItem { RoomId = 2 },
            new VideoItem { RoomId = 2 }, new VideoItem { RoomId = 21 }, new VideoItem() }).ToArray();

        Assert.Equal(new[] { 1, 2, 2 }, requests);
        Assert.Equal(new long[] { 2, 21 }, followed.Select(room => room.RoomId));
        Assert.Equal(19, feed.Excluding(followed).Count());
        Assert.DoesNotContain(feed.Excluding(followed), room => room.RoomId is 2 or 21);
        Assert.False(feed.HasMore);
        Assert.Null(feed.Retry);
    }

    private static Task<(bool, string?, List<VideoItem>?)> Page(int first, int count = 20) =>
        Task.FromResult<(bool, string?, List<VideoItem>?)>((true, null,
            Enumerable.Range(first, count).Select(id => new VideoItem { RoomId = id }).ToList()));

    private static Task<(bool, string?, List<VideoItem>?)> Failed() =>
        Task.FromResult<(bool, string?, List<VideoItem>?)>((false, "请求失败", null));
}
