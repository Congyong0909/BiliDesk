using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;

namespace BiliDesk.Views.TV;

internal partial class TvPlaybackControls : UserControl
{
    internal sealed record Entry(string Label, Action Run, bool Current = false, Action? Hold = null);

    private Button? _commandFocus;
    private Button? _lastCommandFocus;
    private Button? _menuFocus;
    private readonly TextBlock _timeSource;
    private readonly Slider _progressSource;
    private readonly DispatcherTimer _seekProgressTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private bool _previewingSeek;
    private long? _hiddenAt;

    internal bool SuppressBack => TvNavigation.SuppressPlaybackBack(Environment.TickCount64, _hiddenAt);
    private Button? _holdButton;
    private bool _holdKeyboard;
    private bool _holdTriggered;
    private long _holdStartedAt;
    private const int HoldMs = 2000;
    private readonly DispatcherTimer _holdTimer = new() { Interval = TimeSpan.FromMilliseconds(HoldMs) };

    internal TvPlaybackControls(TextBlock time, Slider progress)
    {
        InitializeComponent();
        _timeSource = time;
        _progressSource = progress;
        ProgressFocus.GotKeyboardFocus += (_, _) => SelectCommand(ProgressFocus);
        _holdTimer.Tick += (_, _) =>
        {
            _holdTimer.Stop();
            if (_holdButton != SelectedButton || _holdButton?.Tag is not Entry { Hold: { } action }) return;
            if (_holdKeyboard ? !Keyboard.IsKeyDown(Key.Enter)
                : Mouse.LeftButton != MouseButtonState.Pressed || !_holdButton.IsMouseOver)
            {
                CancelHold();
                return;
            }
            _holdTriggered = true;
            action();
        };
        BindPlaybackProgress();
        _seekProgressTimer.Tick += (_, _) =>
        {
            _seekProgressTimer.Stop();
            if (Layer == TvPlayerLayer.Hidden) Hide();
        };
        Visibility = Visibility.Collapsed;
    }

    internal TvPlayerLayer Layer => Commands.Visibility != Visibility.Visible ? TvPlayerLayer.Hidden
        : Menu.Visibility == Visibility.Visible ? TvPlayerLayer.Menu : TvPlayerLayer.Controls;

    internal bool IsProgressFocused => _commandFocus == ProgressFocus;
    private Button? SelectedButton => Layer == TvPlayerLayer.Menu ? _menuFocus : _commandFocus;

    internal void SetLiveMode(bool live)
    {
        var visibility = live ? Visibility.Collapsed : Visibility.Visible;
        if (ProgressFocus.Visibility != visibility)
        {
            Hide();
            ProgressFocus.Visibility = visibility;
        }
        else CancelHold();
    }

    private void BindPlaybackProgress()
    {
        Clock.SetBinding(TextBlock.TextProperty, new Binding(nameof(TextBlock.Text)) { Source = _timeSource, Mode = BindingMode.OneWay });
        Progress.SetBinding(ProgressBar.ValueProperty, new Binding(nameof(Slider.Value)) { Source = _progressSource, Mode = BindingMode.OneWay });
    }

    internal void PreviewSeek(double progress, string time)
    {
        _previewingSeek = true;
        Clock.Text = time;
        Progress.Value = progress;
        Visibility = Visibility.Visible;
        _seekProgressTimer.Stop();
        _seekProgressTimer.Start();
    }

    internal void EndSeekPreview()
    {
        if (!_previewingSeek) return;
        _previewingSeek = false;
        BindPlaybackProgress();
    }

    internal void Show(params Entry[] entries)
    {
        _seekProgressTimer.Stop();
        Visibility = Visibility.Visible;
        Commands.Visibility = Visibility.Visible;
        if (Fill(Commands, entries, out _) is { } first) SelectCommand(first);
    }

    internal void Hide()
    {
        if (Visibility == Visibility.Visible) _hiddenAt = Environment.TickCount64;
        CancelHold();
        CloseMenu();
        _seekProgressTimer.Stop();
        _commandFocus?.ClearValue(Control.BorderBrushProperty);
        _commandFocus = _lastCommandFocus = null;
        Commands.Visibility = Visibility.Collapsed;
        Visibility = Visibility.Collapsed;
    }

    internal void OpenMenu(IEnumerable<Entry> entries)
    {
        CancelHold();
        Menu.Visibility = Visibility.Visible;
        Button? first = Fill(Options, entries, out Button? current);
        _menuFocus = current ?? first;
        Highlight(_menuFocus);
    }

    internal void CloseMenu()
    {
        if (Menu.Visibility == Visibility.Collapsed) return;
        Options.Children.Clear();
        _menuFocus = null;
        Menu.Visibility = Visibility.Collapsed;
        Highlight(_commandFocus);
    }

    internal void Move(TvKey key)
    {
        if (Layer == TvPlayerLayer.Controls)
        {
            MoveCommandFocus(key);
            return;
        }

        var children = Options.Children;
        int index = _menuFocus == null ? -1 : children.IndexOf(_menuFocus);
        if (index < 0) return;
        int step = key is TvKey.Left or TvKey.Up ? -1 : 1;
        int next = Math.Clamp(index + step, 0, children.Count - 1);
        if (next == index) return;
        _menuFocus!.ClearValue(Control.BorderBrushProperty);
        _menuFocus = (Button)children[next];
        Highlight(_menuFocus);
    }

    private void MoveCommandFocus(TvKey key)
    {
        if (_commandFocus == null) return;
        if (IsProgressFocused)
        {
            if (key == TvKey.Down && _lastCommandFocus is { } command) SelectCommand(command);
            return;
        }

        var direction = key switch
        {
            TvKey.Left => FocusNavigationDirection.Left,
            TvKey.Right => FocusNavigationDirection.Right,
            TvKey.Up => FocusNavigationDirection.Up,
            _ => FocusNavigationDirection.Down
        };
        if (_commandFocus.PredictFocus(direction) is Button candidate && Commands.Children.Contains(candidate))
            SelectCommand(candidate);
        else if (key == TvKey.Up && ProgressFocus.IsVisible)
            SelectCommand(ProgressFocus);
    }

    private void SelectCommand(Button button)
    {
        if (Layer != TvPlayerLayer.Controls || ReferenceEquals(button, _commandFocus)) return;
        CancelHold();
        _commandFocus?.ClearValue(Control.BorderBrushProperty);
        _commandFocus = button;
        if (!IsProgressFocused) _lastCommandFocus = button;
        Highlight(button);
    }

    internal void Invoke()
    {
        if (SelectedButton?.Tag is Entry entry) entry.Run();
    }

    internal bool PressConfirm(bool repeat)
    {
        if (SelectedButton is not { Tag: Entry { Hold: not null } } button) return false;
        if (!repeat) BeginHold(button, keyboard: true);
        return true;
    }

    internal void ReleaseConfirm()
    {
        if (_holdKeyboard) FinishHold(runClick: true);
    }

    private void BeginHold(Button button, bool keyboard)
    {
        CancelHold();
        _holdButton = button;
        _holdKeyboard = keyboard;
        _holdStartedAt = Environment.TickCount64;
        _holdTimer.Start();
    }

    internal void CancelHold() => FinishHold(runClick: false);

    private void FinishHold(bool runClick)
    {
        _holdTimer.Stop();
        var button = _holdButton;
        bool invoke = runClick && !_holdTriggered && button == SelectedButton;
        bool longPress = Environment.TickCount64 - _holdStartedAt >= HoldMs;
        _holdButton = null;
        _holdKeyboard = _holdTriggered = false;
        if (button?.IsMouseCaptured == true) button.ReleaseMouseCapture();
        if (invoke && button?.Tag is Entry entry)
        {
            if (longPress && entry.Hold is { } hold) hold();
            else entry.Run();
        }
    }

    internal void UpdateLabel(int index, string label)
    {
        if (Commands.Children.Count > index && Commands.Children[index] is Button button)
            button.Content = label;
    }

    private Button? Fill(Panel panel, IEnumerable<Entry> entries, out Button? current)
    {
        panel.Children.Clear();
        current = null;
        foreach (Entry entry in entries)
        {
            var item = new Button
            {
                Tag = entry, Content = entry.Label, Style = (Style)FindResource("TvButton"),
                FontWeight = entry.Current ? FontWeights.Bold : FontWeights.Normal
            };
            item.Click += (_, _) =>
            {
                if (panel == Options) { _menuFocus = item; }
                else SelectCommand(item);
                entry.Run();
            };
            if (panel == Commands) item.GotKeyboardFocus += (_, _) => SelectCommand(item);
            if (entry.Hold != null)
            {
                item.ToolTip = "短按点赞，长按 2 秒一键三连";
                item.PreviewMouseLeftButtonDown += (_, args) =>
                {
                    SelectCommand(item);
                    if (_commandFocus != item) return;
                    BeginHold(item, keyboard: false);
                    if (!item.CaptureMouse()) { CancelHold(); return; }
                    args.Handled = true;
                };
                item.PreviewMouseLeftButtonUp += (_, args) =>
                {
                    if (_holdButton != item || _holdKeyboard) return;
                    FinishHold(runClick: item.IsMouseOver);
                    args.Handled = true;
                };
                item.LostMouseCapture += (_, _) => { if (_holdButton == item) CancelHold(); };
            }
            panel.Children.Add(item);
            if (entry.Current) current = item;
        }
        return panel.Children.OfType<Button>().FirstOrDefault();
    }

    private void Highlight(Button? button)
    {
        if (button == null) return;
        button.SetResourceReference(Control.BorderBrushProperty, "TvFocus");
        if (button.IsKeyboardFocused) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (!button.IsVisible || button != (Layer == TvPlayerLayer.Menu ? _menuFocus : _commandFocus)) return;
            button.Focus();
            button.BringIntoView();
        });
    }
}
