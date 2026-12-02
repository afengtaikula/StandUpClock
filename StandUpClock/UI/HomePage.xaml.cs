using System.Windows;
using System.Windows.Media;
using WpfPoint = System.Windows.Point;
using WpfSize = System.Windows.Size;

namespace StandUpClock.UI;

internal partial class HomePage : System.Windows.Controls.UserControl
{
    private readonly IAppBridge _bridge;
    private readonly Action _goToCamera;

    public HomePage(IAppBridge bridge, Action goToCamera)
    {
        _bridge = bridge;
        _goToCamera = goToCamera;
        InitializeComponent();
        Refresh();
    }

    public void Refresh()
    {
        var eng = _bridge.Engine;
        var s = _bridge.Settings;
        bool alerting = eng.Phase == Phase.Alerting;

        BtnNow.IsEnabled = !alerting;
        BtnPreview.IsEnabled = !alerting;
        BtnGoCal.IsEnabled = !alerting;

        double fraction;
        string ringBrushKey;
        if (alerting)
        {
            fraction = eng.LeaveProgress;
            bool active = (!eng.UsingFallback && s.DismissMode != DismissMode.LeaveKeyboard)
                ? eng.LastPosture is PostureState.Standing or PostureState.Away
                : false;

            if (eng.UsingFallback)
            {
                double left = Math.Max(0, s.LeaveSeconds * (1 - eng.LeaveProgress));
                TxtClock.Text = UiFormat.ShortClock(left);
                TxtRingSub.Text = "离开键鼠倒计时";
                SetBadge("摄像头不可用 · 兜底模式", "Warning", "WarningSoft");
                TxtHeadline.Text = "摄像头暂时不可用，离开键鼠即可消除红光";
                TxtDetail.Text = $"离开键鼠满 {UiFormat.Duration(s.LeaveSeconds)} 后红光消失";
                ringBrushKey = "Warning";
            }
            else if (s.DismissMode == DismissMode.CameraStandAndStretch)
            {
                TxtClock.Text = $"{eng.StretchReps} / {s.StretchTargetReps}";
                TxtRingSub.Text = "举手伸展次数";
                SetBadge("提醒中 · 举手伸展", "Danger", "DangerSoft");
                TxtHeadline.Text = "双手举过头顶伸展，完成后红光立刻消失";
                TxtDetail.Text = "每次举过头顶保持约 1 秒即计 1 次，不限升降桌高度";
                ringBrushKey = "Danger";
            }
            else if (s.DismissMode == DismissMode.CameraStandHold)
            {
                double left = Math.Max(0, s.StandSeconds - eng.StandAccumulated);
                TxtClock.Text = UiFormat.ShortClock(left);
                TxtRingSub.Text = active ? "站立活动剩余" : "请起身活动";
                if (active)
                {
                    SetBadge("已站立 ✓ · 红光已降至 10%", "Success", "SuccessSoft");
                    TxtHeadline.Text = "做得好！保持站立，期间可继续使用键鼠";
                    TxtDetail.Text = $"还需累计站立 {UiFormat.Duration(left)}，若提前坐下红光会重新亮起";
                    ringBrushKey = "Success";
                }
                else
                {
                    SetBadge("该起身活动了", "Danger", "DangerSoft");
                    TxtHeadline.Text = "时间到了，请站起来活动一下腰椎";
                    TxtDetail.Text = $"站起来后红光会立刻降到 10%，累计站满 {UiFormat.Duration(s.StandSeconds)} 自动结束";
                    ringBrushKey = "Danger";
                }
            }
            else
            {
                double left = Math.Max(0, s.LeaveSeconds * (1 - eng.LeaveProgress));
                TxtClock.Text = UiFormat.ShortClock(left);
                TxtRingSub.Text = "离开键鼠剩余";
                SetBadge("该起身活动了", "Danger", "DangerSoft");
                TxtHeadline.Text = "请离开键盘鼠标起身走动一下";
                TxtDetail.Text = $"连续离开键鼠 {UiFormat.Duration(s.LeaveSeconds)} 后红光消失";
                ringBrushKey = "Danger";
            }
        }
        else if (eng.IsLocked)
        {
            fraction = eng.CycleWorkSeconds > 0 ? eng.WorkElapsed / eng.CycleWorkSeconds : 0;
            TxtClock.Text = UiFormat.ShortClock(eng.Remaining);
            TxtRingSub.Text = "已暂停";
            SetBadge("锁屏暂停", "Neutral", "InputBg");
            TxtHeadline.Text = "电脑已锁屏，计时暂停中";
            TxtDetail.Text = "解锁后自动恢复计时";
            ringBrushKey = "Neutral";
        }
        else if (eng.IsAway)
        {
            fraction = 0;
            TxtClock.Text = UiFormat.ShortClock(s.WorkMinutes * 60);
            TxtRingSub.Text = "已离座";
            SetBadge("检测到离座", "Success", "SuccessSoft");
            TxtHeadline.Text = "你已自然离开座位，回来后自动重新计时";
            TxtDetail.Text = $"离开超过 {s.AwayResetMinutes} 分钟已记为休息";
            ringBrushKey = "Success";
        }
        else if (eng.IsStandingBreak)
        {
            fraction = eng.StandingBreakAccumulated / Math.Max(1, s.StandSeconds);
            double left = Math.Max(0, s.StandSeconds - eng.StandingBreakAccumulated);
            TxtClock.Text = UiFormat.ShortClock(left);
            TxtRingSub.Text = "即将归零重计";
            SetBadge("定时巡检 · 已站立 ✓", "Success", "SuccessSoft");
            TxtHeadline.Text = "检测到你正站立或离座，久坐倒计时已暂停";
            TxtDetail.Text = $"再保持 {UiFormat.Duration(left)} 将把本轮倒计时归零重计";
            ringBrushKey = "Success";
        }
        else
        {
            fraction = eng.CycleWorkSeconds > 0 ? eng.WorkElapsed / eng.CycleWorkSeconds : 0;
            TxtClock.Text = UiFormat.ShortClock(eng.Remaining);
            TxtRingSub.Text = eng.InPrewarn ? "即将提醒" : "距离下次起身";
            if (eng.InPrewarn)
            {
                SetBadge("预警阶段", "Warning", "WarningSoft");
                TxtHeadline.Text = "还有不到 1 分钟，准备收尾手头工作";
                ringBrushKey = "Warning";
            }
            else
            {
                SetBadge("工作中", "Accent", "AccentSoft");
                TxtHeadline.Text = "保持良好坐姿，定时起身保护腰椎";
                ringBrushKey = "Accent";
            }
            string checkHint = s.DismissMode != DismissMode.LeaveKeyboard && s.PeriodicCheckMinutes > 0
                ? $" · 每 {s.PeriodicCheckMinutes} 分钟巡检一次"
                : "";
            TxtDetail.Text = $"每 {s.WorkMinutes} 分钟提醒 · {UiFormat.DismissModeName(s.DismissMode)}{checkHint}";
        }

        RingArc.Stroke = (System.Windows.Media.Brush)FindResource(ringBrushKey);
        DrawRing(fraction);

        // Today summary cards
        var today = eng.Today;
        double workSec = 0, entSec = 0, otherSec = 0;
        if (today.Apps != null)
        {
            foreach (var a in today.Apps.Values)
            {
                switch (AppUsageTracker.GetCategory(a.ProcessName, s))
                {
                    case AppCategory.Work: workSec += a.Seconds; break;
                    case AppCategory.Entertainment: entSec += a.Seconds; break;
                    default: otherSec += a.Seconds; break;
                }
            }
        }
        double totalApps = workSec + entSec + otherSec;
        ValWork.Text = UiFormat.Duration(workSec);
        SubWork.Text = totalApps > 0 ? $"占比 {workSec / totalApps * 100:F0}%" : "暂无记录";
        ValEnt.Text = UiFormat.Duration(entSec);
        SubEnt.Text = totalApps > 0 ? $"占比 {entSec / totalApps * 100:F0}%" : "暂无记录";
        ValAct.Text = UiFormat.Duration(today.ActivitySeconds);
        SubAct.Text = $"今日起身 {today.StandCount} 次";
        ValSit.Text = UiFormat.Duration(today.LongestSittingSeconds);
        SubSit.Text = $"累计久坐 {UiFormat.Duration(today.SittingSeconds)}";

        // Calibration status strip
        TxtModeLine.Text = $"当前消除方式：{UiFormat.DismissModeName(s.DismissMode)}";
        if (s.DismissMode == DismissMode.LeaveKeyboard)
        {
            TxtCalLine.Text = "当前未使用摄像头，通过离开键盘鼠标解除红光";
            BtnGoCal.Visibility = Visibility.Collapsed;
        }
        else if (s.Calibration.IsCalibrated)
        {
            string mode = s.Calibration.UseBackgroundMatching ? "升降桌背景 + 人体高度双识别" : "人体高度识别";
            TxtCalLine.Text = $"摄像头 #{s.CameraIndex} 已校准（{mode}）";
            BtnGoCal.Content = "查看 / 重新校准";
            BtnGoCal.Visibility = Visibility.Visible;
        }
        else
        {
            TxtCalLine.Text = "摄像头尚未校准，建议先完成 10 秒两步校准以适配你的升降桌";
            BtnGoCal.Content = "立即校准 →";
            BtnGoCal.Visibility = Visibility.Visible;
        }
    }

    private void SetBadge(string text, string fgKey, string bgKey)
    {
        TxtBadge.Text = text;
        TxtBadge.Foreground = (System.Windows.Media.Brush)FindResource(fgKey);
        BadgeBg.Background = (System.Windows.Media.Brush)FindResource(bgKey);
    }

    private void DrawRing(double fraction)
    {
        fraction = Math.Clamp(fraction, 0, 0.9999);
        if (fraction < 0.005)
        {
            RingArc.Data = Geometry.Empty;
            return;
        }
        double cx = 85, cy = 85, r = 79;
        double angle = fraction * 2 * Math.PI - Math.PI / 2;
        var start = new WpfPoint(cx, cy - r);
        var end = new WpfPoint(cx + r * Math.Cos(angle), cy + r * Math.Sin(angle));
        bool large = fraction > 0.5;
        var fig = new PathFigure { StartPoint = start, IsClosed = false };
        fig.Segments.Add(new ArcSegment(end, new WpfSize(r, r), 0, large, SweepDirection.Clockwise, true));
        RingArc.Data = new PathGeometry(new[] { fig });
    }

    private void OnTriggerNow(object sender, RoutedEventArgs e)
    {
        _bridge.TriggerAlertNow();
        Refresh();
    }

    private void OnPreviewGlow(object sender, RoutedEventArgs e) => _bridge.PreviewGlow(_bridge.Settings);

    private void OnGoCalibrate(object sender, RoutedEventArgs e) => _goToCamera();
}
