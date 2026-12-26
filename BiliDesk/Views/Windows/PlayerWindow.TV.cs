using System;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using BiliDesk.Helpers;
using BiliDesk.Models;
using BiliDesk.Views.TV;

namespace BiliDesk.Views;

public partial class PlayerWindow
{
    private TvPlaybackControls? _tvPlayback;
    private TvCursor? _tvCursor;
    private TvTheme? _tvTheme;
    private const int TvQualityCommand = 1;
    private const int TvDanmakuCommand = 2;
    private const int TvSpeedCommand = 3;
    private const int TvLikeCommand = 6;
    private TvWatchTime _tvWatchTime = new();
    private (long Aid, string? Account) _tvWatchVideo;
    private bool _tvAutoLikeHandled;
    internal SearchUserItem? TvRequestedCreator { get; private set; }
    private float _tvPlaybackRate = 1.0f;
    private int _tvRateEpoch = -1;
    private bool IsTvPresentation => _tvPlayback != null;
    private bool TvDolbyEnabled => IsTvPresentation && Svc.Settings.TvDolbyVision;
    private DispatcherTimer? _tvDolbyStartup;
    private TvDolbyFallback? _tvDolbyFallback;
    private bool _restoreTvQualityPosition;
    private DispatcherTimer? _tvSeekTimer;
    private long _tvSeekTarget = -1;

    private sealed record TvDolbyFallback(int Epoch, int Quality, long Position, string Url,
        string? AudioUrl, string? ListenAudioUrl, string[] Backups);

    internal void BeginTvPresentation(TvWindow owner)
    {
        if (IsTvPresentation) return;
        TvRequestedCreator = null;
        if (_isFullscreen) ToggleFullscreen();
        if (WindowState != WindowState.Normal) WindowState = WindowState.Normal;
        TvDisplay.Place(this, TvDisplay.ForWindow(owner), fullscreen: false);
        ToggleFullscreen(persistPlacement: false);

        _controlsHideTimer?.Stop();
        ShowControls();
        ControlBar.Visibility = Visibility.Collapsed;
        _tvPlayback = new TvPlaybackControls(TimeText, ProgressSlider) { VerticalAlignment = VerticalAlignment.Bottom };
        _tvPlaybackRate = 1.0f;
        _tvRateEpoch = -1;
        _tvTheme = owner.Theme;
        _tvTheme.Attach(_tvPlayback);
        _tvTheme.Refresh();
        Activated += OnTvActivated;
        System.Windows.Controls.Panel.SetZIndex(_tvPlayback, 10);
        VideoAreaRoot.Children.Add(_tvPlayback);
        _tvCursor = new TvCursor(VideoAreaRoot);
        HookOverlayKeyboard();
        Activate();
        Focus();
    }

    internal void EndTvPresentation(bool restoreDesktop)
    {
        if (_tvPlayback == null) return;
        CancelTvSeek();
        _tvPlayback.Hide();
        TvLiveBadge.Visibility = Visibility.Collapsed;
        TvLiveFailBack.Visibility = Visibility.Collapsed;
        TvToastBorder.Visibility = Visibility.Collapsed;
        ClearTvDolbyFallback();
        Activated -= OnTvActivated;
        _tvTheme = null;
        _tvWatchTime = new TvWatchTime();
        _tvWatchVideo = default;
        _tvAutoLikeHandled = false;
        _tvCursor?.Dispose();
        _tvCursor = null;
        VideoAreaRoot.Children.Remove(_tvPlayback);
        _tvPlayback = null;
        if (!restoreDesktop) return;
        ControlBar.Visibility = Visibility.Visible;
        if (_isFullscreen) ToggleFullscreen();
    }

    private void OnTvActivated(object? sender, System.EventArgs args) => _tvTheme?.Refresh();

    private void ArmTvDolbyFallback(long position)
    {
        ClearTvDolbyFallback();
        if (string.IsNullOrEmpty(_lastPlayUrl)) return;
        _tvDolbyFallback = new TvDolbyFallback(_mediaEpoch + 1, _currentQn, position, _lastPlayUrl,
            _lastAudioUrl, _listenAudioUrl, _backups.ToArray());
        _tvDolbyStartup = new DispatcherTimer { Interval = System.TimeSpan.FromSeconds(15) };
        _tvDolbyStartup.Tick += (_, _) =>
        {
            if (!TryRestoreTvDolby(_mediaEpoch)) ClearTvDolbyFallback();
        };
        _tvDolbyStartup.Start();
    }

    private void ClearTvDolbyFallback()
    {
        _tvDolbyStartup?.Stop();
        _tvDolbyStartup = null;
        _tvDolbyFallback = null;
    }

    private bool TryRestoreTvDolby(int epoch)
    {
        if (_closing || _tvDolbyFallback is not { } fallback || fallback.Epoch != epoch) return false;
        ClearTvDolbyFallback();
        CancelRemuxPrefetch();
        _lastPlayUrl = fallback.Url;
        _lastAudioUrl = fallback.AudioUrl;
        _listenAudioUrl = fallback.ListenAudioUrl;
        RememberPlayUrlFreshness(fallback.Url, fallback.Backups);
        _resumeAfterSwitchMs = fallback.Position;
        _resumeByStartTime = false;
        _restoreTvQualityPosition = true;
        FillQualityMenu(fallback.Quality);
        _tvPlayback?.UpdateLabel(TvQualityCommand, TvQualityLabel);
        ShowLoading("正在恢复上一个画质…");
        OnToast("杜比视界播放失败，正在恢复上一个画质");
        try
        {
            _mp.Stop();
            if (!PlayMedia(BuildMedia(fallback.Url, fallback.AudioUrl)))
                ShowFail("恢复播放失败，请重试。");
        }
        catch (System.Exception error)
        {
            App.ReportError(error);
            ShowFail("恢复播放失败，请重试。");
        }
        UpdatePlayButton();
        return true;
    }

    private bool HandleTvInput(KeyEventArgs args)
    {
        if (_tvPlayback == null) return false;
        TvKey? key = args.Key switch
        {
            Key.Left => TvKey.Left, Key.Right => TvKey.Right, Key.Up => TvKey.Up, Key.Down => TvKey.Down,
            Key.Enter => TvKey.Confirm, Key.Escape or Key.Back or Key.BrowserBack => TvKey.Back, _ => null
        };
        if (key == null) return args.Key == Key.F;
        if (_isLive && FailOverlay.IsVisible)
        {
            if (!args.IsRepeat || key is not (TvKey.Confirm or TvKey.Back)) HandleTvLiveFailure(key.Value);
            return true;
        }
        if (key == TvKey.Confirm && !FailOverlay.IsVisible && _tvPlayback.PressConfirm(args.IsRepeat)) return true;
        if (args.IsRepeat && key is TvKey.Confirm or TvKey.Back) return true;
        if (key == TvKey.Confirm && FailOverlay.IsVisible)
        {
            _tvPlayback.Hide();
            FocusTvHost();
            OnRetryClick(this, new RoutedEventArgs());
            return true;
        }

        switch (TvNavigation.PlayerAction(_tvPlayback.Layer, key.Value, _tvPlayback.IsProgressFocused, live: _isLive))
        {
            case TvPlayerAction.SeekBack: QueueTvSeek(-5_000); break;
            case TvPlayerAction.SeekForward: QueueTvSeek(5_000); break;
            case TvPlayerAction.VolumeUp: SetVolume(_volumeCache + VolumeStep); break;
            case TvPlayerAction.VolumeDown: SetVolume(_volumeCache - VolumeStep); break;
            case TvPlayerAction.ShowControls: ShowTvControls(); break;
            case TvPlayerAction.Move: _tvPlayback.Move(key.Value); break;
            case TvPlayerAction.Invoke: _tvPlayback.Invoke(); break;
            case TvPlayerAction.CloseMenu:
            case TvPlayerAction.HideControls:
            case TvPlayerAction.Exit:
                HandleBackRequest();
                break;
        }
        return true;
    }

    private void QueueTvSeek(long deltaMs)
    {
        if (_tvPlayback == null || _closing || _isLive || _loadRunning || FailOverlay.IsVisible) return;
        long length = _mp.Length;
        if (length <= 0) return;
        long baseline = _tvSeekTarget >= 0 ? _tvSeekTarget : _pendingSeekMs >= 0 ? _pendingSeekMs : _mp.Time;
        _tvSeekTarget = Math.Clamp(Math.Max(0, baseline) + deltaMs, 0, Math.Max(0, length - 500));
        _tvPlayback.PreviewSeek(_tvSeekTarget * 1000.0 / length,
            $"{FormatClock(TimeSpan.FromMilliseconds(_tvSeekTarget))} / {FormatClock(TimeSpan.FromMilliseconds(length))}");
        if (_tvSeekTimer == null)
        {
            _tvSeekTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
            _tvSeekTimer.Tick += (_, _) =>
            {
                long target = _tvSeekTarget;
                CancelTvSeek();
                if (target >= 0 && !_loadRunning && !FailOverlay.IsVisible) SeekTo(target);
            };
        }
        _tvSeekTimer.Stop();
        _tvSeekTimer.Start();
    }

    private void CancelTvSeek()
    {
        _tvSeekTimer?.Stop();
        _tvSeekTarget = -1;
        _tvPlayback?.EndSeekPreview();
    }

    private void FocusTvHost()
    {
        Window host = _overlayKeyboardWindow?.IsActive == true ? _overlayKeyboardWindow : this;
        host.Focus();
    }

    private void ShowTvControls()
    {
        if (_isLive)
        {
            ShowTvLiveControls();
            return;
        }
        _tvPlayback?.Show(
            new("播放／暂停", () => OnPlayPauseClick(this, new RoutedEventArgs())),
            new(TvQualityLabel, ShowTvQualities),
            new(TvDanmakuLabel, () => { ToggleDanmaku(); _tvPlayback?.UpdateLabel(TvDanmakuCommand, TvDanmakuLabel); }),
            new(TvSpeedLabel(ReadPlaybackRate()), ShowTvSpeeds),
            new("分 P", ShowTvParts),
            new("选集", ShowTvEpisodes),
            new(TvLikeLabel, () => _ = SetVideoLikedAsync(!_isLiked), Hold: () => _ = RunTripleComboAsync()),
            new("UP 主主页", OpenTvCreator));
    }

    private string TvLikeLabel => _isLiked ? "已点赞 · 长按三连" : "点赞 · 长按三连";

    private void MaybeAutoLikeTvVideo()
    {
        if (!IsTvPresentation || _closing) return;
        var video = (_aid, Svc.Session.Current.DedeUserID);
        if (_aid > 0 && _tvWatchVideo != video)
        {
            _tvWatchTime = new TvWatchTime();
            _tvWatchVideo = video;
            _tvAutoLikeHandled = false;
        }

        if (_tvAutoLikeHandled) return;
        var tick = Environment.TickCount64;
        if (_aid <= 0 || !Svc.Session.HasLogin || !Svc.Settings.TvAutoLike || _isLocalPlayback ||
            _isLive || _ended || _loadRunning || _switchingQuality || !_mp.IsPlaying ||
            _isSeeking || _pendingSeekMs >= 0 || _tvSeekTarget >= 0 ||
            _seekRecoveryTarget.HasValue || tick < _seekGraceUntil)
        {
            _tvWatchTime.Break();
            return;
        }

        if (_tvWatchTime.Observe(tick, _mp.Time, ReadPlaybackRate()) && !_likeRequestInFlight && !_tripleComboBusy)
        {
            _tvAutoLikeHandled = true;
            if (!_isLiked) _ = SetVideoLikedAsync(true, automatic: true);
        }
    }

    private void SuppressTvAutoLike()
    {
        if (!IsTvPresentation) return;
        _tvWatchVideo = (_aid, Svc.Session.Current.DedeUserID);
        _tvAutoLikeHandled = true;
    }

    private void OpenTvCreator()
    {
        if (_closing || _loadRunning || _ownerMid <= 0) { OnToast("当前视频暂无 UP 主信息"); return; }
        TvRequestedCreator = new SearchUserItem { Mid = _ownerMid, Name = _ownerName, Face = _ownerFace };
        Close();
    }

    private string TvQualityLabel => $"画质 · {QualityText.Text}";
    private string TvDanmakuLabel => _danmakuOn ? "弹幕 · 开" : "弹幕 · 关";
    private static string TvSpeedLabel(float rate) => $"倍速 · {FormatTvRate(rate)}";
    private static string FormatTvRate(float rate) => $"{FormatRateValue(rate).TrimEnd('0').TrimEnd('.')}×";

    private void ShowTvSpeeds()
    {
        float current = ReadPlaybackRate();
        _tvPlayback?.OpenMenu(SpeedPresets.Where(rate => rate >= 0.75f)
            .Select(rate => new TvPlaybackControls.Entry(FormatTvRate(rate), () =>
            {
                _tvPlayback?.CloseMenu();
                if (System.Math.Abs(rate - ReadPlaybackRate()) < 0.005f || ApplyPlaybackRate(rate, closePopup: false))
                    _tvPlaybackRate = rate;
                else OnToast("当前片源无法设置此倍速");
            }, System.Math.Abs(rate - current) < 0.005f)));
    }

    private void RestoreTvPlaybackRate(int epoch)
    {
        if (!IsTvPresentation || _tvRateEpoch == epoch) return;
        _tvRateEpoch = epoch;
        float current = ReadPlaybackRate();
        if (System.Math.Abs(current - _tvPlaybackRate) < 0.005f) UpdateSpeedText(current);
        else if (!ApplyPlaybackRate(_tvPlaybackRate, closePopup: false))
        {
            _tvPlaybackRate = ReadPlaybackRate();
            OnToast("当前片源无法沿用上一次的倍速");
        }
    }

    private void ShowTvQualities()
    {
        var items = _qualities.Where(item => QualityMenuPolicy.IsMenuTier(item.qn, TvDolbyEnabled)).ToArray();
        if (items.Length == 0) { ShowTvMessage("当前暂无可选画质"); return; }
        _tvPlayback?.OpenMenu(items.Select(item => new TvPlaybackControls.Entry(item.label, async () =>
        {
            _tvPlayback?.CloseMenu();
            if (item.qn != _currentQn) await SwitchQualityAsync(item.qn);
            _tvPlayback?.UpdateLabel(TvQualityCommand, TvQualityLabel);
        }, item.qn == _currentQn)));
    }

    private void ShowTvParts()
    {
        if (_pages.Count <= 1) { ShowTvMessage("当前视频暂无分 P"); return; }
        _tvPlayback?.OpenMenu(_pages.Select(part => new TvPlaybackControls.Entry($"P{part.Page}  {part.Part}", async () =>
        {
            _tvPlayback?.CloseMenu();
            if (part.Cid != _currentCid) await SwitchToPageAsync(part);
            _tvPlayback?.UpdateLabel(TvQualityCommand, TvQualityLabel);
        }, part.Cid == _currentCid)));
    }

    private void ShowTvEpisodes()
    {
        if (_season?.Episodes.Count is not > 0) { ShowTvMessage("当前视频暂无选集"); return; }
        _tvPlayback?.OpenMenu(_season.Episodes.Where(episode => !string.IsNullOrEmpty(episode.Bvid))
            .Select(episode => new TvPlaybackControls.Entry(episode.Title, async () =>
            {
                _tvPlayback?.CloseMenu();
                if (episode != _currentSeasonEpisode) await SwitchToSeasonEpisodeAsync(episode);
                _tvPlayback?.UpdateLabel(TvQualityCommand, TvQualityLabel);
            }, episode == _currentSeasonEpisode)));
    }

    private void ShowTvMessage(string text) => _tvPlayback?.OpenMenu(new[]
    {
        new TvPlaybackControls.Entry(text + " · 返回", () => _tvPlayback?.CloseMenu())
    });
}
