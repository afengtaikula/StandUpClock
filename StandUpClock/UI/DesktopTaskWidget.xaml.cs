using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using MediaColor = System.Windows.Media.Color;
using WpfPoint = System.Windows.Point;

namespace StandUpClock.UI;

internal partial class DesktopTaskWidget : Window
{
    private const int WM_WINDOWPOSCHANGED = 0x0047;

    private readonly AppSettings _settings;
    private readonly TaskStore _store;
    private readonly Action _openTasksPage;
    private readonly Action _saveSettings;
    private readonly DesktopWidgetStyle _activeStyle;

    private readonly DispatcherTimer _singleClickTimer = new() { Interval = TimeSpan.FromMilliseconds(280) };
    private readonly DispatcherTimer _longPressTimer = new() { Interval = TimeSpan.FromMilliseconds(200) };

    private HwndSource? _hwndSource;
    private LiquidGlassGpuBackdrop? _gpuBackdrop;
    private bool _collapsed;
    private double _expandedHeight;
    private bool _closing;

    private bool _pressingAction;
    private bool _didDragAction;
    private Native.POINT _dragStartCursor;
    private double _dragStartLeft;
    private double _dragStartTop;
    private double _dragDpiScale = 1.0;
    private DateTime _actionDownUtc = DateTime.MinValue;
    private DateTime _lastShortClickUtc = DateTime.MinValue;

    public DesktopWidgetStyle ActiveStyle => _activeStyle;

    public DesktopTaskWidget(
        AppSettings settings,
        TaskStore store,
        Action openTasksPage,
        Action saveSettings)
    {
        _settings = settings;
        _store = store;
        _openTasksPage = openTasksPage;
        _saveSettings = saveSettings;
        _activeStyle = settings.DesktopTasks.Style;

        AllowsTransparency = true;

        InitializeComponent();

        _singleClickTimer.Tick += (_, _) =>
        {
            _singleClickTimer.Stop();
            ToggleCollapse();
        };

        _longPressTimer.Tick += (_, _) =>
        {
            _longPressTimer.Stop();
            if (_pressingAction && Mouse.LeftButton == MouseButtonState.Pressed)
            {
                _didDragAction = true;
                _singleClickTimer.Stop();
                _lastShortClickUtc = DateTime.MinValue;
            }
        };

        BtnAction.MouseEnter += (_, _) =>
        {
            bool dark = ThemeManager.IsDarkActive;
            BtnAction.Background = new SolidColorBrush(dark
                ? MediaColor.FromArgb(42, 255, 255, 255)
                : MediaColor.FromArgb(30, 15, 23, 42));
            AnimateActionOpacity(1.0);
        };
        BtnAction.MouseLeave += (_, _) =>
        {
            BtnAction.Background = System.Windows.Media.Brushes.Transparent;
            AnimateActionOpacity(0.62);
        };

        SourceInitialized += OnSourceInitialized;
        Loaded += (_, _) => SyncGpuBackdrop();
        LocationChanged += (_, _) => SyncGpuBackdrop();
        SizeChanged += (_, _) => SyncGpuBackdrop();
        _store.TasksChanged += OnTasksChanged;

        ApplyBoundsFromSettings();
        ApplyVisualStyle();
        RefreshTasks();
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        // Hide from taskbar and Alt+Tab
        long ex = Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE).ToInt64();
        ex |= Native.WS_EX_TOOLWINDOW;
        ex &= ~Native.WS_EX_APPWINDOW;
        Native.SetWindowLongPtr(hwnd, Native.GWL_EXSTYLE, new IntPtr(ex));

        _hwndSource = HwndSource.FromHwnd(hwnd);
        _hwndSource?.AddHook(WndProc);

        if (_activeStyle == DesktopWidgetStyle.FrostedGlass)
        {
            // Exclude WPF UI layer from DXGI Desktop Duplication so GPU backdrop never captures our own text
            Native.SetWindowDisplayAffinity(hwnd, Native.WDA_EXCLUDEFROMCAPTURE);
            _gpuBackdrop = new LiquidGlassGpuBackdrop(hwnd);
            _gpuBackdrop.Start();
        }

        ApplyLayerMode();
        SyncGpuBackdrop();
    }

    public void ApplyLayerMode()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        bool bottom = _settings.DesktopTasks.Layer == DesktopWidgetLayer.DesktopBottom;
        if (bottom)
        {
            Topmost = false;
            try
            {
                IntPtr shellOwner = Native.FindDesktopShellOwner();
                if (shellOwner != IntPtr.Zero)
                {
                    Native.SetWindowLongPtr(hwnd, Native.GWLP_HWNDPARENT, shellOwner);
                    if (_gpuBackdrop != null && _gpuBackdrop.Handle != IntPtr.Zero)
                        Native.SetWindowLongPtr(_gpuBackdrop.Handle, Native.GWLP_HWNDPARENT, shellOwner);
                }
            }
            catch { }

            Native.SetWindowPos(hwnd, Native.HWND_BOTTOM, 0, 0, 0, 0,
                Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
            _gpuBackdrop?.SyncZOrder(hwnd, bottomLayer: true);
        }
        else
        {
            try
            {
                Native.SetWindowLongPtr(hwnd, Native.GWLP_HWNDPARENT, IntPtr.Zero);
                if (_gpuBackdrop != null && _gpuBackdrop.Handle != IntPtr.Zero)
                    Native.SetWindowLongPtr(_gpuBackdrop.Handle, Native.GWLP_HWNDPARENT, IntPtr.Zero);
            }
            catch { }
            Topmost = true;
            Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, 0, 0, 0, 0,
                Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
            _gpuBackdrop?.SyncZOrder(hwnd, bottomLayer: false);
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Native.WM_WINDOWPOSCHANGING &&
            _settings.DesktopTasks.Layer == DesktopWidgetLayer.DesktopBottom)
        {
            var wp = Marshal.PtrToStructure<Native.WINDOWPOS>(lParam);
            if ((wp.flags & Native.SWP_NOZORDER) == 0)
            {
                wp.hwndInsertAfter = Native.HWND_BOTTOM;
                Marshal.StructureToPtr(wp, lParam, true);
            }
        }
        else if (msg == WM_WINDOWPOSCHANGED && _gpuBackdrop != null)
        {
            SyncGpuBackdrop();
        }
        return IntPtr.Zero;
    }

    public void ApplyBoundsFromSettings()
    {
        var cfg = _settings.DesktopTasks;
        cfg.Clamp();

        Width = cfg.Width;
        _expandedHeight = cfg.Height;
        Height = _collapsed ? CollapsedHeight() : cfg.Height;

        var work = SystemParameters.WorkArea;
        double left = double.IsNaN(cfg.Left) ? work.Right - Width - 28 : cfg.Left;
        double top = double.IsNaN(cfg.Top) ? work.Top + 28 : cfg.Top;

        double vLeft = SystemParameters.VirtualScreenLeft;
        double vTop = SystemParameters.VirtualScreenTop;
        double vRight = vLeft + SystemParameters.VirtualScreenWidth;
        double vBottom = vTop + SystemParameters.VirtualScreenHeight;

        Left = Math.Clamp(left, vLeft + 4, Math.Max(vLeft + 4, vRight - 80));
        Top = Math.Clamp(top, vTop + 4, Math.Max(vTop + 4, vBottom - 60));

        SyncGpuBackdrop();
    }

    private double CollapsedHeight() => Math.Max(50, Math.Round(_settings.DesktopTasks.FontSize * 1.25) + 38);

    public void SnapToCorner(string corner)
    {
        var work = SystemParameters.WorkArea;
        const double margin = 28;
        switch (corner)
        {
            case "TopLeft":
                Left = work.Left + margin;
                Top = work.Top + margin;
                break;
            case "TopRight":
                Left = work.Right - Width - margin;
                Top = work.Top + margin;
                break;
            case "BottomLeft":
                Left = work.Left + margin;
                Top = work.Bottom - Height - margin;
                break;
            case "BottomRight":
                Left = work.Right - Width - margin;
                Top = work.Bottom - Height - margin;
                break;
        }
        _settings.DesktopTasks.Left = Left;
        _settings.DesktopTasks.Top = Top;
        _saveSettings();
        SyncGpuBackdrop();
    }

    public void ApplyVisualStyle()
    {
        var cfg = _settings.DesktopTasks;
        bool dark = ThemeManager.IsDarkActive;
        bool minimal = _activeStyle == DesktopWidgetStyle.MinimalText;

        HeaderTitle.FontSize = Math.Round(cfg.FontSize * 1.15);
        HeaderProgress.FontSize = Math.Max(10, cfg.FontSize - 1);
        LongTermHeader.FontSize = Math.Max(11, cfg.FontSize - 1);
        EmptyHint.FontSize = Math.Max(11, cfg.FontSize - 1);
        if (_collapsed) Height = CollapsedHeight();

        var primaryFg = new SolidColorBrush(dark
            ? MediaColor.FromRgb(246, 249, 253)
            : MediaColor.FromRgb(15, 23, 42));
        var mutedFg = new SolidColorBrush(dark
            ? MediaColor.FromRgb(210, 220, 234)
            : MediaColor.FromRgb(64, 78, 98));

        HeaderTitle.Foreground = primaryFg;
        HeaderProgress.Foreground = mutedFg;
        EmptyHint.Foreground = mutedFg;
        LongTermHeader.Foreground = mutedFg;
        SectionDivider.Background = primaryFg;
        ActionIconPath.Stroke = primaryFg;

        LiquidGlassImage.Visibility = Visibility.Collapsed;
        LiquidGlassImage.Source = null;

        if (minimal)
        {
            var shadow = new DropShadowEffect
            {
                Color = dark ? Colors.Black : Colors.White,
                BlurRadius = 5,
                ShadowDepth = 1,
                Opacity = dark ? 0.80 : 0.88,
            };
            shadow.Freeze();
            HeaderTitle.Effect = shadow;
            HeaderProgress.Effect = shadow;
            LongTermHeader.Effect = shadow;
            EmptyHint.Effect = shadow;
            BtnAction.Effect = shadow;

            RootCard.CornerRadius = new CornerRadius(14);
            RootCard.BorderThickness = new Thickness(0);
            RootCard.Background = cfg.Locked
                ? System.Windows.Media.Brushes.Transparent
                : new SolidColorBrush(dark
                    ? MediaColor.FromArgb(55, 15, 23, 42)
                    : MediaColor.FromArgb(70, 255, 255, 255));

            UnlockDashedBorder.Visibility = cfg.Locked ? Visibility.Collapsed : Visibility.Visible;
            UnlockDashedBorder.Stroke = new SolidColorBrush(dark
                ? MediaColor.FromRgb(96, 165, 250)
                : MediaColor.FromRgb(37, 99, 235));
        }
        else
        {
            DropShadowEffect? textShadow = null;
            if (cfg.BackgroundOpacity < 28)
            {
                textShadow = new DropShadowEffect
                {
                    Color = dark ? Colors.Black : Colors.White,
                    BlurRadius = 4,
                    ShadowDepth = 0.5,
                    Opacity = dark ? 0.65 : 0.72,
                };
                textShadow.Freeze();
            }
            HeaderTitle.Effect = textShadow;
            HeaderProgress.Effect = textShadow;
            LongTermHeader.Effect = textShadow;
            EmptyHint.Effect = textShadow;
            BtnAction.Effect = textShadow;

            UnlockDashedBorder.Visibility = Visibility.Collapsed;
            RootCard.CornerRadius = new CornerRadius(20);
            RootCard.BorderThickness = new Thickness(0);
            // Tiny near-zero alpha keeps WPF hit-testing active over the 60 FPS GPU DirectComposition glass surface
            RootCard.Background = new SolidColorBrush(MediaColor.FromArgb(1, 0, 0, 0));

            SyncGpuBackdrop();
        }

        UnlockHint.Visibility = cfg.Locked ? Visibility.Collapsed : Visibility.Visible;
        UnlockHint.Background = new SolidColorBrush(dark
            ? MediaColor.FromArgb(80, 59, 130, 246)
            : MediaColor.FromArgb(38, 37, 99, 235));
        UnlockHintText.Foreground = primaryFg;
        UpdateResizeThumbVisibility();

        RefreshTasks();
    }

    private void SyncGpuBackdrop()
    {
        if (_closing || _gpuBackdrop == null || _activeStyle != DesktopWidgetStyle.FrostedGlass) return;
        if (!IsLoaded || ActualWidth < 8 || ActualHeight < 8) return;

        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;

            var dpi = VisualTreeHelper.GetDpi(this);
            double scale = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
            var screenOrigin = PointToScreen(new WpfPoint(0, 0));
            int sx = (int)Math.Round(screenOrigin.X);
            int sy = (int)Math.Round(screenOrigin.Y);
            int wPx = Math.Max(16, (int)Math.Round(ActualWidth * scale));
            int hPx = Math.Max(16, (int)Math.Round(ActualHeight * scale));

            var cfg = _settings.DesktopTasks;
            _gpuBackdrop.UpdateState(
                hwnd, sx, sy, wPx, hPx, scale,
                cfg.BackgroundOpacity,
                ThemeManager.IsDarkActive,
                unlockedBorder: !cfg.Locked,
                bottomLayer: cfg.Layer == DesktopWidgetLayer.DesktopBottom,
                visible: IsVisible);
        }
        catch (Exception ex)
        {
            Log.Error("sync gpu backdrop", ex);
        }
    }

    private void OnTasksChanged()
    {
        if (_closing) return;
        Dispatcher.BeginInvoke(RefreshTasks);
    }

    public void RefreshTasks()
    {
        var cfg = _settings.DesktopTasks;
        bool dark = ThemeManager.IsDarkActive;
        bool minimal = _activeStyle == DesktopWidgetStyle.MinimalText;
        bool useTextShadow = minimal || cfg.BackgroundOpacity < 28;
        int delayMs = cfg.SinkCompletedToBottom ? 390 : 120;

        var todayItems = _store.GetTodayTasks(cfg.SinkCompletedToBottom);
        int doneCount = todayItems.Count(x => x.IsCompleted);
        HeaderProgress.Text = todayItems.Count > 0 ? $"{doneCount}/{todayItems.Count}" : "";

        TodayPanel.Children.Clear();
        foreach (var item in todayItems)
        {
            var row = new TaskCheckRow();
            string? badge = item.IsCarriedOver ? "顺延" : null;
            row.Bind(item, cfg.FontSize, dark, useTextShadow, delayMs, badge, badgeUrgent: false);
            row.Toggled += OnRowToggled;
            TodayPanel.Children.Add(row);
        }

        var pinnedLongTerm = cfg.ShowLongTermOnDesktop
            ? _store.GetPinnedDesktopLongTermTasks(cfg.SinkCompletedToBottom)
            : new List<TaskItem>();

        EmptyHint.Visibility = (todayItems.Count == 0 && pinnedLongTerm.Count == 0)
            ? Visibility.Visible
            : Visibility.Collapsed;

        LongTermPanel.Children.Clear();
        if (pinnedLongTerm.Count > 0)
        {
            LongTermSection.Visibility = Visibility.Visible;
            var today = DateTime.Today;
            foreach (var item in pinnedLongTerm)
            {
                var row = new TaskCheckRow();
                int? days = item.DaysRemaining(today);
                string? badge = null;
                bool urgent = false;
                if (days is { } d)
                {
                    if (d < 0) { badge = $"逾期 {-d} 天"; urgent = !item.IsCompleted; }
                    else if (d == 0) { badge = "今天截止"; urgent = !item.IsCompleted; }
                    else if (d == 1) { badge = "明天"; urgent = !item.IsCompleted; }
                    else { badge = $"剩 {d} 天"; }
                }
                row.Bind(item, cfg.FontSize, dark, useTextShadow, delayMs, badge, urgent);
                row.Toggled += OnRowToggled;
                LongTermPanel.Children.Add(row);
            }
        }
        else
        {
            LongTermSection.Visibility = Visibility.Collapsed;
        }
    }

    private void OnRowToggled(string id, bool completed)
    {
        _store.SetCompleted(id, completed);
    }

    // ==================== UNIFIED 4-WAY ARROW BUTTON GESTURES ====================
    // Manual screen-coordinate drag (works reliably on inactive DesktopBottom windows right after startup)

    private void OnActionMouseDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        _pressingAction = true;
        _didDragAction = false;
        _actionDownUtc = DateTime.UtcNow;

        Native.GetCursorPos(out _dragStartCursor);
        _dragStartLeft = Left;
        _dragStartTop = Top;
        var dpi = VisualTreeHelper.GetDpi(this);
        _dragDpiScale = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;

        BtnAction.CaptureMouse();
        _longPressTimer.Stop();
        _longPressTimer.Start();
    }

    private void OnActionMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_pressingAction) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            EndActionDrag(save: _didDragAction);
            return;
        }

        Native.GetCursorPos(out var cur);
        double dxPx = cur.X - _dragStartCursor.X;
        double dyPx = cur.Y - _dragStartCursor.Y;

        if (!_didDragAction && (Math.Abs(dxPx) > 4 || Math.Abs(dyPx) > 4))
        {
            _didDragAction = true;
            _longPressTimer.Stop();
            _singleClickTimer.Stop();
            _lastShortClickUtc = DateTime.MinValue;
        }

        if (_didDragAction)
        {
            Left = _dragStartLeft + dxPx / _dragDpiScale;
            Top = _dragStartTop + dyPx / _dragDpiScale;
        }
    }

    private void OnActionMouseUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        // If EndActionDrag already completed during MouseMove on release, never treat it as a click!
        if (!_pressingAction) return;

        bool wasDrag = _didDragAction || (DateTime.UtcNow - _actionDownUtc).TotalMilliseconds >= 190;
        EndActionDrag(save: _didDragAction);

        if (wasDrag) return;

        var now = DateTime.UtcNow;
        if ((now - _lastShortClickUtc).TotalMilliseconds <= 320)
        {
            // Genuine double-click -> open TasksPage without collapsing
            _singleClickTimer.Stop();
            _lastShortClickUtc = DateTime.MinValue;
            _openTasksPage();
        }
        else
        {
            // First short click -> wait briefly to distinguish from double-click, then collapse/expand
            _lastShortClickUtc = now;
            _singleClickTimer.Stop();
            _singleClickTimer.Start();
        }
    }

    private void EndActionDrag(bool save)
    {
        _longPressTimer.Stop();
        _pressingAction = false;
        _didDragAction = false;
        if (BtnAction.IsMouseCaptured) BtnAction.ReleaseMouseCapture();

        if (save)
        {
            _settings.DesktopTasks.Left = Left;
            _settings.DesktopTasks.Top = Top;
            _saveSettings();
            SyncGpuBackdrop();
        }
    }

    private void ToggleCollapse()
    {
        _collapsed = !_collapsed;
        ListScroller.Visibility = _collapsed ? Visibility.Collapsed : Visibility.Visible;
        Height = _collapsed ? CollapsedHeight() : _expandedHeight;
        UpdateResizeThumbVisibility();
        SyncGpuBackdrop();
    }

    private void UpdateResizeThumbVisibility()
    {
        bool canResize = !_collapsed && (_activeStyle == DesktopWidgetStyle.FrostedGlass || !_settings.DesktopTasks.Locked);
        ResizeThumb.Visibility = canResize ? Visibility.Visible : Visibility.Collapsed;
        ResizeThumb.Opacity = (_activeStyle == DesktopWidgetStyle.FrostedGlass && _settings.DesktopTasks.Locked) ? 0.45 : 0.9;
    }

    private void AnimateActionOpacity(double target)
    {
        BtnAction.BeginAnimation(OpacityProperty,
            new DoubleAnimation(target, TimeSpan.FromMilliseconds(150))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    private void OnBackgroundMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;
        if (_settings.DesktopTasks.Locked) return;
        if (IsInsideInteractiveChild(e.OriginalSource as DependencyObject)) return;

        try
        {
            DragMove();
            _settings.DesktopTasks.Left = Left;
            _settings.DesktopTasks.Top = Top;
            _saveSettings();
            SyncGpuBackdrop();
        }
        catch { }
    }

    private static bool IsInsideInteractiveChild(DependencyObject? d)
    {
        while (d != null)
        {
            if (d is TaskCheckRow or System.Windows.Controls.Button or Thumb) return true;
            if (d is FrameworkElement fe && fe.Name == "BtnAction") return true;
            d = VisualTreeHelper.GetParent(d);
        }
        return false;
    }

    private void OnResizeDelta(object sender, DragDeltaEventArgs e)
    {
        if (_collapsed) return;
        if (_activeStyle != DesktopWidgetStyle.FrostedGlass && _settings.DesktopTasks.Locked) return;
        Width = Math.Clamp(Width + e.HorizontalChange, 220, 1200);
        Height = Math.Clamp(Height + e.VerticalChange, 180, 1200);
        _expandedHeight = Height;
    }

    private void OnResizeCompleted(object sender, DragCompletedEventArgs e)
    {
        _settings.DesktopTasks.Width = Math.Round(Width);
        _settings.DesktopTasks.Height = Math.Round(_expandedHeight);
        _saveSettings();
        SyncGpuBackdrop();
    }

    public void ForceClose()
    {
        _closing = true;
        _singleClickTimer.Stop();
        _longPressTimer.Stop();
        _store.TasksChanged -= OnTasksChanged;
        _hwndSource?.RemoveHook(WndProc);
        _gpuBackdrop?.Dispose();
        _gpuBackdrop = null;
        Close();
    }
}
