using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using BiliDesk.Models;

namespace BiliDesk.Views.TV;

internal partial class TvWindow
{
    private readonly TvLiveRecommendations _liveRecommendations = new();
    private IReadOnlyList<VideoItem> _followedLive = Array.Empty<VideoItem>();
    private string? _liveAccount;
    private string? _followedLiveError;
    private bool _followedLivePending;
    private bool _allFollowedLive;
    private int _followedLiveGeneration;

    private bool IsLiveList => _section == Section.Live && _creator == null;

    private bool SyncLiveAccount()
    {
        var session = Svc.Session.Current;
        string? account = string.IsNullOrEmpty(session.SessData) ? null : session.DedeUserID ?? "";
        if (account == _liveAccount) return false;
        _liveAccount = account;
        _followedLive = Array.Empty<VideoItem>();
        _followedLiveError = null;
        _followedLivePending = account != null;
        _allFollowedLive = false;
        _followedLiveGeneration++;
        return true;
    }

    private void OnLiveSessionChanged() => Dispatcher.InvokeAsync(() =>
    {
        if (_closed || !SyncLiveAccount() || !IsLiveList) return;
        if (!_loading) RenderLivePreservingCardFocus();
        _ = LoadAndRenderFollowedLiveAsync();
    });

    private Task ReloadLiveAsync()
    {
        _ = LoadAndRenderFollowedLiveAsync();
        return _liveRecommendations.LoadAsync(_liveRecommendations.Order);
    }

    private async Task LoadAndRenderFollowedLiveAsync()
    {
        await LoadFollowedLiveAsync();
        if (!_closed && IsLiveList && !_loading) RenderLivePreservingCardFocus();
    }

    private async Task LoadFollowedLiveAsync()
    {
        SyncLiveAccount();
        if (_liveAccount == null) return;
        int generation = ++_followedLiveGeneration;
        _followedLivePending = true;
        var (ok, error, rooms) = await Svc.Api.GetFollowingLiveAsync();
        SyncLiveAccount();
        if (_closed || generation != _followedLiveGeneration) return;
        _followedLivePending = false;
        _followedLiveError = ok ? null : error ?? "关注直播加载失败。";
        if (ok) _followedLive = TvLiveRecommendations.UniqueRooms(rooms ?? new List<VideoItem>()).ToArray();
    }

    private void RenderLiveSection()
    {
        SyncLiveAccount();
        FollowedLiveActions.Children.Clear();
        LiveOrderButtons.Children.Clear();
        FollowedLiveStatus.Text = _liveAccount == null ? "扫码登录后查看关注的主播。"
            : _followedLivePending ? "正在加载关注直播…"
            : _followedLiveError ?? (_followedLive.Count == 0 ? "当前没有关注的主播开播。" : "");
        FollowedLiveStatus.Visibility = FollowedLiveStatus.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_liveAccount == null) AddButton(FollowedLiveActions, "扫码登录", LoginAsync);
        else if (_followedLiveError != null)
            AddButton(FollowedLiveActions, "重试关注直播", () => LoadAsync(LoadFollowedLiveAsync, () => FirstContent()));
        if (_followedLive.Count > _columns)
            AddButton(FollowedLiveActions, _allFollowedLive ? "收起" : "查看全部", ToggleFollowedLiveAsync);
        FollowedLiveActions.Visibility = FollowedLiveActions.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (var (order, label) in new[] { (LiveListOrder.Popular, "人气"), (LiveListOrder.Latest, "最新开播") })
        {
            var button = AddButton(LiveOrderButtons, label, () => ChangeLiveOrderAsync(order));
            button.Tag = order;
            if (order != _liveRecommendations.Order) continue;
            button.FontWeight = FontWeights.SemiBold;
            button.SetResourceReference(Control.BackgroundProperty, "TvLiveFollowedBackground");
            AutomationProperties.SetItemStatus(button, "当前排序");
        }

        var recommended = _liveRecommendations.Excluding(_followedLive).ToArray();
        RenderCards((_allFollowedLive ? _followedLive : _followedLive.Take(_columns))
            .Select(room => new Card(room, null, FollowedLive: true))
            .Concat(recommended.Select(room => new Card(room, null))));
        Status.Text = _liveRecommendations.Error ?? (recommended.Length == 0 ? "暂无推荐直播。" : "");
        if (_liveRecommendations.Retry is { } retry)
        {
            AddButton(LiveOrderButtons, "重试推荐", () => retry.LoadMore ? LoadMoreAsync() : ChangeLiveOrderAsync(retry.Order));
        }
        if (_liveRecommendations.HasMore) AddButton(Actions, "加载更多", LoadMoreAsync);
        AddButton(Actions, "刷新", RefreshAsync);
        UpdateActionsVisibility();
    }

    private Task ChangeLiveOrderAsync(LiveListOrder order) => LoadAsync(
        () => _liveRecommendations.LoadAsync(order),
        () => LiveOrderButtons.Children.OfType<Button>().FirstOrDefault(button => Equals(button.Tag, order)));

    private Task ToggleFollowedLiveAsync()
    {
        if (_loading) return Task.CompletedTask;
        _allFollowedLive = !_allFollowedLive;
        RenderSection();
        UIElement? target = _allFollowedLive && _followedLive.Count > _columns
            ? _cardButtons[_columns]
            : FollowedLiveActions.Children.OfType<Button>().LastOrDefault() ?? FirstContent();
        if (target != null) FocusElement(target);
        return Task.CompletedTask;
    }

    private void RenderLivePreservingCardFocus()
    {
        var selected = Keyboard.FocusedElement as Button;
        var bookmark = selected is { Tag: int index, Content: Card card }
            ? new Bookmark(card.Id, index, ContentScroll.VerticalOffset) : null;
        RenderSection();
        if (!IsActive || PromptLayer.IsVisible || selected == null) return;
        if (bookmark != null) RestoreBookmark(bookmark);
        else if (!selected.IsVisible && FirstContent() is { } first) FocusElement(first);
    }

    private void OnContentScrollSizeChanged(object sender, SizeChangedEventArgs args)
    {
        int oldColumns = _columns;
        SizeCards();
        if (oldColumns != _columns && IsLiveList && LiveSections.IsVisible && !_allFollowedLive && !_loading)
            RenderLivePreservingCardFocus();
    }

    private IEnumerable<Button[]> LiveFocusRows()
    {
        foreach (var row in FollowedLiveCards.Children.OfType<Button>().Chunk(_columns)) yield return row;
        if (FollowedLiveActions.Children.Count > 0) yield return FollowedLiveActions.Children.OfType<Button>().ToArray();
        if (LiveOrderButtons.Children.Count > 0) yield return LiveOrderButtons.Children.OfType<Button>().ToArray();
        foreach (var row in Cards.Children.OfType<Button>().Chunk(_columns)) yield return row;
    }

    private bool HandleLiveNavigation(UIElement current, Key key)
    {
        if (current is not Button button) return false;
        if (_navigation.Values.Contains(button)) return false;
        var rows = LiveFocusRows().ToArray();
        if (Actions.Children.Contains(button))
        {
            if (key != Key.Up || rows.Length == 0) return false;
            FocusElement(rows[^1][^1]);
            return true;
        }

        int rowIndex = Array.FindIndex(rows, row => row.Contains(button));
        if (rowIndex < 0) return false;
        int column = Array.IndexOf(rows[rowIndex], button);
        if (key is Key.Left or Key.Right)
        {
            int next = column + (key == Key.Left ? -1 : 1);
            if (next >= 0 && next < rows[rowIndex].Length) FocusElement(rows[rowIndex][next]);
        }
        else
        {
            int next = rowIndex + (key == Key.Up ? -1 : 1);
            if (next < 0) FocusElement(_navigation[Section.Live]);
            else if (next >= rows.Length) FocusFooter();
            else FocusElement(rows[next][Math.Min(column, rows[next].Length - 1)]);
        }
        return true;
    }
}
