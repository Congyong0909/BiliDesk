using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using BiliDesk.Helpers;
using BiliDesk.Models;
using BiliDesk.ViewModels;
using BiliDesk.Views.Windows;
using Screen = System.Windows.Forms.Screen;

namespace BiliDesk.Views.TV;

internal partial class TvWindow : Window
{
    private enum Section { Recommend, Popular, Live, Following, Subscriptions, History, Favorites, WatchLater, Search, Settings }

    // These upstream view models subscribe to application-wide events.
    private static readonly HomeViewModel _home = new();
    private static readonly SearchViewModel _search = new(useDesktopPreferences: false);
    private readonly HistoryViewModel _history = new();
    private readonly FavoritesViewModel _favorites = new();
    private readonly WatchLaterViewModel _watchLater = new();
    private readonly TvFollowing _following = new();
    private readonly Dictionary<Section, Button> _navigation = new();
    private readonly List<Button> _cardButtons = new();
    private readonly TvCursor _cursor;
    private Section _section;
    private int _columns = 4;
    private bool _loading;
    private bool _favoritesLoaded;
    private bool _historyLoaded;
    private bool _closed;
    private long _wrapAllowedAt;
    private Screen _screen;
    internal bool ActivePlayer { get; private set; }
    internal TvTheme Theme { get; }

    private sealed record Card(VideoItem? Video, SearchUserItem? User, double CoverHeight = 0, bool ShowDate = false,
        bool FollowedLive = false, BangumiItem? Season = null, SpaceCollectionItem? Collection = null)
    {
        internal string Id => Season != null ? $"season:{Season.SeasonId}"
            : Collection != null ? $"{Collection.Kind}:{Collection.Id}"
            : Video is { IsLive: true } room ? $"live:{room.RoomId}"
            : Video?.Bvid ?? User!.Mid.ToString(System.Globalization.CultureInfo.InvariantCulture);
        internal string Title => Video is { IsLive: true } live && string.IsNullOrWhiteSpace(live.Title)
            ? $"直播间 {live.RoomId}" : Video?.Title ?? Season?.Title ?? Collection?.DisplayTitle ?? User!.Name;
        public string DisplayTitle => Title;
        public string Cover => Video?.Cover ?? Season?.Cover ?? Collection?.Cover ?? "";
        public string Duration => Video?.Duration ?? Season?.SeasonTypeText ?? Collection?.CountText ?? "";
        public string Byline
        {
            get
            {
                if (Season != null) return string.IsNullOrWhiteSpace(Season.CardSubText) ? Season.Subtitle : Season.CardSubText;
                if (Video == null) return Collection?.PubDateShort ?? "";
                if (Video.IsLive && !string.IsNullOrWhiteSpace(Video.AreaName)) return $"{Video.Author} · {Video.AreaName}";
                if (!ShowDate || Video.Pubdate <= 0) return Video.Author;
                var date = VideoItem.FormatPubDateShort(Video.Pubdate);
                return string.IsNullOrWhiteSpace(Video.Author) ? date : $"{Video.Author} · {date}";
            }
        }
    }
    private sealed record Bookmark(string Id, int Index, double Offset);

    internal TvWindow(Screen screen)
    {
        _screen = screen;
        InitializeComponent();
        Theme = new TvTheme();
        Theme.Attach(this);
        Activated += (_, _) => Theme.Refresh();
        SearchBox.Text = _search.Keyword;
        foreach (var (section, label) in new[]
        {
            (Section.Recommend, "推荐"), (Section.Popular, "热门"), (Section.Live, "直播"),
            (Section.Following, "关注"), (Section.Subscriptions, "追番追剧"), (Section.History, "历史"),
            (Section.Favorites, "收藏"), (Section.WatchLater, "稍后再看"), (Section.Search, "搜索"), (Section.Settings, "设置")
        })
        {
            Button button = AddButton(Navigation, label, () => OpenSectionAsync(section));
            _navigation.Add(section, button);
        }
        SourceInitialized += (_, _) => TvDisplay.Place(this, _screen, fullscreen: true);
        ContentScroll.SizeChanged += OnContentScrollSizeChanged;
        ContentScroll.ScrollChanged += (_, _) => UpdateActionsVisibility();
        Loaded += OnLoaded;
        _cursor = new TvCursor(this);
        Svc.Session.Changed += OnLiveSessionChanged;
        Closed += (_, _) =>
        {
            _closed = true;
            Svc.Session.Changed -= OnLiveSessionChanged;
            _noticeTimer?.Stop();
            _cursor.Dispose();
            Theme.Dispose();
        };
        PreviewKeyDown += OnPreviewKeyDown;
        AddHandler(Mouse.PreviewMouseUpEvent, new MouseButtonEventHandler(OnPreviewMouseUp), handledEventsToo: true);
    }

    private async void OnLoaded(object sender, RoutedEventArgs args)
    {
        Loaded -= OnLoaded;
        _navigation[Section.Recommend].Focus();
        await OpenSectionAsync(Section.Recommend);
    }

    internal void ShowOn(Screen screen)
    {
        _screen = screen;
        if (!IsVisible) Show();
        TvDisplay.Place(this, screen, fullscreen: true);
        Activate();
    }

    private Button AddButton(Panel panel, string text, Func<Task> click)
    {
        var button = new Button { Content = text, Style = (Style)FindResource("TvButton") };
        button.Click += async (_, _) => await click();
        panel.Children.Add(button);
        return button;
    }

    private Task OpenSectionAsync(Section section)
    {
        if (_loading) return Task.CompletedTask;
        _creator = null;
        _episodes = null;
        _creatorHistory.Clear();
        RenderCreatorHeader();
        _section = section;
        foreach (var (key, button) in _navigation)
            button.FontWeight = key == section ? FontWeights.Bold : FontWeights.Normal;
        _navigation[section].Focus();
        ContentScroll.ScrollToTop();
        Choices.Children.Clear();
        Actions.Children.Clear();
        Actions.Visibility = Visibility.Collapsed;
        LiveSections.Visibility = Visibility.Collapsed;
        RenderCards(Enumerable.Empty<Card>());
        SearchPanel.Visibility = section == Section.Search ? Visibility.Visible : Visibility.Collapsed;
        return LoadAsync(async () =>
        {
            switch (section)
            {
                case Section.Recommend:
                    await _home.SwitchToRecommendAsync();
                    break;
                case Section.Popular:
                    await _home.SwitchToPopularAsync();
                    break;
                case Section.Live:
                    await ReloadLiveAsync();
                    break;
                case Section.Subscriptions:
                    await LoadSubscriptionsAsync(reset: true);
                    break;
                case Section.Following:
                    var session = Svc.Session.Current;
                    _following.SetAccount(string.IsNullOrEmpty(session.SessData) ? null : session.DedeUserID ?? "");
                    if (!_following.IsLoaded) await _following.LoadAsync(reset: true);
                    break;
                case Section.History when Svc.Session.HasLogin && !_historyLoaded:
                    await ReloadHistoryAsync();
                    break;
                case Section.Favorites when Svc.Session.HasLogin && !_favoritesLoaded:
                    await ReloadFavoritesAsync();
                    break;
                case Section.WatchLater when Svc.Session.HasLogin:
                    await _watchLater.LoadAsync();
                    break;
                case Section.Search:
                    await _home.EnsureHotSearchAsync();
                    break;
            }
        });
    }

    private async Task ReloadHistoryAsync()
    {
        await _history.LoadAsync(reset: true);
        _historyLoaded = true;
    }

    private async Task ReloadFavoritesAsync()
    {
        await _favorites.LoadAsync();
        _favoritesLoaded = true;
    }

    private async Task LoadAsync(Func<Task> load, Func<UIElement?>? focusAfter = null)
    {
        if (_loading) return;
        _loading = true;
        Status.Text = "正在加载…";
        string? failure = null;
        try { await load(); }
        catch (Exception error)
        {
            App.ReportError(error);
            failure = "暂时无法加载，请重试。";
        }
        finally { _loading = false; }
        if (_closed) return;
        RenderSection();
        if (failure != null) Status.Text = failure;
        if (focusAfter != null && IsActive && !PromptLayer.IsVisible)
            FocusElement(focusAfter() ?? FirstContent() ?? _navigation[_section]);
    }

    private void RenderSection()
    {
        bool showSearch = _section == Section.Search && _creator == null && _episodes == null;
        SearchPanel.Visibility = showSearch ? Visibility.Visible : Visibility.Collapsed;
        if (showSearch) { RenderSearchKinds(); RenderSuggestions(); }
        Choices.Children.Clear();
        Actions.Children.Clear();
        Status.Text = "";
        RenderCreatorHeader();

        LiveSections.Visibility = IsLiveList ? Visibility.Visible : Visibility.Collapsed;
        if (_creator == null && _episodes != null)
        {
            RenderEpisodes(_episodes);
            return;
        }
        if (_creator == null && _section == Section.Subscriptions)
        {
            RenderSubscriptions();
            return;
        }
        if (IsLiveList)
        {
            RenderLiveSection();
            return;
        }

        (IEnumerable<VideoItem>? videos, string error) = _creator is { } creator
            ? (creator.Videos, creator.Error)
            : _section switch
        {
            Section.Recommend => (_home.RecommendItems, _home.Error),
            Section.Popular => (_home.PopularItems, _home.Error),
            Section.Following => (Svc.Session.HasLogin ? _following.Videos : null, _following.Error),
            Section.History => (_history.Entries, _history.Error),
            Section.Favorites => (_favorites.Items, _favorites.Error),
            Section.WatchLater => (Svc.Session.HasLogin ? _watchLater.Items : null, _watchLater.Error),
            Section.Search when _search.IsUserSearch => (null, _search.Error),
            Section.Search => (_search.Results, _search.Error),
            _ => (null, "")
        };
        RenderCards(_creator is { ShowCollections: true } space
            ? space.Collections.Select(item => new Card(null, null, Collection: item))
            : showSearch && _search.IsBangumiSearch
            ? SeasonCards(_search.BangumiResults)
            : showSearch && _search.IsUserSearch
            ? _search.UserResults.Where(user => user.Mid > 0).Select(user => new Card(null, user))
            : FilterService.Visible(videos ?? Enumerable.Empty<VideoItem>())
                .Where(video => !video.IsLive && !string.IsNullOrEmpty(video.Bvid))
                .Select(video => new Card(video, null, ShowDate: _section == Section.Following || _creator != null)));

        if (_creator == null && _section == Section.Settings)
        {
            Status.Text = $"BiliDesk TV {App.TvVersion} · 上游 v{App.AppVersion}";
            if (!Svc.Session.HasLogin) AddButton(Choices, "扫码登录", LoginAsync);
            AddAppearanceSettings();
            AddButton(Choices, "返回桌面模式", () => { Close(); return Task.CompletedTask; });
            return;
        }

        if (_creator == null && _section == Section.Following)
            AddButton(Choices, "我的追番追剧", () => OpenSectionAsync(Section.Subscriptions));
        if (_creator == null && (_section is Section.History or Section.Favorites or Section.Following or Section.WatchLater) && !Svc.Session.HasLogin)
        {
            Status.Text = "扫码登录后查看此栏目。";
            AddButton(Choices, "扫码登录", LoginAsync);
            return;
        }

        if (_creator != null) RenderCreatorActions(_creator);
        if (_creator == null && _section == Section.Following && error.StartsWith("请先登录", StringComparison.Ordinal))
            AddButton(Choices, "扫码登录", LoginAsync);

        if (_creator == null && _section == Section.Favorites)
        {
            foreach (FavFolder folder in _favorites.Folders)
            {
                Button button = AddButton(Choices, folder.Title,
                    () => LoadAsync(() => _favorites.SelectFolderAsync(folder), () => _cardButtons.FirstOrDefault()));
                if (folder.IsCurrent) button.FontWeight = FontWeights.Bold;
            }
            if (_favorites.CanGoPrev) AddButton(Actions, "上一页", () => PageFavoritesAsync(-1));
            if (_favorites.CanGoNext) AddButton(Actions, "下一页", () => PageFavoritesAsync(1));
        }

        if (!string.IsNullOrWhiteSpace(error)) Status.Text = error;
        else if (_cardButtons.Count == 0)
        {
            Status.Text = showSearch && _search.IsIdle ? "选择热搜或历史词，或用键盘输入关键词。"
                : showSearch && _search.IsUserSearch ? "没有找到 UP 主。"
                : showSearch && _search.IsBangumiSearch ? "没有找到番剧或影视。"
                : _creator is { ShowCollections: true } ? "暂无合集或系列。"
                : _creator == null && _section == Section.Following && _following.HasMore ? "本页暂无视频，可加载更多。" : "暂无视频。";
        }
        if (showSearch && _search.IsIdle && !string.IsNullOrEmpty(_home.HotError))
            Status.Text = _home.HotError + "。仍可使用搜索历史或键盘输入。";

        bool canLoadMore = _creator?.HasMore ?? (_section switch
        {
            Section.Recommend => !_home.RecommendExhausted && _cardButtons.Count > 0,
            Section.Popular => _home.PopularHasMore && _cardButtons.Count > 0,
            Section.Following => _following.HasMore,
            Section.History => _history.HasMore && _cardButtons.Count > 0,
            Section.WatchLater => _watchLater.HasMore,
            Section.Search => _search.HasMore,
            _ => false
        });
        bool retryNextPage = _creator?.RetryNextPage ?? (_section == Section.Following && _following.RetryNextPage);
        if (canLoadMore && !retryNextPage) AddButton(Actions, "加载更多", LoadMoreAsync);
        if (!showSearch || !_search.IsIdle || !string.IsNullOrEmpty(_home.HotError))
            AddButton(Actions, string.IsNullOrWhiteSpace(error) ? "刷新" : "重试", retryNextPage ? LoadMoreAsync : RefreshAsync);
        UpdateActionsVisibility();
    }

    private void UpdateActionsVisibility()
    {
        if (Actions.Children.Count == 0)
        {
            Actions.Visibility = Visibility.Collapsed;
            return;
        }

        double rowHeight = _cardButtons.LastOrDefault()?.ActualHeight ?? 0;
        double remaining = ContentScroll.ScrollableHeight - ContentScroll.VerticalOffset;
        Actions.Visibility = Actions.IsKeyboardFocusWithin || remaining <= rowHeight * 2 + 16
            ? Visibility.Visible : Visibility.Hidden;
    }

    private void AddAppearanceSettings()
    {
        var themeButtons = new Dictionary<TvThemeMode, Button>();
        foreach (var (mode, label) in new[]
        {
            (TvThemeMode.Automatic, "按时间自动"), (TvThemeMode.Light, "浅色"), (TvThemeMode.Dark, "深色")
        })
        {
            themeButtons[mode] = AddButton(Choices, label, () =>
            {
                Svc.Settings.SetTvTheme(mode);
                Theme.Refresh();
                foreach (var (key, button) in themeButtons)
                    button.FontWeight = key == mode ? FontWeights.Bold : FontWeights.Normal;
                return Task.CompletedTask;
            });
        }
        themeButtons[Svc.Settings.TvTheme].FontWeight = FontWeights.Bold;

        string DolbyLabel() => Svc.Settings.TvDolbyVision ? "杜比视界（实验性） · 已开启" : "启用杜比视界（实验性）";
        Button? dolby = null;
        dolby = AddButton(Choices, DolbyLabel(), () =>
        {
            Svc.Settings.SetTvDolbyVision(!Svc.Settings.TvDolbyVision);
            dolby!.Content = DolbyLabel();
            return Task.CompletedTask;
        });

        string AutoLikeLabel() => $"观看满 2 分钟自动点赞 · {(Svc.Settings.TvAutoLike ? "开" : "关")}";
        Button? autoLike = null;
        autoLike = AddButton(Choices, AutoLikeLabel(), () =>
        {
            Svc.Settings.SetTvAutoLike(!Svc.Settings.TvAutoLike);
            autoLike!.Content = AutoLikeLabel();
            return Task.CompletedTask;
        });
    }

    private void RenderSuggestions()
    {
        Suggestions.Children.Clear();
        foreach (string word in _search.History.Take(5)
            .Concat(_home.HotLeft.Concat(_home.HotRight).Select(item => item.Keyword).Take(10))
            .Where(word => !string.IsNullOrWhiteSpace(word)).Distinct())
        {
            AddButton(Suggestions, word, () => SearchAsync(word));
        }
    }

    private void RenderCards(IEnumerable<Card> cards)
    {
        var next = cards.ToList();
        int retained = 0;
        while (retained < Math.Min(next.Count, _cardButtons.Count) &&
               ((Card)_cardButtons[retained].Content) with { CoverHeight = 0 } == next[retained])
            retained++;

        int removed = _cardButtons.Count - retained;
        if (removed > 0)
        {
            int retainedFollowed = Math.Min(retained, FollowedLiveCards.Children.Count);
            int retainedMain = retained - retainedFollowed;
            if (retainedFollowed < FollowedLiveCards.Children.Count)
                FollowedLiveCards.Children.RemoveRange(retainedFollowed, FollowedLiveCards.Children.Count - retainedFollowed);
            if (retainedMain < Cards.Children.Count)
                Cards.Children.RemoveRange(retainedMain, Cards.Children.Count - retainedMain);
            _cardButtons.RemoveRange(retained, removed);
        }
        for (int i = retained; i < next.Count; i++)
        {
            var card = next[i];
            var button = new Button
            {
                Content = card, ContentTemplate = (DataTemplate)FindResource(card.FollowedLive ? "FollowedLiveCard"
                    : card.User != null ? "UserCard" : "VideoCard"),
                Style = (Style)FindResource("TvButton"), Tag = _cardButtons.Count,
                Padding = new Thickness(4), VerticalContentAlignment = VerticalAlignment.Top,
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            System.Windows.Automation.AutomationProperties.SetName(button,
                card.Video is { IsLive: true } room ? $"{room.Author} · 直播中 · {card.Title}" : card.Title);
            button.Click += async (_, _) =>
            {
                if (card.Season is { } season) await OpenSeasonAsync(season, (int)button.Tag);
                else if (card.Collection is { } collection) await OpenCollectionAsync(collection, (int)button.Tag);
                else if (card.Video is { } video) Play(card, video, (int)button.Tag);
                else if (card.User is { } user) await OpenCreatorAsync(user, (int)button.Tag);
            };
            _cardButtons.Add(button);
            (card.FollowedLive ? FollowedLiveCards : Cards).Children.Add(button);
        }
        SizeCards();
    }

    private void SizeCards()
    {
        double width = Math.Max(250, ContentScroll.ActualWidth);
        _columns = width >= 1600 ? 5 : Math.Clamp((int)(width / 216), 1, 4);
        double cardWidth = Math.Floor(width / _columns) - 8;
        foreach (Button button in _cardButtons)
        {
            button.Width = cardWidth;
            var card = (Card)button.Content;
            double coverHeight = card.User != null || card.FollowedLive ? 0 : Math.Max(0, (cardWidth - 14) * 9 / 16);
            // 标题预留两行，作者、日期和时长按实际字号测量。
            button.Height = card.FollowedLive ? 105 : card.User != null ? 88 : double.NaN;
            if (card.CoverHeight != coverHeight) button.Content = card with { CoverHeight = coverHeight };
        }
    }

    private Task RefreshAsync() => LoadAsync(_section switch
    {
        _ when _creator != null => () => LoadCreatorAsync(reset: true),
        Section.Live => ReloadLiveAsync,
        Section.Following => () => _following.LoadAsync(reset: true),
        Section.History => ReloadHistoryAsync,
        Section.Favorites => ReloadFavoritesAsync,
        Section.WatchLater => _watchLater.LoadAsync,
        Section.Search when _search.IsIdle => _home.EnsureHotSearchAsync,
        Section.Search => _search.SearchAsync,
        _ => _home.RefreshAsync
    }, () => _cardButtons.FirstOrDefault());

    private Task LoadMoreAsync()
    {
        var oldCards = _cardButtons.Select(button => ((Card)button.Content).Id).ToHashSet(StringComparer.Ordinal);
        return LoadAsync(_section switch
        {
            _ when _creator != null => () => LoadCreatorAsync(reset: false),
            Section.Live => () => _liveRecommendations.LoadAsync(_liveRecommendations.Order, loadMore: true),
            Section.Subscriptions => () => LoadSubscriptionsAsync(reset: false),
            Section.Following => () => _following.LoadAsync(reset: false),
            Section.History => () => _history.LoadAsync(reset: false),
            Section.WatchLater => () => { _watchLater.ShowNextPage(); return Task.CompletedTask; },
            Section.Search => _search.LoadMoreAsync,
            _ => _home.LoadMoreAsync
        }, () => _cardButtons.FirstOrDefault(button => !oldCards.Contains(((Card)button.Content).Id)) ?? LastOrFirstAction());
    }

    private Task PageFavoritesAsync(int offset) => LoadAsync(
        () => _favorites.GoToPageAsync(_favorites.CurrentPage + offset), () => _cardButtons.FirstOrDefault());

    private Button? LastOrFirstAction() => Actions.Children.OfType<Button>().FirstOrDefault()
        ?? _cardButtons.LastOrDefault();

    private async void OnSearch(object sender, RoutedEventArgs args) => await SearchAsync(SearchBox.Text);

    private Task SearchAsync(string keyword)
    {
        if (string.IsNullOrWhiteSpace(keyword)) { SearchBox.Focus(); return Task.CompletedTask; }
        _search.Keyword = SearchBox.Text = keyword.Trim();
        return LoadAsync(_search.SearchAsync, () => _cardButtons.FirstOrDefault() ?? LastOrFirstAction());
    }

    private Task LoginAsync()
    {
        if (ShowLogin()) return OpenSectionAsync(_section);
        FocusElement(FirstContent() ?? _navigation[_section]);
        return Task.CompletedTask;
    }

    private bool ShowLogin()
    {
        var login = new LoginWindow { Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        login.PreviewKeyDown += OnLoginKeyDown;
        login.ShowDialog();
        if (!Svc.Session.HasLogin) return false;
        _historyLoaded = _favoritesLoaded = false;
        _following.SetAccount(null);
        return true;
    }

    private static void OnLoginKeyDown(object sender, KeyEventArgs args)
    {
        if (args.Key is Key.Escape or Key.BrowserBack ||
            (args.Key == Key.Back && Keyboard.FocusedElement is not TextBox and not PasswordBox))
        {
            args.Handled = true;
            ((Window)sender).Close();
        }
        else if (Keyboard.FocusedElement is UIElement current and not TextBox and not PasswordBox
            && Direction(args.Key) is { } direction)
        {
            args.Handled = current.MoveFocus(new TraversalRequest(direction));
        }
    }

    private void Play(Card card, VideoItem video, int index)
    {
        if (_loading || ActivePlayer) return;
        var bookmark = new Bookmark(card.Id, index, ContentScroll.VerticalOffset);
        ActivePlayer = Svc.Player.PlayTvVideo(video, this, creator => RestorePlaybackFocus(bookmark, creator),
            _creator == null ? _episodes?.Playlist : null);
        if (!ActivePlayer)
            Status.Text = "播放器启动失败。可再次选择视频重试。";
    }

    private void RestorePlaybackFocus(Bookmark bookmark, SearchUserItem? creator)
    {
        ActivePlayer = false;
        if (_closed || App.IsExiting) return;
        Activate();
        if (creator != null) _ = OpenCreatorAsync(creator, bookmark);
        else RestoreBookmark(bookmark);
    }

    private void RestoreBookmark(Bookmark bookmark)
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (_closed) return;
            int index = TvNavigation.RestoreIndex(_cardButtons.Select(button => ((Card)button.Content).Id).ToArray(),
                bookmark.Id, bookmark.Index);
            ContentScroll.ScrollToVerticalOffset(bookmark.Offset);
            FocusElement(index >= 0 ? _cardButtons[index] : FirstContent() ?? _navigation[_section]);
        });
    }

    private static FocusNavigationDirection? Direction(Key key) => key switch
    {
        Key.Left => FocusNavigationDirection.Left, Key.Right => FocusNavigationDirection.Right,
        Key.Up => FocusNavigationDirection.Up, Key.Down => FocusNavigationDirection.Down, _ => null
    };

    private UIElement? FirstContent() => SearchPanel.IsVisible ? SearchBox
        : IsLiveList ? LiveFocusRows().SelectMany(row => row).FirstOrDefault() ?? LastOrFirstAction()
        : Choices.Children.OfType<Button>().FirstOrDefault() ?? _cardButtons.FirstOrDefault() ?? LastOrFirstAction();

    private static void FocusElement(UIElement element)
    {
        element.Focus();
        if (element is FrameworkElement frameworkElement) frameworkElement.BringIntoView();
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs args)
    {
        if (PromptLayer.IsVisible) { HandlePromptKey(args); return; }
        bool back = args.Key is Key.Escape or Key.BrowserBack ||
            (args.Key == Key.Back && !ReferenceEquals(Keyboard.FocusedElement, SearchBox));
        Key menuKey = args.Key == Key.System ? args.SystemKey : args.Key;
        bool menu = (menuKey == Key.Apps && Keyboard.Modifiers == ModifierKeys.None) ||
            (menuKey == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift);
        if (args.IsRepeat && (args.Key == Key.Enter || back || menu)) { args.Handled = true; return; }
        if (menu && TryOpenCardPrompt()) { args.Handled = true; return; }
        if (Keyboard.FocusedElement is not UIElement current)
        {
            current = _navigation[_section];
            if (!back) { FocusElement(current); return; }
        }
        if (args.Key == Key.Enter && ReferenceEquals(current, SearchBox))
        {
            args.Handled = true;
            _ = SearchAsync(SearchBox.Text);
            return;
        }
        if (args.Key == Key.Enter && current is Button { IsEnabled: true } button)
        {
            args.Handled = true;
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
            return;
        }
        if (back)
        {
            args.Handled = true;
            if (_creator != null) CloseCreator();
            else if (_episodes != null) CloseEpisodes();
            else if (_section == Section.Recommend) OpenExitPrompt(current);
            else if (current != _navigation[_section]) FocusElement(_navigation[_section]);
            else _ = OpenSectionAsync(Section.Recommend);
            return;
        }
        if (Direction(args.Key) is not { } direction || Keyboard.Modifiers != ModifierKeys.None) return;
        if (IsLiveList && HandleLiveNavigation(current, args.Key))
        {
            args.Handled = true;
            return;
        }
        if (current == SearchBox && args.Key is Key.Left or Key.Right) return;
        if (current == SearchBox && args.Key == Key.Up)
        {
            var selectedKind = SearchKinds.Children.OfType<Button>().FirstOrDefault(button => Equals(button.Tag, _search.Kind));
            if (selectedKind != null) FocusElement(selectedKind);
            args.Handled = true;
            return;
        }
        if (current is Button { Tag: ContentKind } && args.Key == Key.Down)
        {
            FocusElement(SearchBox);
            args.Handled = true;
            return;
        }
        if (current is Button { Tag: int index })
        {
            int target = args.Key switch
            {
                Key.Left when index % _columns > 0 => index - 1,
                Key.Right when index % _columns < _columns - 1 && index + 1 < _cardButtons.Count => index + 1,
                Key.Up when index >= _columns => index - _columns,
                Key.Down when index + _columns < _cardButtons.Count => index + _columns,
                Key.Down when (index / _columns + 1) * _columns < _cardButtons.Count => _cardButtons.Count - 1,
                _ => -1
            };
            if (target >= 0) FocusElement(_cardButtons[target]);
            else if (args.Key == Key.Up)
                FocusElement(Choices.Children.OfType<Button>().LastOrDefault()
                    ?? (UIElement?)Suggestions.Children.OfType<Button>().LastOrDefault()
                    ?? (SearchPanel.IsVisible ? SearchBox : _navigation[_section]));
            else if (args.Key == Key.Down)
                FocusFooter();
            args.Handled = true;
            return;
        }
        if (args.Key == Key.Down && current is Button nav && _navigation.Values.Contains(nav))
        {
            if (FirstContent() is { } first) FocusElement(first);
            args.Handled = true;
            return;
        }
        if (args.Key == Key.Up && current is Button top && _navigation.Values.Contains(top) && Actions.Children.Count > 0)
        {
            ContentScroll.ScrollToBottom();
            FocusFooter();
            args.Handled = true;
            return;
        }
        if (current is Button footer && Actions.Children.Contains(footer))
        {
            if (args.Key == Key.Up && _cardButtons.LastOrDefault() is { } last)
                FocusElement(last);
            else if (args.Key == Key.Down && TvNavigation.CanWrapFromFooter(args.IsRepeat, Environment.TickCount64, _wrapAllowedAt))
            {
                ContentScroll.ScrollToTop();
                FocusElement(_navigation[_section]);
            }
            else if (args.Key is Key.Left or Key.Right)
                current.MoveFocus(new TraversalRequest(direction));
            args.Handled = true;
            return;
        }
        if (!current.MoveFocus(new TraversalRequest(direction)) && args.Key == Key.Up)
            FocusElement(_navigation[_section]);
        args.Handled = true;
    }

    private void FocusFooter()
    {
        if (Actions.Children.OfType<Button>().FirstOrDefault() is not { } action) return;
        Actions.Visibility = Visibility.Visible;
        _wrapAllowedAt = Environment.TickCount64 + TvNavigation.FooterWrapDelayMs;
        FocusElement(action);
    }
}
