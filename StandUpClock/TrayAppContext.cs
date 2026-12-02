using System.Diagnostics;
using System.Windows.Forms.Integration;
using Microsoft.Win32;
using StandUpClock.UI;

namespace StandUpClock;

/// <summary>The app: tray icon + main loop. MainWindow only opens when the user explicitly clicks the tray.</summary>
internal sealed class TrayAppContext : ApplicationContext, IAppBridge
{
    private readonly AppSettings _settings;
    private readonly AppState _state;
    private readonly ReminderEngine _engine;
    private readonly TaskStore _tasks;
    private readonly InputTracker _input = new();
    private readonly GlowOverlay _overlay = new();
    private readonly GlowAnimator _animator = new();
    private readonly AlertSignals _signals = new();
    private readonly CameraMonitor _camera = new();
    private readonly AppUsageTracker _appTracker = new();

    private readonly NotifyIcon _tray;
    private readonly ToolStripMenuItem _miStatus, _miToday, _miOpen, _miTasks, _miDesktopWidget, _miStats, _miNow, _miCalibrate, _miSettings, _miExit;
    private readonly System.Windows.Forms.Timer _timer = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private double _lastTick;
    private double _lastSave;
    private double _lastTrayUpdate = -10;
    private string _trayIconKey = "";
    private Icon? _currentIcon;
    private MainWindow? _mainWindow;
    private DesktopTaskWidget? _desktopWidget;

    private GlowStyle? _previewStyle;
    private double _previewUntil;

    private bool _periodicCamActive;
    private double _nextPeriodicCheck;
    private double _periodicCamStart;
    private double _periodicSeatedConfirm;
    private bool _calibrating;

    public TrayAppContext()
    {
        _settings = AppSettings.Load();
        _state = AppState.Load();
        _engine = new ReminderEngine(_settings, _state);
        _tasks = new TaskStore(_settings);
        ThemeManager.EnsureAppResources(_settings.Theme);

        _miStatus = new ToolStripMenuItem { Enabled = false };
        _miToday = new ToolStripMenuItem { Enabled = false };
        _miOpen = new ToolStripMenuItem("打开主界面", null, (_, _) => OpenMainWindow(AppPage.Home))
        {
            Font = new Font(SystemFonts.MenuFont ?? Control.DefaultFont, FontStyle.Bold),
        };
        _miTasks = new ToolStripMenuItem("事项规划…", null, (_, _) => OpenMainWindow(AppPage.Tasks));
        _miDesktopWidget = new ToolStripMenuItem("显示桌面事项", null, (_, _) =>
        {
            _settings.DesktopTasks.Enabled = !_settings.DesktopTasks.Enabled;
            ApplyDesktopTaskSettings(recreateWidget: false);
        });
        _miStats = new ToolStripMenuItem("数据统计…", null, (_, _) => OpenMainWindow(AppPage.Stats));
        _miCalibrate = new ToolStripMenuItem("摄像头与校准…", null, (_, _) => OpenMainWindow(AppPage.Camera));
        _miSettings = new ToolStripMenuItem("设置与规则…", null, (_, _) => OpenMainWindow(AppPage.Settings));
        _miNow = new ToolStripMenuItem("现在就起身活动", null, (_, _) => TriggerAlertNow());
        _miExit = new ToolStripMenuItem("退出", null, (_, _) => ExitApp());

        var menu = new ContextMenuStrip();
        menu.Items.AddRange(new ToolStripItem[]
        {
            _miStatus, _miToday, new ToolStripSeparator(),
            _miOpen, _miTasks, _miDesktopWidget, _miStats, _miCalibrate, _miSettings, new ToolStripSeparator(),
            _miNow, new ToolStripSeparator(), _miExit,
        });
        menu.Opening += (_, _) => UpdateMenu();

        _tray = new NotifyIcon { ContextMenuStrip = menu, Text = "起身钟", Visible = true };
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) OpenMainWindow(AppPage.Home); };

        _engine.AlertStarted += OnAlertStarted;
        _engine.AlertCompleted += OnAlertCompleted;
        _engine.PeriodicBreakReset += () => StopPeriodicCamera("standing/away break completed, countdown reset");
        _engine.Restore();
        _state.Save();
        ScheduleNextPeriodicCheck();

        AutoStart.Apply(_settings.AutoStart);
        SyncDesktopWidget(recreate: false);

        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
        SystemEvents.SessionEnding += OnSessionEnding;

        _timer.Tick += (_, _) => Tick();
        _timer.Interval = 1000;
        _timer.Start();
        Tick();
        Log.Info("started");
    }

    private double Now => _clock.Elapsed.TotalSeconds;

    private void Tick()
    {
        try { TickCore(); }
        catch (Exception ex) { Log.Error("tick", ex); }
    }

    private void TickCore()
    {
        double now = Now;
        double dt = Math.Clamp(now - _lastTick, 0, 2.0); // never count big gaps (sleep, hangs)
        _lastTick = now;

        _input.Poll(_signals.LastInjectTick);
        int quns = SystemProbe.NotificationState();
        bool exclusive = SystemProbe.IsExclusiveFullscreen(quns);

        bool presence = false;
        if (_engine.Phase == Phase.Working && _input.IdleSeconds >= _settings.AwayResetMinutes * 60)
            presence = SystemProbe.IsFullscreenActivity(quns) || SystemProbe.DisplayRequired();

        ManagePeriodicCamera(now, dt);

        var camSnap = _camera.Snapshot;
        _engine.Tick(dt, _input.IdleSeconds, presence, camSnap.IsRunning ? camSnap : null);

        // ---- foreground app usage tracking ----
        if (!_engine.IsLocked && !_engine.IsAway && dt > 0)
        {
            if (_appTracker.GetActiveApp() is { } app)
            {
                _engine.Today.RecordApp(app.ProcessName, app.DisplayName, dt);
                if (exclusive && !_settings.AppCategories.ContainsKey(app.ProcessName))
                {
                    _settings.AppCategories[app.ProcessName] = AppCategory.Entertainment;
                    _settings.Save();
                }
            }
        }

        // ---- glow ----
        GlowTarget target;
        var style = GlowStyle.From(_settings);
        if (_previewStyle is { } ps && now < _previewUntil)
        {
            target = new GlowTarget(GlowMode.Preview);
            style = ps;
        }
        else
        {
            _previewStyle = null;
            if (_engine.Phase == Phase.Alerting && !_engine.IsLocked)
            {
                bool activeBreak = (_settings.DismissMode != DismissMode.LeaveKeyboard && !_engine.UsingFallback)
                    ? _engine.LastPosture is PostureState.Standing or PostureState.Away
                    : _input.IdleSeconds >= 3.0;
                target = new GlowTarget(GlowMode.Alert, _engine.AlertElapsed, _engine.LeaveProgress, activeBreak);
            }
            else if (_engine.InPrewarn)
                target = new GlowTarget(GlowMode.Prewarn);
            else
                target = new GlowTarget(GlowMode.Off);
        }

        var (thick, opacity) = _animator.Step(dt, target, _settings);
        if (exclusive)
            _overlay.Hide();   // can't be drawn over exclusive fullscreen; don't even try
        else
            _overlay.Update(style, thick, opacity);

        // ---- non-visual signals ----
        bool alerting = _engine.Phase == Phase.Alerting && !_engine.IsLocked;
        bool sound = alerting && ((exclusive && _settings.FallbackSound) || _settings.AlwaysSound);
        bool led = alerting && exclusive && _settings.FallbackLed != LedKey.None;
        _signals.Tick(sound, led, _settings);

        // ---- tray ----
        if (now - _lastTrayUpdate >= 1.0)
        {
            _lastTrayUpdate = now;
            UpdateTray();
        }

        if (now - _lastSave >= 15)
        {
            _lastSave = now;
            _state.Save();
            _tasks.EnsureDateRollover(notify: true);
        }

        // Fast frames only while something is animating; moderate cadence during periodic check.
        int interval = (_animator.Active || alerting || target.Mode != GlowMode.Off) ? 40
            : _periodicCamActive ? 250
            : 1000;
        if (_timer.Interval != interval) _timer.Interval = interval;
    }

    private void ScheduleNextPeriodicCheck()
    {
        _nextPeriodicCheck = _settings.PeriodicCheckMinutes > 0
            ? Now + _settings.PeriodicCheckMinutes * 60.0
            : double.MaxValue;
    }

    private void StopPeriodicCamera(string reason)
    {
        if (_periodicCamActive)
        {
            _periodicCamActive = false;
            _periodicSeatedConfirm = 0;
            if (_engine.Phase == Phase.Working)
                _camera.Stop();
            Log.Info($"periodic check ended ({reason})");
        }
        ScheduleNextPeriodicCheck();
    }

    private void ManagePeriodicCamera(double now, double dt)
    {
        bool eligible = _engine.Phase == Phase.Working
                        && !_engine.IsLocked
                        && !_engine.IsAway
                        && !_calibrating
                        && _settings.DismissMode != DismissMode.LeaveKeyboard
                        && _settings.PeriodicCheckMinutes > 0;

        if (!eligible)
        {
            if (_periodicCamActive) StopPeriodicCamera("not eligible");
            return;
        }

        if (!_periodicCamActive)
        {
            if (now >= _nextPeriodicCheck)
            {
                _periodicCamActive = true;
                _periodicCamStart = now;
                _periodicSeatedConfirm = 0;
                _camera.Start(_settings.CameraIndex, _settings.Calibration);
                Log.Info("periodic posture check started");
            }
            return;
        }

        var snap = _camera.Snapshot;
        if (snap.IsAvailable)
        {
            if (snap.Posture == PostureState.Seated)
            {
                _periodicSeatedConfirm += dt;
                if (_periodicSeatedConfirm >= 1.2)
                    StopPeriodicCamera("user is seated");
            }
            else if (snap.Posture is PostureState.Standing or PostureState.Away)
            {
                _periodicSeatedConfirm = 0;
                // Keep camera open until StandSeconds is reached (ReminderEngine fires PeriodicBreakReset)
                // or user sits back down.
            }
            else if (now - _periodicCamStart > 8.0)
            {
                StopPeriodicCamera("posture unknown timeout");
            }
        }
        else if (now - _periodicCamStart > 4.5)
        {
            StopPeriodicCamera($"camera unavailable: {snap.UnavailableReason}");
        }
    }

    private void UpdateTray()
    {
        string key;
        Func<Icon> make;
        if (_engine.Phase == Phase.Alerting)
        {
            bool bright = ((int)Now % 2) == 0;
            key = $"A{bright}";
            make = () => TrayIcons.Alert(bright);
        }
        else
        {
            double f = _engine.CycleWorkSeconds > 0 ? _engine.WorkElapsed / _engine.CycleWorkSeconds : 0;
            int q = (int)Math.Round(Math.Clamp(f, 0, 1) * 48);
            bool away = _engine.IsAway || _engine.IsLocked;
            key = $"W{q}{away}";
            make = () => TrayIcons.Working(q / 48.0, away);
        }
        if (key != _trayIconKey)
        {
            _trayIconKey = key;
            var old = _currentIcon;
            _currentIcon = make();
            _tray.Icon = _currentIcon;
            old?.Dispose();
        }

        var text = StatusText() + "\n" + TodayText();
        _tray.Text = text.Length > 127 ? text[..127] : text;
    }

    private string StatusText()
    {
        if (_engine.Phase == Phase.Alerting)
        {
            if (_engine.UsingFallback)
            {
                double left = Math.Max(0, _settings.LeaveSeconds * (1 - _engine.LeaveProgress));
                return $"该起身了！（摄像头不可用，离开键鼠 {FormatDuration(left)} 后消失）";
            }
            if (_settings.DismissMode == DismissMode.CameraStandHold)
            {
                double left = Math.Max(0, _settings.StandSeconds - _engine.StandAccumulated);
                return _engine.LastPosture switch
                {
                    PostureState.Standing => $"已检测到站立 ✓ 还需站立 {FormatDuration(left)}",
                    PostureState.Away => $"已检测到离座 ✓ 剩余 {FormatDuration(left)}",
                    _ => $"该起身了！请站起来（可继续用键鼠），累计 {FormatDuration(left)}",
                };
            }
            if (_settings.DismissMode == DismissMode.CameraStandAndStretch)
            {
                return $"该起身了！请站立并双手举过头顶伸展（{_engine.StretchReps}/{_settings.StretchTargetReps} 次）";
            }
            double kbLeft = Math.Max(0, _settings.LeaveSeconds * (1 - _engine.LeaveProgress));
            return $"该起身了！离开键鼠 {FormatDuration(kbLeft)} 后红光消失";
        }
        if (_engine.IsLocked) return "已锁屏，计时暂停";
        if (_engine.IsAway) return "检测到你已离开，回来后重新计时";
        if (_engine.IsStandingBreak)
        {
            double left = Math.Max(0, _settings.StandSeconds - _engine.StandingBreakAccumulated);
            return $"检测到你已站立/离座，再保持 {FormatDuration(left)} 将归零重计";
        }
        return $"工作中，还有 {FormatDuration(_engine.Remaining)} 提醒起身";
    }

    private string TodayText()
    {
        var t = _engine.Today;
        return $"今日：起身 {t.StandCount} 次 · 坐了 {FormatDuration(t.SittingSeconds)} · 最长连坐 {FormatDuration(t.LongestSittingSeconds)}";
    }

    private static string FormatDuration(double seconds)
    {
        seconds = Math.Max(0, seconds);
        if (seconds < 60) return $"{Math.Ceiling(seconds):F0} 秒";
        if (seconds < 3600) return $"{Math.Ceiling(seconds / 60):F0} 分钟";
        return $"{(int)(seconds / 3600)} 小时 {(int)(seconds % 3600 / 60)} 分";
    }

    private void UpdateMenu()
    {
        bool alerting = _engine.Phase == Phase.Alerting;
        _miStatus.Text = StatusText();
        _miToday.Text = TodayText();
        _miDesktopWidget.Checked = _settings.DesktopTasks.Enabled;
        _miNow.Enabled = !alerting;
        // No escape hatches while the reminder is active.
        _miCalibrate.Enabled = !alerting;
        _miCalibrate.Text = alerting ? "校准摄像头…（提醒期间锁定）"
            : (_settings.Calibration.IsCalibrated ? "重新校准摄像头坐姿/站姿…" : "校准摄像头坐姿/站姿（建议先校准）…");
        _miSettings.Enabled = !alerting;
        _miSettings.Text = alerting ? "设置…（提醒期间锁定）" : "设置…";
        _miExit.Enabled = !alerting;
        _miExit.Text = alerting ? "退出（提醒期间锁定）" : "退出";
    }

    private void OnAlertStarted()
    {
        _periodicCamActive = false;
        if (_settings.DismissMode != DismissMode.LeaveKeyboard && !_engine.IsLocked)
            _camera.Start(_settings.CameraIndex, _settings.Calibration);
    }

    private void OnAlertCompleted()
    {
        _periodicCamActive = false;
        _camera.Stop();
        _signals.Stop();
        ScheduleNextPeriodicCheck();
    }

    // ---- IAppBridge ----
    AppSettings IAppBridge.Settings => _settings;
    ReminderEngine IAppBridge.Engine => _engine;
    TaskStore IAppBridge.Tasks => _tasks;
    bool IAppBridge.IsAlerting => _engine.Phase == Phase.Alerting;
    public void TriggerAlertNow() { _engine.TriggerNow(); Tick(); }
    public void PreviewSound(int volume) => _signals.PlayChime(volume);
    public void RequestExit() => ExitApp();

    public void ApplyDesktopTaskSettings(bool recreateWidget)
    {
        _settings.DesktopTasks.Clamp();
        _settings.Save();
        SyncDesktopWidget(recreateWidget);
    }

    public void SnapDesktopWidget(string corner)
    {
        if (!_settings.DesktopTasks.Enabled)
        {
            _settings.DesktopTasks.Enabled = true;
            SyncDesktopWidget(recreate: false);
        }
        _desktopWidget?.SnapToCorner(corner);
    }

    private void SyncDesktopWidget(bool recreate)
    {
        if (!_settings.DesktopTasks.Enabled)
        {
            if (_desktopWidget != null)
            {
                _desktopWidget.ForceClose();
                _desktopWidget = null;
            }
            return;
        }

        if (_desktopWidget != null && (recreate || _desktopWidget.ActiveStyle != _settings.DesktopTasks.Style))
        {
            _desktopWidget.ForceClose();
            _desktopWidget = null;
        }

        if (_desktopWidget == null)
        {
            _desktopWidget = new DesktopTaskWidget(
                _settings,
                _tasks,
                openTasksPage: () => OpenMainWindow(AppPage.Tasks),
                saveSettings: () => _settings.Save());
            _desktopWidget.Show();
        }
        else
        {
            _desktopWidget.ApplyVisualStyle();
            _desktopWidget.ApplyLayerMode();
        }
    }

    public void SetCalibrating(bool active)
    {
        _calibrating = active;
        if (active) StopPeriodicCamera("calibration page active");
        else ScheduleNextPeriodicCheck();
    }

    private void OpenMainWindow(AppPage page)
    {
        if (_mainWindow == null)
        {
            _mainWindow = new MainWindow(this);
            ElementHost.EnableModelessKeyboardInterop(_mainWindow);
        }
        _mainWindow.ShowAndFocus(page);
    }

    public void ApplySettings()
    {
        _settings.Clamp();
        _settings.Save();
        AutoStart.Apply(_settings.AutoStart);
        _overlay.InvalidateLayout();
        if (!_periodicCamActive) ScheduleNextPeriodicCheck();
        Log.Info("settings saved");
        Tick();
    }

    public void PreviewGlow(AppSettings temp)
    {
        if (_engine.Phase == Phase.Alerting) return;
        _previewStyle = GlowStyle.From(temp);
        _previewUntil = Now + 3;
        Tick();
    }

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect)
        {
            _camera.Stop();
            _engine.OnLock();
        }
        else if (e.Reason is SessionSwitchReason.SessionUnlock or SessionSwitchReason.ConsoleConnect or SessionSwitchReason.RemoteConnect)
        {
            _engine.OnUnlock();
            if (_engine.Phase == Phase.Alerting && _settings.DismissMode != DismissMode.LeaveKeyboard)
                _camera.Start(_settings.CameraIndex, _settings.Calibration);
            _overlay.InvalidateLayout();
            _desktopWidget?.ApplyBoundsFromSettings();
            _desktopWidget?.ApplyLayerMode();
        }
        Tick();
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend)
        {
            _camera.Stop();
            _engine.OnLock();
            _state.Save();
        }
        else if (e.Mode == PowerModes.Resume)
        {
            _engine.OnUnlock();
            if (_engine.Phase == Phase.Alerting && _settings.DismissMode != DismissMode.LeaveKeyboard)
                _camera.Start(_settings.CameraIndex, _settings.Calibration);
            _overlay.InvalidateLayout();
        }
    }

    private void OnDisplayChanged(object? sender, EventArgs e)
    {
        _overlay.InvalidateLayout();
        _desktopWidget?.ApplyBoundsFromSettings();
        _desktopWidget?.ApplyLayerMode();
        Tick();
    }

    private void OnSessionEnding(object? sender, SessionEndingEventArgs e) => _state.Save();

    private void ExitApp()
    {
        if (_engine.Phase == Phase.Alerting) return;
        ExitThread();
    }

    protected override void ExitThreadCore()
    {
        _timer.Stop();
        _state.Save();
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        SystemEvents.SessionEnding -= OnSessionEnding;
        _mainWindow?.ForceClose();
        _desktopWidget?.ForceClose();
        _camera.Dispose();
        _signals.Dispose();
        _overlay.Dispose();
        _tray.Visible = false;
        _tray.Dispose();
        _currentIcon?.Dispose();
        Log.Info("exit");
        base.ExitThreadCore();
    }
}
