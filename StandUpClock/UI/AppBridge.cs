namespace StandUpClock.UI;

/// <summary>Live bridge between the WPF MainWindow/pages and the core tray engine.</summary>
internal interface IAppBridge
{
    AppSettings Settings { get; }
    ReminderEngine Engine { get; }
    TaskStore Tasks { get; }
    bool IsAlerting { get; }

    void TriggerAlertNow();
    void PreviewGlow(AppSettings tempSettings);
    void PreviewSound(int volume);
    void ApplySettings();
    void ApplyDesktopTaskSettings(bool recreateWidget);
    void SnapDesktopWidget(string corner);
    void SetCalibrating(bool active);
    void RequestExit();
}

internal static class UiFormat
{
    public static string Duration(double seconds)
    {
        seconds = Math.Max(0, seconds);
        if (seconds < 60) return $"{Math.Round(seconds):F0} 秒";
        if (seconds < 3600) return $"{(int)(seconds / 60)} 分 {(int)(seconds % 60)} 秒";
        return $"{(int)(seconds / 3600)} 小时 {(int)(seconds % 3600 / 60)} 分";
    }

    public static string ShortClock(double seconds)
    {
        seconds = Math.Max(0, seconds);
        int total = (int)Math.Ceiling(seconds);
        int h = total / 3600, m = (total % 3600) / 60, s = total % 60;
        return h > 0 ? $"{h:D2}:{m:D2}:{s:D2}" : $"{m:D2}:{s:D2}";
    }

    public static string DismissModeName(DismissMode m) => m switch
    {
        DismissMode.CameraStandHold => "升降桌 / 摄像头识别站立",
        DismissMode.CameraStandAndStretch => "举手伸展解锁",
        _ => "仅离开键鼠",
    };
}
