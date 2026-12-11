using System;
using System.Windows;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace BiliDesk.Views;

public partial class PlayerWindow : FluentWindow
{
    // ------------------------------------------------------------ Toast

    private System.Windows.Threading.DispatcherTimer? _localToastTimer;

    /// <summary>
    /// 播放器窗口内的轻提示(投币成功 / 已加入稍后再看 / 关注成功…)。
    /// 订阅的是全局 <see cref="Services.Svc.Toast"/> 的 Shown 事件(见 Ctor/Lifetime)。
    /// </summary>
    private void OnToast(string msg) => Dispatcher.BeginInvoke(new Action(() =>
    {
        if (_closing) return;
        var border = IsTvPresentation ? TvToastBorder : LocalToastBorder;
        var label = IsTvPresentation ? TvToastText : LocalToastText;
        label.Text = msg;
        border.Visibility = Visibility.Visible;
        // ★ 淡入前必须先摘掉上一次的动画 + 归位: 连发两条 Toast 时(投币成功又来一条提示),
        //   上一次的淡出动画可能还挂着。不摘的话新淡入的起点读到的是"动画当前值"
        //   (可能已经是 0), 于是这条 Toast 是从 0 淡到 0.95 —— **等于看不见**。
        border.BeginAnimation(OpacityProperty, null);
        border.Opacity = 0.95;
        border.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0.95, 1, TimeSpan.FromMilliseconds(160))
            { FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop });
        _localToastTimer?.Stop();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.4) };
        _localToastTimer = timer;
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            var a = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(280))
            { FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop };
            a.Completed += (_, _) =>
            {
                // ★ 淡出结束后把动画摘掉并归位: 不摘的话 Opacity 被动画钉在 0,
                //   下一条 Toast 即使 Visible 也完全不显示(整块透明)。
                if (!ReferenceEquals(_localToastTimer, timer)) return;
                border.BeginAnimation(OpacityProperty, null);
                border.Opacity = 0.95;
                border.Visibility = Visibility.Collapsed;
            };
            border.BeginAnimation(OpacityProperty, a);
        };
        timer.Start();
    }));
}
