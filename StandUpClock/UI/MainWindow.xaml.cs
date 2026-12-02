using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using WpfBrush = System.Windows.Media.Brush;

namespace StandUpClock.UI;

internal enum AppPage { Home, Tasks, Stats, Camera, Settings }

internal partial class MainWindow : Window
{
    private readonly IAppBridge _bridge;
    private readonly HomePage _homePage;
    private readonly TasksPage _tasksPage;
    private readonly StatsPage _statsPage;
    private readonly CameraPage _cameraPage;
    private readonly SettingsPage _settingsPage;
    private readonly DispatcherTimer _uiTimer = new() { Interval = TimeSpan.FromSeconds(1) };

    private bool _allowClose;
    private bool _isStatsVisible;

    public MainWindow(IAppBridge bridge)
    {
        _bridge = bridge;
        ThemeManager.EnsureAppResources(_bridge.Settings.Theme, this);
        InitializeComponent();

        _homePage = new HomePage(_bridge, () => Navigate(AppPage.Camera));
        _tasksPage = new TasksPage(_bridge);
        _statsPage = new StatsPage(_bridge);
        _cameraPage = new CameraPage(_bridge);
        _settingsPage = new SettingsPage(_bridge, mode =>
        {
            ThemeManager.EnsureAppResources(mode, this);
            _bridge.ApplyDesktopTaskSettings(recreateWidget: false);
            _tasksPage.RefreshAll();
        });

        PageHost.Content = _homePage;

        SourceInitialized += (_, _) => ThemeManager.ApplyTitleBar(this, ThemeManager.IsDarkActive);
        SystemEvents.UserPreferenceChanged += OnSystemPreferenceChanged;

        _uiTimer.Tick += (_, _) => RefreshLiveUi();
        _uiTimer.Start();
        RefreshLiveUi();
    }

    public void Navigate(AppPage page)
    {
        switch (page)
        {
            case AppPage.Home: NavHome.IsChecked = true; break;
            case AppPage.Tasks: NavTasks.IsChecked = true; break;
            case AppPage.Stats: NavStats.IsChecked = true; break;
            case AppPage.Camera: NavCamera.IsChecked = true; break;
            case AppPage.Settings: NavSettings.IsChecked = true; break;
        }
        ApplyPage(page);
    }

    public void ShowAndFocus(AppPage? page = null)
    {
        if (page is { } p) Navigate(p);
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        if (NavCamera.IsChecked == true) _cameraPage.Activate();
        RefreshLiveUi();
    }

    public void ForceClose()
    {
        _allowClose = true;
        _uiTimer.Stop();
        SystemEvents.UserPreferenceChanged -= OnSystemPreferenceChanged;
        _cameraPage.Deactivate();
        _cameraPage.DisposeCamera();
        Close();
    }

    private void OnNavChecked(object sender, RoutedEventArgs e)
    {
        if (PageHost == null || _homePage == null) return;

        if (sender == NavHome) ApplyPage(AppPage.Home);
        else if (sender == NavTasks) ApplyPage(AppPage.Tasks);
        else if (sender == NavStats) ApplyPage(AppPage.Stats);
        else if (sender == NavCamera) ApplyPage(AppPage.Camera);
        else if (sender == NavSettings) ApplyPage(AppPage.Settings);
    }

    private void ApplyPage(AppPage page)
    {
        if (PageHost == null || _homePage == null) return;

        bool wasCamera = PageHost.Content == _cameraPage;
        if (wasCamera && page != AppPage.Camera)
            _cameraPage.Deactivate();

        _isStatsVisible = page == AppPage.Stats;

        switch (page)
        {
            case AppPage.Home:
                PageHost.Content = _homePage;
                _homePage.Refresh();
                break;
            case AppPage.Tasks:
                PageHost.Content = _tasksPage;
                _tasksPage.RefreshAll();
                break;
            case AppPage.Stats:
                PageHost.Content = _statsPage;
                _statsPage.ReloadDates();
                _statsPage.Refresh();
                break;
            case AppPage.Camera:
                PageHost.Content = _cameraPage;
                if (IsVisible) _cameraPage.Activate();
                break;
            case AppPage.Settings:
                PageHost.Content = _settingsPage;
                _settingsPage.LoadFromSettings();
                break;
        }
    }

    private void RefreshLiveUi()
    {
        if (!IsVisible) return;

        var eng = _bridge.Engine;
        bool alerting = eng.Phase == Phase.Alerting;
        AlertBanner.Visibility = alerting ? Visibility.Visible : Visibility.Collapsed;
        BtnSideExit.IsEnabled = !alerting;

        // Sidebar status pill
        if (alerting)
        {
            SideDot.Fill = (WpfBrush)FindResource("Danger");
            SideStatus.Text = $"提醒中 · {eng.LeaveProgress * 100:F0}%";
        }
        else if (eng.IsStandingBreak)
        {
            SideDot.Fill = (WpfBrush)FindResource("Success");
            SideStatus.Text = "站立巡检中 ✓";
        }
        else if (eng.IsLocked || eng.IsAway)
        {
            SideDot.Fill = (WpfBrush)FindResource("Neutral");
            SideStatus.Text = eng.IsLocked ? "已锁屏" : "已离座";
        }
        else
        {
            SideDot.Fill = (WpfBrush)FindResource(eng.InPrewarn ? "Warning" : "Accent");
            SideStatus.Text = $"工作中 · {UiFormat.ShortClock(eng.Remaining)}";
        }

        if (PageHost.Content == _homePage) _homePage.Refresh();
        else if (_isStatsVisible) _statsPage.Refresh();
        else if (PageHost.Content == _cameraPage) _cameraPage.RefreshLock();
        else if (PageHost.Content == _settingsPage) _settingsPage.RefreshLock();
    }

    private void OnSystemPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (_bridge.Settings.Theme == ThemeMode.System)
            Dispatcher.BeginInvoke(() =>
            {
                ThemeManager.EnsureAppResources(ThemeMode.System, this);
                _bridge.ApplyDesktopTaskSettings(recreateWidget: false);
                _tasksPage.RefreshAll();
            });
    }

    private void OnHideToTray(object sender, RoutedEventArgs e)
    {
        _cameraPage.Deactivate();
        Hide();
    }

    private void OnExitClick(object sender, RoutedEventArgs e)
    {
        if (!_bridge.IsAlerting) _bridge.RequestExit();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowClose)
        {
            // Closing the window minimizes silently back to the tray (never quits by accident).
            e.Cancel = true;
            _cameraPage.Deactivate();
            Hide();
            return;
        }
        base.OnClosing(e);
    }
}
