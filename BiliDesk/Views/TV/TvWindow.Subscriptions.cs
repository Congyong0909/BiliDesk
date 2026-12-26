using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using BiliDesk.Models;

namespace BiliDesk.Views.TV;

internal partial class TvWindow
{
    private sealed record EpisodePage(BangumiPlaylist Playlist, Bookmark Parent, int Offset = 0);
    private const int EpisodePageSize = 40;
    private EpisodePage? _episodes;
    private IReadOnlyList<BangumiItem> _subscriptions = Array.Empty<BangumiItem>();
    private bool _teleplay;
    private long _subscriptionAccount;
    private int _subscriptionPage;
    private bool _moreSubscriptions;
    private string? _subscriptionError;

    private static IEnumerable<Card> SeasonCards(IEnumerable<BangumiItem> items) =>
        items.Where(item => item.SeasonId > 0).DistinctBy(item => item.SeasonId)
            .Select(item => new Card(null, null, Season: item));

    private static long SubscriptionAccount => Svc.Session.HasLogin &&
        long.TryParse(Svc.Session.Current.DedeUserID, out long mid) ? mid : 0;

    private async Task LoadSubscriptionsAsync(bool reset)
    {
        const int pageSize = 20;
        long mid = SubscriptionAccount;
        _subscriptionError = null;
        if (reset || _subscriptionAccount != mid)
        {
            _subscriptionAccount = mid;
            _subscriptions = Array.Empty<BangumiItem>();
            _subscriptionPage = 0;
            _moreSubscriptions = false;
        }
        if (mid == 0) return;

        int page = _subscriptionPage + 1;
        var (ok, error, items, total) = await Svc.Api.GetMyBangumiPageAsync(mid, _teleplay ? 2 : 1, page, pageSize);
        if (_closed || mid != SubscriptionAccount) return;
        if (!ok || items == null)
        {
            _subscriptionError = error ?? "加载订阅失败。";
            return;
        }
        _subscriptions = _subscriptions.Concat(items).Where(item => item.SeasonId > 0)
            .DistinctBy(item => item.SeasonId).ToArray();
        _subscriptionPage = page;
        _moreSubscriptions = total > 0 ? page * pageSize < total : items.Count == pageSize;
    }

    private Task SelectSubscriptionsAsync(bool teleplay)
    {
        if (_loading) return Task.CompletedTask;
        _teleplay = teleplay;
        ContentScroll.ScrollToTop();
        return LoadAsync(() => LoadSubscriptionsAsync(reset: true), () => _cardButtons.FirstOrDefault());
    }

    private void RenderSubscriptions()
    {
        var anime = AddButton(Choices, "我的追番", () => SelectSubscriptionsAsync(false));
        var drama = AddButton(Choices, "我的追剧", () => SelectSubscriptionsAsync(true));
        (_teleplay ? drama : anime).FontWeight = FontWeights.Bold;
        if (SubscriptionAccount == 0 || _subscriptionAccount != SubscriptionAccount)
        {
            RenderCards(Array.Empty<Card>());
            Status.Text = "登录后查看追番和追剧。";
            AddButton(Choices, "扫码登录", LoginAsync);
        }
        else
        {
            RenderCards(SeasonCards(_subscriptions));
            Status.Text = _subscriptionError ?? (_subscriptions.Count == 0
                ? (_teleplay ? "还没有追剧。" : "还没有追番。") : "");
            if (_subscriptionError != null) AddButton(Actions, "重试", LoadMoreAsync);
            else if (_moreSubscriptions) AddButton(Actions, "加载更多", LoadMoreAsync);
            AddButton(Actions, "刷新", () => SelectSubscriptionsAsync(_teleplay));
        }
        UpdateActionsVisibility();
    }

    private Task OpenSeasonAsync(BangumiItem item, int index)
    {
        var parent = new Bookmark(((Card)_cardButtons[index].Content).Id, index, ContentScroll.VerticalOffset);
        return LoadAsync(async () =>
        {
            var (ok, error, detail) = await Svc.Api.GetBangumiDetailAsync(item.SeasonId);
            if (!ok || detail == null || detail.Episodes.Count == 0)
            {
                ShowNotice(error ?? "暂无可播放的正片。");
                return;
            }
            var playlist = new BangumiPlaylist
            {
                SeasonId = item.SeasonId,
                Title = string.IsNullOrWhiteSpace(detail.Title) ? item.Title : detail.Title,
                Episodes = detail.Episodes.ToList()
            };
            _episodes = new EpisodePage(playlist, parent);
            ContentScroll.ScrollToTop();
        }, () => _episodes != null ? _cardButtons.FirstOrDefault() : _cardButtons.ElementAtOrDefault(index));
    }

    private void RenderEpisodes(EpisodePage page)
    {
        var playlist = page.Playlist;
        AddButton(Choices, "返回上一页", () => { CloseEpisodes(); return Task.CompletedTask; });
        Status.Text = $"{playlist.Title} · 共 {playlist.Episodes.Count} 集";
        if (playlist.Episodes.Count > EpisodePageSize)
        {
            for (int start = 0; start < playlist.Episodes.Count; start += EpisodePageSize)
            {
                int offset = start;
                int end = Math.Min(offset + EpisodePageSize, playlist.Episodes.Count);
                var range = AddButton(Choices, $"{offset + 1}–{end}", () =>
                {
                    _episodes = page with { Offset = offset };
                    ContentScroll.ScrollToTop();
                    RenderSection();
                    if (_cardButtons.Count > 0) FocusElement(_cardButtons[0]);
                    return Task.CompletedTask;
                });
                if (offset == page.Offset) range.FontWeight = FontWeights.Bold;
            }
        }
        RenderCards(playlist.Episodes.Skip(page.Offset).Take(EpisodePageSize).Select(ep => new Card(new VideoItem
        {
            Bvid = ep.Bvid, Aid = ep.Aid, Cover = ep.Cover, Duration = ep.Duration,
            Title = string.IsNullOrWhiteSpace(ep.DisplayTitle) ? playlist.Title : ep.DisplayTitle,
            Author = playlist.Title
        }, null)));
        UpdateActionsVisibility();
    }

    private void CloseEpisodes()
    {
        if (_loading || _episodes == null) return;
        var bookmark = _episodes.Parent;
        _episodes = null;
        RenderSection();
        RestoreBookmark(bookmark);
    }
}
