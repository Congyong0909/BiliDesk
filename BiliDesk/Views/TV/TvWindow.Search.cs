using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using BiliDesk.Helpers;
using BiliDesk.Models;

namespace BiliDesk.Views.TV;

internal partial class TvWindow
{
    private sealed class CreatorPage(SearchUserItem user)
    {
        internal SearchUserItem User { get; } = user;
        internal SpaceInfo? Info { get; set; }
        internal bool ShowCollections { get; init; }
        internal SpaceCollectionItem? Collection { get; init; }
        internal IReadOnlyList<SpaceCollectionItem> Collections { get; set; } = Array.Empty<SpaceCollectionItem>();
        internal IReadOnlyList<VideoItem> Videos { get; set; } = Array.Empty<VideoItem>();
        internal int Page { get; set; }
        internal bool HasMore { get; set; }
        internal bool RetryNextPage { get; set; }
        internal string Error { get; set; } = "";
    }

    private CreatorPage? _creator;
    private readonly Stack<(CreatorPage? Page, Bookmark Bookmark)> _creatorHistory = new();

    private void RenderSearchKinds()
    {
        SearchKinds.Children.Clear();
        foreach (var (kind, label) in new[] { (ContentKind.Video, "视频"), (ContentKind.Bangumi, "番剧影视"), (ContentKind.User, "UP 主") })
        {
            var button = AddButton(SearchKinds, label, () => _search.Kind == kind ? Task.CompletedTask
                : LoadAsync(() => _search.ChangeKindAsync(kind), () => _cardButtons.FirstOrDefault()
                    ?? (UIElement?)SearchKinds.Children.OfType<Button>().FirstOrDefault(item => (ContentKind)item.Tag == kind)));
            button.Tag = kind;
            if (_search.Kind == kind) button.FontWeight = FontWeights.Bold;
        }
    }

    private Task OpenCreatorAsync(SearchUserItem user, int index)
    {
        var bookmark = new Bookmark(((Card)_cardButtons[index].Content).Id, index, ContentScroll.VerticalOffset);
        return OpenCreatorAsync(user, bookmark);
    }

    private void RenderCreatorActions(CreatorPage creator)
    {
        AddButton(Choices, "返回上一页", () => { CloseCreator(); return Task.CompletedTask; });
        if (creator.Collection != null) return;
        AddButton(Choices, creator.ShowCollections ? "全部投稿" : "合集和系列", () =>
        {
            if (_loading) return Task.CompletedTask;
            _creator = new CreatorPage(creator.User) { Info = creator.Info, ShowCollections = !creator.ShowCollections };
            ContentScroll.ScrollToTop();
            return LoadAsync(() => LoadCreatorAsync(reset: true), () => _cardButtons.FirstOrDefault());
        });
    }

    private Task OpenCollectionAsync(SpaceCollectionItem collection, int index)
    {
        if (_loading || _creator == null) return Task.CompletedTask;
        var bookmark = new Bookmark(((Card)_cardButtons[index].Content).Id, index, ContentScroll.VerticalOffset);
        _creatorHistory.Push((_creator, bookmark));
        _creator = new CreatorPage(_creator.User) { Info = _creator.Info, Collection = collection };
        ContentScroll.ScrollToTop();
        return LoadAsync(() => LoadCreatorAsync(reset: true), () => _cardButtons.FirstOrDefault());
    }

    private Task OpenCreatorAsync(SearchUserItem user, Bookmark bookmark)
    {
        if (_closed || _loading || ActivePlayer) return Task.CompletedTask;
        if (_creator?.User.Mid == user.Mid)
        {
            RestoreBookmark(bookmark);
            return Task.CompletedTask;
        }

        _creatorHistory.Push((_creator, bookmark));
        _creator = new CreatorPage(user);
        ContentScroll.ScrollToTop();
        RenderSection();
        _ = LoadCreatorInfoAsync(_creator);
        return LoadAsync(() => LoadCreatorAsync(reset: true), () => _cardButtons.FirstOrDefault());
    }

    private async Task LoadCreatorInfoAsync(CreatorPage creator)
    {
        try
        {
            var (ok, _, info) = await Svc.Api.GetSpaceInfoAsync(creator.User.Mid);
            if (!ok || info == null || _closed) return;
            creator.Info = info;
            if (ReferenceEquals(_creator, creator)) RenderCreatorHeader();
        }
        catch (Exception ex) { App.ReportError(ex); }
    }

    private void RenderCreatorHeader()
    {
        CreatorHeader.Visibility = _creator == null ? Visibility.Collapsed : Visibility.Visible;
        if (_creator is not { } creator) return;
        var user = creator.User;
        var info = creator.Info;
        SectionTitle.Text = !string.IsNullOrWhiteSpace(info?.Name) ? info.Name
            : !string.IsNullOrWhiteSpace(user.Name) ? user.Name : $"UP 主 {user.Mid}";
        if (creator.Collection != null) SectionTitle.Text += $" · {creator.Collection.DisplayTitle}";
        var face = !string.IsNullOrWhiteSpace(info?.Face) ? info.Face : user.Face;
        Cover.SetSource(CreatorAvatar, face);
        CreatorAvatar.Visibility = string.IsNullOrWhiteSpace(face) ? Visibility.Collapsed : Visibility.Visible;
        long followers = info?.Follower > 0 ? info.Follower : user.Fans;
        long videos = info?.VideoCount > 0 ? info.VideoCount : user.Videos;
        var facts = new List<string>();
        if (followers > 0) facts.Add($"{VideoItem.FormatCount(followers)} 粉丝");
        if (videos > 0) facts.Add($"{VideoItem.FormatCount(videos)} 投稿");
        CreatorFacts.Text = string.Join(" · ", facts);
        CreatorFacts.Visibility = facts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        CreatorSign.Text = !string.IsNullOrWhiteSpace(info?.Sign) ? info.Sign : user.Sign;
        CreatorSign.Visibility = string.IsNullOrWhiteSpace(CreatorSign.Text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private async Task LoadCreatorAsync(bool reset)
    {
        if (_creator is not { } creator) return;
        int pageSize = creator.ShowCollections ? 20 : 30;
        int page = reset ? 1 : creator.Page + 1;
        if (creator.ShowCollections)
        {
            var result = await Svc.Api.GetSpaceCollectionsAsync(creator.User.Mid, page, pageSize);
            creator.Error = result.ok ? "" : result.err ?? "合集加载失败。";
            creator.RetryNextPage = !result.ok && !reset;
            if (!result.ok || result.items == null) return;
            var previousItems = reset ? Array.Empty<SpaceCollectionItem>() : creator.Collections;
            creator.Collections = previousItems.Concat(result.items).Where(item => item.Id > 0)
                .DistinctBy(item => (item.Kind, item.Id)).ToArray();
            creator.Page = page;
            creator.HasMore = result.total > 0 ? page * pageSize < result.total
                : result.items.Count == pageSize && creator.Collections.Count > previousItems.Count;
            return;
        }
        bool ok;
        string? error;
        List<VideoItem>? videos;
        int total;
        if (creator.Collection is { } collection)
        {
            (ok, error, videos, total) = await Svc.Api.GetCollectionVideosAsync(creator.User.Mid, collection.Kind, collection.Id, page, pageSize);
        }
        else
        {
            (ok, error, videos, total, _) = await Svc.Api.GetSpaceVideosAsync(creator.User.Mid, page, pageSize);
        }
        creator.Error = ok ? "" : error ?? "视频加载失败。";
        creator.RetryNextPage = !ok && !reset;
        if (!ok || videos == null) return;

        var previous = reset ? Array.Empty<VideoItem>() : creator.Videos;
        foreach (var video in videos)
            if (string.IsNullOrWhiteSpace(video.Author)) video.Author = creator.Info?.Name ?? creator.User.Name;
        var merged = previous.Concat(videos.Where(item => !string.IsNullOrEmpty(item.Bvid)));
        if (creator.Collection == null) merged = merged.OrderByDescending(item => item.Pubdate);
        creator.Videos = merged.DistinctBy(item => item.Bvid, StringComparer.Ordinal).ToArray();
        creator.Page = page;
        creator.HasMore = total > 0 ? page * pageSize < total
            : videos.Count == pageSize && creator.Videos.Count > previous.Count;
    }

    private void CloseCreator()
    {
        if (_loading || _creator == null || !_creatorHistory.TryPop(out var origin)) return;
        _creator = origin.Page;
        RenderSection();
        RestoreBookmark(origin.Bookmark);
    }
}
