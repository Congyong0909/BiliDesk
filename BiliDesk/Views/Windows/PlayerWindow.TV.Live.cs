using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BiliDesk.Helpers;
using BiliDesk.Views.TV;

namespace BiliDesk.Views;

public partial class PlayerWindow
{
    private const int TvLivePlayCommand = 0;
    private const int TvLiveVolumeCommand = 3;

    private string TvLivePlayLabel => _mp.IsPlaying ? "暂停" : "播放";
    private string TvLiveQualityLabel => _qualities.Count == 0 ? "画质" : TvQualityLabel;
    private string TvLiveVolumeLabel => _volumeCache > 0 ? $"音量 · {_volumeCache}%" : "音量 · 静音";
    private bool LiveDanmakuDisconnected => LiveChatReconnectButton.Visibility == Visibility.Visible;
    private string TvLiveDanmakuLabel => !_danmakuOn ? TvDanmakuLabel
        : LiveDanmakuDisconnected ? "弹幕 · 已断开"
        : LiveChatHintText.Text is "连接中…" or "需登录" ? $"弹幕 · {LiveChatHintText.Text}"
        : TvDanmakuLabel;

    private void UpdateTvLivePresentation()
    {
        if (_tvPlayback == null) return;
        _tvPlayback.SetLiveMode(_isLive);
        TvLiveBadge.Visibility = Visibility.Collapsed;
        TvLiveFailBack.Visibility = _isLive ? Visibility.Visible : Visibility.Collapsed;
        if (_isLive) _tvPlayback.Hide();
    }

    private void ShowTvLiveControls() => _tvPlayback?.Show(
        new(TvLivePlayLabel, () => OnPlayPauseClick(this, new RoutedEventArgs())),
        new(TvLiveQualityLabel, ShowTvLiveQualities),
        new(TvLiveDanmakuLabel, () => { ToggleDanmaku(); _tvPlayback?.UpdateLabel(TvDanmakuCommand, TvLiveDanmakuLabel); }),
        new(TvLiveVolumeLabel, ShowTvLiveVolume),
        new("弹幕设置", ShowTvLiveDanmakuSettings),
        new("返回直播列表", Close));

    private void ShowTvLiveQualities()
    {
        if (_qualities.Count == 0) { ShowTvMessage("当前暂无可选画质"); return; }
        _tvPlayback?.OpenMenu(_qualities.Select(item => new TvPlaybackControls.Entry(item.label, async () =>
        {
            _tvPlayback?.CloseMenu();
            if (item.qn != _currentQn) await SwitchLiveQualityAsync(item.qn);
        }, item.qn == _currentQn)));
    }

    private void ShowTvLiveVolume()
    {
        var choices = new[] { 0, 20, 40, 60, 80, 100, _volumeCache }.Distinct().OrderBy(value => value);
        _tvPlayback?.OpenMenu(choices.Select(value => new TvPlaybackControls.Entry(value == 0 ? "静音" : $"音量 {value}%", () =>
        {
            SetVolume(value);
            _tvPlayback?.CloseMenu();
        }, value == _volumeCache)));
    }

    private void ShowTvLiveDanmakuSettings()
    {
        var entries = new List<TvPlaybackControls.Entry>
        {
            new($"显示区域 · {DanmakuAreaSlider.Value:0}%", () => ShowTvDanmakuChoices(DanmakuAreaSlider, new[] { 25, 50, 75, 100 })),
            new($"不透明度 · {DanmakuOpacitySlider.Value:0}%", () => ShowTvDanmakuChoices(DanmakuOpacitySlider, new[] { 20, 40, 60, 80, 100 })),
            new($"字号 · {DanmakuFontSlider.Value:0}%", () => ShowTvDanmakuChoices(DanmakuFontSlider, new[] { 50, 75, 100, 125, 150, 200, 300 })),
            new($"速度 · {DanmakuMotion.SpeedLabel((int)DanmakuSpeedSlider.Value)}", () => ShowTvDanmakuChoices(
                DanmakuSpeedSlider, Enumerable.Range(DanmakuMotion.MinSpeedLevel, DanmakuMotion.MaxSpeedLevel + 1), DanmakuMotion.SpeedLabel)),
        };
        if (LiveDanmakuDisconnected)
            entries.Add(new("重连弹幕", () => { ReconnectLiveDanmaku(); _tvPlayback?.CloseMenu(); }));
        _tvPlayback?.OpenMenu(entries);
    }

    private void ShowTvDanmakuChoices(Slider slider, IEnumerable<int> values, Func<int, string>? format = null)
    {
        int current = (int)slider.Value;
        _tvPlayback?.OpenMenu(values.Append(current).Distinct().OrderBy(value => value)
            .Select(value => new TvPlaybackControls.Entry(format?.Invoke(value) ?? $"{value}%", () =>
            {
                slider.Value = value;
                ShowTvLiveDanmakuSettings();
            }, value == current)));
    }

    private void HandleTvLiveFailure(TvKey key)
    {
        switch (key)
        {
            case TvKey.Back:
            case TvKey.Confirm when Keyboard.FocusedElement == TvLiveFailBack:
                Close();
                break;
            case TvKey.Confirm:
                OnRetryClick(this, new RoutedEventArgs());
                FocusTvHost();
                break;
            case TvKey.Right or TvKey.Down:
                TvLiveFailBack.Focus();
                break;
            default:
                RetryPlaybackButton.Focus();
                break;
        }
    }

    private void OnTvLiveBackClick(object sender, RoutedEventArgs args) => Close();
}
