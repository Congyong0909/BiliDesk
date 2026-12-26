using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using BiliDesk.Helpers;
using BiliDesk.Models;

namespace BiliDesk.Views.TV;

internal partial class TvWindow
{
    private Func<Task>? _promptAction;
    private Action? _restorePromptFocus;
    private bool _promptBusy;
    private DispatcherTimer? _noticeTimer;

    private void OnPreviewMouseUp(object sender, MouseButtonEventArgs args)
    {
        if (args.ChangedButton == MouseButton.Right && TryOpenCardPrompt()) args.Handled = true;
    }

    private bool TryOpenCardPrompt()
    {
        if (_loading || ActivePlayer || (_episodes != null && _creator == null) || PromptLayer.IsVisible || Keyboard.FocusedElement is not
            Button { Content: Card { Video: { IsLive: false } video }, Tag: int index } button || !_cardButtons.Contains(button))
            return false;

        var bookmark = new Bookmark(video.Bvid, index, ContentScroll.VerticalOffset);
        ShowPrompt("加入稍后再看？", video.Title, () => RestoreBookmark(bookmark));
        SetWatchLaterAction(video);
        return true;
    }

    private void SetWatchLaterAction(VideoItem video)
    {
        bool loggedIn = Svc.Session.HasLogin;
        PromptConfirm.Content = loggedIn ? "加入稍后再看" : "扫码登录";
        PromptStatus.Text = loggedIn ? "" : "登录后可将此视频加入稍后再看。";
        _promptAction = loggedIn ? () => AddToWatchLaterAsync(video) : () =>
        {
            ShowLogin();
            SetWatchLaterAction(video);
            FocusElement(PromptCancel);
            return Task.CompletedTask;
        };
    }

    private async Task AddToWatchLaterAsync(VideoItem video)
    {
        if (!Svc.Session.HasLogin) { SetWatchLaterAction(video); return; }

        PromptStatus.Text = "正在加入稍后再看…";
        long aid = VideoItem.ResolveAid(video.Aid, video.Bvid);
        if (aid <= 0 && !string.IsNullOrEmpty(video.Bvid))
        {
            var (_, _, detail) = await Svc.Api.GetVideoAsync(video.Bvid);
            aid = detail?.Aid ?? 0;
        }
        var (ok, error) = aid > 0 ? await Svc.Api.AddWatchLaterAsync(aid) : (false, "无法识别此视频。");
        if (_closed) return;
        if (!ok)
        {
            PromptStatus.Text = error ?? "加入失败，请重试。";
            PromptConfirm.Content = "重试";
            return;
        }

        video.Aid = aid;
        WatchLaterState.Set(aid, true);
        ClosePrompt();
        ShowNotice("已加入稍后再看");
    }

    private void OpenExitPrompt(UIElement previous)
    {
        ShowPrompt("退出 BiliDesk TV？", "", () => FocusElement(previous.IsVisible && previous.IsEnabled
            ? previous : _navigation[_section]));
        PromptConfirm.Content = "退出";
        _promptAction = () =>
        {
            App.IsExiting = true;
            Application.Current.Shutdown();
            return Task.CompletedTask;
        };
    }

    private void ShowPrompt(string title, string detail, Action restoreFocus)
    {
        _noticeTimer?.Stop();
        Notice.Visibility = Visibility.Collapsed;
        _restorePromptFocus = restoreFocus;
        PromptTitle.Text = title;
        PromptDetail.Text = detail;
        PromptDetail.Visibility = string.IsNullOrEmpty(detail) ? Visibility.Collapsed : Visibility.Visible;
        PromptStatus.Text = "";
        PromptLayer.Visibility = Visibility.Visible;
        Surface.IsEnabled = false;
        FocusElement(PromptCancel);
    }

    private void ClosePrompt()
    {
        PromptLayer.Visibility = Visibility.Collapsed;
        Surface.IsEnabled = true;
        _promptAction = null;
        var restore = _restorePromptFocus;
        _restorePromptFocus = null;
        restore?.Invoke();
    }

    private void HandlePromptKey(KeyEventArgs args)
    {
        // Tab is confined to the two buttons by the prompt's keyboard navigation scope.
        if (args.Key == Key.Tab && !_promptBusy) return;
        args.Handled = true;
        if (_promptBusy || args.IsRepeat) return;
        switch (args.Key)
        {
            case Key.Escape or Key.Back or Key.BrowserBack: ClosePrompt(); break;
            case Key.Left or Key.Up: FocusElement(PromptCancel); break;
            case Key.Right or Key.Down: FocusElement(PromptConfirm); break;
            case Key.Enter when PromptConfirm.IsKeyboardFocused: _ = ConfirmPromptAsync(); break;
            case Key.Enter when PromptCancel.IsKeyboardFocused: ClosePrompt(); break;
        }
    }

    private void OnPromptCancel(object sender, RoutedEventArgs args)
    {
        if (!_promptBusy) ClosePrompt();
    }

    private async void OnPromptConfirm(object sender, RoutedEventArgs args) => await ConfirmPromptAsync();

    private async Task ConfirmPromptAsync()
    {
        if (_promptBusy || _promptAction is not { } action) return;
        _promptBusy = true;
        try { await action(); }
        catch (Exception error)
        {
            App.ReportError(error);
            if (!_closed)
            {
                PromptStatus.Text = "操作失败，请重试。";
                PromptConfirm.Content = "重试";
            }
        }
        finally { _promptBusy = false; }
    }

    private void ShowNotice(string text)
    {
        NoticeText.Text = text;
        Notice.Visibility = Visibility.Visible;
        if (_noticeTimer == null)
        {
            _noticeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            _noticeTimer.Tick += (_, _) => { _noticeTimer.Stop(); Notice.Visibility = Visibility.Collapsed; };
        }
        _noticeTimer.Stop();
        _noticeTimer.Start();
    }
}
