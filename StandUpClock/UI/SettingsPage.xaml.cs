using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using WpfButton = System.Windows.Controls.Button;

namespace StandUpClock.UI;

internal partial class SettingsPage : System.Windows.Controls.UserControl
{
    public sealed record CategoryRuleRow(string ProcessName, string Summary);

    private readonly IAppBridge _bridge;
    private readonly Action<ThemeMode> _applyTheme;
    private bool _loading;

    public SettingsPage(IAppBridge bridge, Action<ThemeMode> applyTheme)
    {
        _bridge = bridge;
        _applyTheme = applyTheme;
        InitializeComponent();
        LoadFromSettings();
    }

    public void LoadFromSettings()
    {
        _loading = true;
        var s = _bridge.Settings;

        RadStandHold.IsChecked = s.DismissMode == DismissMode.CameraStandHold;
        RadStretch.IsChecked = s.DismissMode == DismissMode.CameraStandAndStretch;
        RadLeaveKb.IsChecked = s.DismissMode == DismissMode.LeaveKeyboard;

        SldStandSec.Value = Math.Clamp(s.StandSeconds, 15, 600);
        SldStretchReps.Value = Math.Clamp(s.StretchTargetReps, 1, 15);
        SldPeriodic.Value = Math.Clamp(s.PeriodicCheckMinutes, 0, 15);
        SldLeaveSec.Value = Math.Clamp(s.LeaveSeconds, 15, 600);

        SldWorkMin.Value = Math.Clamp(s.WorkMinutes, 5, 120);
        SldPrewarn.Value = Math.Clamp(s.PrewarnSeconds, 0, 300);
        SldAwayReset.Value = Math.Clamp(s.AwayResetMinutes, 1, 20);

        TxtGlowHex.Text = s.GlowColor;
        SldThickness.Value = Math.Clamp(s.GlowMaxThickness, 40, 360);
        SldOpacity.Value = Math.Clamp(s.GlowMaxOpacity, 20, 100);
        SldEscalate.Value = Math.Clamp(s.EscalateMinutes, 1, 15);
        ChkExcludeCapture.IsChecked = s.ExcludeFromCapture;

        ChkFallbackSound.IsChecked = s.FallbackSound;
        ChkAlwaysSound.IsChecked = s.AlwaysSound;
        SldVolume.Value = Math.Clamp(s.SoundVolume, 0, 100);
        SldSoundInt.Value = Math.Clamp(s.SoundIntervalSeconds, 5, 120);
        CmbLed.SelectedIndex = s.FallbackLed switch
        {
            LedKey.ScrollLock => 1,
            LedKey.NumLock => 2,
            LedKey.CapsLock => 3,
            _ => 0,
        };

        CmbTheme.SelectedIndex = s.Theme switch
        {
            ThemeMode.Light => 1,
            ThemeMode.Dark => 2,
            _ => 0,
        };
        ChkAutoStart.IsChecked = s.AutoStart;

        _loading = false;
        UpdateLabelsAndVisibility();
        RefreshCategoryRules();
        RefreshLock();
    }

    public void RefreshLock()
    {
        bool locked = _bridge.IsAlerting;
        ContentStack.IsEnabled = !locked;
        BtnSave.IsEnabled = !locked;
        BtnResetForm.IsEnabled = !locked;
        TxtSaveHint.Text = locked ? "提醒进行中，完成起身活动后解锁设置修改" : "修改后点击“保存设置”生效";
    }

    public void RefreshCategoryRules()
    {
        var list = _bridge.Settings.AppCategories
            .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Select(kv => new CategoryRuleRow(kv.Key, $"{kv.Key}  →  {AppUsageTracker.CategoryLabel(kv.Value)}"))
            .ToList();
        ListCatRules.ItemsSource = list;
        TxtNoCustomRules.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateLabelsAndVisibility()
    {
        LblStandSec.Text = $"{(int)SldStandSec.Value} 秒";
        LblStretchReps.Text = $"{(int)SldStretchReps.Value} 次";
        LblPeriodic.Text = (int)SldPeriodic.Value == 0 ? "关闭" : $"每 {(int)SldPeriodic.Value} 分钟";
        LblLeaveSec.Text = $"{(int)SldLeaveSec.Value} 秒";
        LblWorkMin.Text = $"{(int)SldWorkMin.Value} 分钟";
        LblPrewarn.Text = (int)SldPrewarn.Value == 0 ? "不预警" : $"{(int)SldPrewarn.Value} 秒";
        LblAwayReset.Text = $"{(int)SldAwayReset.Value} 分钟";
        LblThickness.Text = $"{(int)SldThickness.Value} px";
        LblOpacity.Text = $"{(int)SldOpacity.Value}%";
        LblEscalate.Text = $"{(int)SldEscalate.Value} 分钟";
        LblVolume.Text = $"{(int)SldVolume.Value}%";
        LblSoundInt.Text = $"{(int)SldSoundInt.Value} 秒";

        bool isStand = RadStandHold.IsChecked == true;
        bool isStretch = RadStretch.IsChecked == true;
        PanelStandSec.Visibility = isStand ? Visibility.Visible : Visibility.Collapsed;
        PanelStretchReps.Visibility = isStretch ? Visibility.Visible : Visibility.Collapsed;
        PanelPeriodic.Visibility = (isStand || isStretch) ? Visibility.Visible : Visibility.Collapsed;
    }

    private AppSettings Collect(AppSettings s)
    {
        s.DismissMode = RadStandHold.IsChecked == true ? DismissMode.CameraStandHold
            : RadStretch.IsChecked == true ? DismissMode.CameraStandAndStretch
            : DismissMode.LeaveKeyboard;
        s.StandSeconds = (int)SldStandSec.Value;
        s.StretchTargetReps = (int)SldStretchReps.Value;
        s.PeriodicCheckMinutes = (int)SldPeriodic.Value;
        s.LeaveSeconds = (int)SldLeaveSec.Value;
        s.WorkMinutes = (int)SldWorkMin.Value;
        s.PrewarnSeconds = (int)SldPrewarn.Value;
        s.AwayResetMinutes = (int)SldAwayReset.Value;
        s.GlowColor = string.IsNullOrWhiteSpace(TxtGlowHex.Text) ? "#FF2A1A" : TxtGlowHex.Text.Trim();
        s.GlowMaxThickness = (int)SldThickness.Value;
        s.GlowMaxOpacity = (int)SldOpacity.Value;
        s.EscalateMinutes = (int)SldEscalate.Value;
        s.ExcludeFromCapture = ChkExcludeCapture.IsChecked == true;
        s.FallbackSound = ChkFallbackSound.IsChecked == true;
        s.AlwaysSound = ChkAlwaysSound.IsChecked == true;
        s.SoundVolume = (int)SldVolume.Value;
        s.SoundIntervalSeconds = (int)SldSoundInt.Value;
        s.FallbackLed = CmbLed.SelectedIndex switch
        {
            1 => LedKey.ScrollLock,
            2 => LedKey.NumLock,
            3 => LedKey.CapsLock,
            _ => LedKey.None,
        };
        s.Theme = SelectedTheme();
        s.AutoStart = ChkAutoStart.IsChecked == true;
        s.Clamp();
        return s;
    }

    private ThemeMode SelectedTheme() => CmbTheme.SelectedIndex switch
    {
        1 => ThemeMode.Light,
        2 => ThemeMode.Dark,
        _ => ThemeMode.System,
    };

    private void OnModeChanged(object sender, RoutedEventArgs e)
    {
        if (!_loading && IsLoaded) UpdateLabelsAndVisibility();
    }

    private void OnSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_loading && IsLoaded) UpdateLabelsAndVisibility();
    }

    private void OnColorPreset(object sender, RoutedEventArgs e)
    {
        if (sender is WpfButton b && b.Tag is string hex)
            TxtGlowHex.Text = hex;
    }

    private void OnPreviewGlow(object sender, RoutedEventArgs e) =>
        _bridge.PreviewGlow(Collect(_bridge.Settings.Clone()));

    private void OnPreviewSound(object sender, RoutedEventArgs e) =>
        _bridge.PreviewSound((int)SldVolume.Value);

    private void OnThemePreview(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading && IsLoaded)
            _applyTheme(SelectedTheme());
    }

    private void OnOpenDataDir(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(Storage.Dir);
            Process.Start(new ProcessStartInfo("explorer.exe", Storage.Dir) { UseShellExecute = true });
        }
        catch (Exception ex) { Log.Error("open data dir", ex); }
    }

    private void OnOpenLog(object sender, RoutedEventArgs e)
    {
        try
        {
            var path = Path.Combine(Storage.Dir, "app.log");
            if (File.Exists(path))
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex) { Log.Error("open log", ex); }
    }

    private void OnAddCategoryRule(object sender, RoutedEventArgs e)
    {
        var proc = (TxtNewProc.Text ?? "").Trim().ToLowerInvariant();
        if (proc.EndsWith(".exe")) proc = proc[..^4];
        if (string.IsNullOrWhiteSpace(proc)) return;
        var label = (CmbNewCat.SelectedItem as ComboBoxItem)?.Content as string ?? "工作";
        _bridge.Settings.AppCategories[proc] = AppUsageTracker.ParseCategoryLabel(label);
        _bridge.Settings.Save();
        TxtNewProc.Text = "";
        RefreshCategoryRules();
    }

    private void OnRemoveCategoryRule(object sender, RoutedEventArgs e)
    {
        if (sender is WpfButton b && b.Tag is string proc)
        {
            _bridge.Settings.AppCategories.Remove(proc);
            _bridge.Settings.Save();
            RefreshCategoryRules();
        }
    }

    private void OnReset(object sender, RoutedEventArgs e)
    {
        LoadFromSettings();
        _applyTheme(_bridge.Settings.Theme);
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        if (_bridge.IsAlerting) return;
        Collect(_bridge.Settings);
        _bridge.ApplySettings();
        _applyTheme(_bridge.Settings.Theme);
        TxtSaveHint.Text = $"已保存（{DateTime.Now:HH:mm:ss}）";
    }
}
