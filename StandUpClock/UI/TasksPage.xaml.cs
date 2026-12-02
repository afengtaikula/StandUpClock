using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using MediaColor = System.Windows.Media.Color;
using WpfBrush = System.Windows.Media.Brush;
using WpfButton = System.Windows.Controls.Button;
using WpfUserControl = System.Windows.Controls.UserControl;

namespace StandUpClock.UI;

internal partial class TasksPage : WpfUserControl
{
    private readonly IAppBridge _bridge;
    private bool _loading;
    private DateTime _calMonth = new(DateTime.Today.Year, DateTime.Today.Month, 1);
    private DateTime _selectedDate = DateTime.Today;

    public TasksPage(IAppBridge bridge)
    {
        _bridge = bridge;
        InitializeComponent();

        TxtNewToday.TextChanged += (_, _) =>
            TodayPlaceholder.Visibility = string.IsNullOrEmpty(TxtNewToday.Text) ? Visibility.Visible : Visibility.Collapsed;
        TxtPlanTitle.TextChanged += (_, _) =>
            PlanPlaceholder.Visibility = string.IsNullOrEmpty(TxtPlanTitle.Text) ? Visibility.Visible : Visibility.Collapsed;

        DpDueDate.SelectedDate = DateTime.Today.AddDays(7);
        _bridge.Tasks.TasksChanged += OnStoreChanged;

        RefreshAll();
    }

    private void OnStoreChanged()
    {
        Dispatcher.BeginInvoke(RefreshAll);
    }

    public void RefreshAll()
    {
        LoadControlsFromSettings();
        RefreshTodayTab();
        RefreshCalendarTab();
    }

    private void LoadControlsFromSettings()
    {
        _loading = true;
        var cfg = _bridge.Settings.DesktopTasks;

        ChkDesktopEnabled.IsChecked = cfg.Enabled;
        UpdateLockButtonLabels();

        ChkSinkQuick.IsChecked = cfg.SinkCompletedToBottom;
        ChkSinkCompleted.IsChecked = cfg.SinkCompletedToBottom;
        ChkAutoCarryOver.IsChecked = cfg.AutoCarryOver;
        ChkShowLongTerm.IsChecked = cfg.ShowLongTermOnDesktop;

        RadStyleMinimal.IsChecked = cfg.Style == DesktopWidgetStyle.MinimalText;
        RadStyleFrosted.IsChecked = cfg.Style == DesktopWidgetStyle.FrostedGlass;

        RadLayerBottom.IsChecked = cfg.Layer == DesktopWidgetLayer.DesktopBottom;
        RadLayerTop.IsChecked = cfg.Layer == DesktopWidgetLayer.AlwaysOnTop;

        SldBgOpacity.Value = cfg.BackgroundOpacity;
        LblBgOpacity.Text = $"{cfg.BackgroundOpacity}%";
        SldFontSize.Value = cfg.FontSize;
        LblFontSize.Text = $"{cfg.FontSize} px";

        _loading = false;
    }

    private void UpdateLockButtonLabels()
    {
        bool locked = _bridge.Settings.DesktopTasks.Locked;
        BtnQuickLock.Content = locked ? "解锁拖拽区域" : "锁定桌面位置 ✓";
        BtnSettingsLock.Content = locked ? "解锁拖拽与缩放" : "锁定桌面位置 ✓";
    }

    private void OnSubTabChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || PanelToday == null) return;
        PanelToday.Visibility = TabToday.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelCalendar.Visibility = TabCalendar.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelDesktop.Visibility = TabDesktop.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

        if (TabCalendar.IsChecked == true) RefreshCalendarTab();
        else if (TabDesktop.IsChecked == true) LoadControlsFromSettings();
    }

    // ==================== TAB 1: TODAY ====================

    private void RefreshTodayTab()
    {
        var today = DateTime.Today;
        LblTodayDate.Text = $"今日待办 · {today:M月d日} ({ChineseWeekday(today.DayOfWeek)})";

        var cfg = _bridge.Settings.DesktopTasks;
        var items = _bridge.Tasks.GetTodayTasks(cfg.SinkCompletedToBottom);
        int done = items.Count(x => x.IsCompleted);
        LblTodayProgress.Text = items.Count > 0 ? $"已完成 {done} / {items.Count}" : "";

        TodayListPanel.Children.Clear();
        TodayEmptyText.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        bool dark = ThemeManager.IsDarkActive;
        int delayMs = cfg.SinkCompletedToBottom ? 380 : 120;

        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            TodayListPanel.Children.Add(BuildManageTaskRow(
                item,
                badge: item.IsCarriedOver ? "昨日顺延" : null,
                badgeUrgent: false,
                dark: dark,
                delayMs: delayMs,
                showReorder: true,
                canUp: i > 0,
                canDown: i < items.Count - 1,
                currentList: items,
                showPin: false));
        }

        var pinned = _bridge.Tasks.GetPinnedDesktopLongTermTasks(cfg.SinkCompletedToBottom);
        TodayPinnedPanel.Children.Clear();
        if (pinned.Count > 0)
        {
            TodayPinnedCard.Visibility = Visibility.Visible;
            foreach (var item in pinned)
            {
                var (badge, urgent) = FormatCountdownBadge(item, today);
                TodayPinnedPanel.Children.Add(BuildManageTaskRow(
                    item, badge, urgent, dark, delayMs,
                    showReorder: false, canUp: false, canDown: false, currentList: null, showPin: true));
            }
        }
        else
        {
            TodayPinnedCard.Visibility = Visibility.Collapsed;
        }
    }

    private UIElement BuildManageTaskRow(
        TaskItem item,
        string? badge,
        bool badgeUrgent,
        bool dark,
        int delayMs,
        bool showReorder,
        bool canUp,
        bool canDown,
        List<TaskItem>? currentList,
        bool showPin)
    {
        var grid = new Grid { Margin = new Thickness(0, 2, 0, 2) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var checkRow = new TaskCheckRow();
        checkRow.Bind(item, 13, dark, minimalShadow: false, delayCommitMs: delayMs, badgeText: badge, badgeUrgent: badgeUrgent);
        checkRow.Toggled += (id, completed) => _bridge.Tasks.SetCompleted(id, completed);
        Grid.SetColumn(checkRow, 0);
        grid.Children.Add(checkRow);

        var actions = new StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0),
        };

        if (showPin)
        {
            var btnPin = MakeMiniActionButton(item.PinToDesktop ? "📌 桌面" : "置顶桌面",
                item.PinToDesktop ? "点击取消桌面显示" : "点击固定到桌面显示",
                highlight: item.PinToDesktop);
            btnPin.Click += (_, _) => _bridge.Tasks.TogglePin(item.Id);
            actions.Children.Add(btnPin);
        }

        if (showReorder && currentList != null)
        {
            var btnUp = MakeMiniActionButton("↑", "上移");
            btnUp.IsEnabled = canUp;
            btnUp.Click += (_, _) => _bridge.Tasks.MoveOrder(item.Id, -1, currentList);
            actions.Children.Add(btnUp);

            var btnDown = MakeMiniActionButton("↓", "下移");
            btnDown.IsEnabled = canDown;
            btnDown.Click += (_, _) => _bridge.Tasks.MoveOrder(item.Id, 1, currentList);
            actions.Children.Add(btnDown);
        }

        var btnDel = MakeMiniActionButton("✕", "删除");
        btnDel.Click += (_, _) => _bridge.Tasks.Delete(item.Id);
        actions.Children.Add(btnDel);

        Grid.SetColumn(actions, 1);
        grid.Children.Add(actions);
        return grid;
    }

    private WpfButton MakeMiniActionButton(string text, string tooltip, bool highlight = false)
    {
        var btn = new WpfButton
        {
            Content = text,
            ToolTip = tooltip,
            FontSize = 11.5,
            Padding = new Thickness(7, 3, 7, 3),
            Margin = new Thickness(3, 0, 0, 0),
            Cursor = System.Windows.Input.Cursors.Hand,
            Style = (Style)FindResource("SecondaryButton"),
        };
        if (highlight)
        {
            btn.Foreground = (WpfBrush)FindResource("Accent");
            btn.BorderBrush = (WpfBrush)FindResource("Accent");
        }
        return btn;
    }

    private void OnTodayInputKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            AddTodayFromInput();
        }
    }

    private void OnAddTodayClick(object sender, RoutedEventArgs e) => AddTodayFromInput();

    private void AddTodayFromInput()
    {
        var text = TxtNewToday.Text.Trim();
        if (string.IsNullOrEmpty(text)) return;
        TxtNewToday.Clear();
        _bridge.Tasks.AddTodayTask(text, DateTime.Today);
    }

    private void OnSinkChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _bridge.Settings.DesktopTasks.SinkCompletedToBottom = ChkSinkQuick.IsChecked == true;
        _bridge.ApplyDesktopTaskSettings(recreateWidget: false);
        RefreshAll();
    }

    // ==================== TAB 2: CALENDAR & LONG-TERM ====================

    private void RefreshCalendarTab()
    {
        LblCalMonth.Text = $"{_calMonth.Year} 年 {_calMonth.Month} 月";
        BuildCalendarCells();
        RefreshSelectedDatePanel();
        RefreshAllLongTermPanel();
    }

    private void BuildCalendarCells()
    {
        CalendarGrid.Children.Clear();
        var firstOfMonth = new DateTime(_calMonth.Year, _calMonth.Month, 1);
        // Monday = 0 .. Sunday = 6
        int offset = ((int)firstOfMonth.DayOfWeek + 6) % 7;
        var startDay = firstOfMonth.AddDays(-offset);
        var today = DateTime.Today;

        var accent = (WpfBrush)FindResource("Accent");
        var accentSoft = (WpfBrush)FindResource("AccentSoft");
        var warning = (WpfBrush)FindResource("Warning");
        var textPrimary = (WpfBrush)FindResource("TextPrimary");
        var textSecondary = (WpfBrush)FindResource("TextSecondary");
        var cardBorder = (WpfBrush)FindResource("CardBorder");

        for (int i = 0; i < 42; i++)
        {
            var day = startDay.AddDays(i);
            bool inMonth = day.Month == _calMonth.Month;
            bool isToday = day == today;
            bool isSelected = day == _selectedDate;
            var (pending, completed, hasLongTerm) = _bridge.Tasks.GetDateSummary(day);

            var cell = new Border
            {
                CornerRadius = new CornerRadius(8),
                Margin = new Thickness(2),
                Padding = new Thickness(4, 5, 4, 5),
                Height = 46,
                Cursor = System.Windows.Input.Cursors.Hand,
                Background = isSelected ? accent : (isToday ? accentSoft : System.Windows.Media.Brushes.Transparent),
                BorderBrush = isToday && !isSelected ? accent : System.Windows.Media.Brushes.Transparent,
                BorderThickness = new Thickness(isToday && !isSelected ? 1.5 : 1),
            };

            var stack = new StackPanel
            {
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };

            stack.Children.Add(new TextBlock
            {
                Text = day.Day.ToString(),
                FontSize = 13,
                FontWeight = (isToday || isSelected) ? FontWeights.SemiBold : FontWeights.Normal,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                Foreground = isSelected
                    ? System.Windows.Media.Brushes.White
                    : (inMonth ? textPrimary : textSecondary),
                Opacity = inMonth ? 1.0 : 0.42,
            });

            if (pending > 0 || completed > 0 || hasLongTerm)
            {
                var dots = new StackPanel
                {
                    Orientation = System.Windows.Controls.Orientation.Horizontal,
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                    Margin = new Thickness(0, 3, 0, 0),
                };
                if (pending > 0 || completed > 0)
                {
                    dots.Children.Add(new Ellipse
                    {
                        Width = 5,
                        Height = 5,
                        Margin = new Thickness(1.5, 0, 1.5, 0),
                        Fill = isSelected ? System.Windows.Media.Brushes.White : accent,
                    });
                }
                if (hasLongTerm)
                {
                    dots.Children.Add(new Ellipse
                    {
                        Width = 5,
                        Height = 5,
                        Margin = new Thickness(1.5, 0, 1.5, 0),
                        Fill = isSelected ? new SolidColorBrush(MediaColor.FromRgb(254, 240, 138)) : warning,
                    });
                }
                stack.Children.Add(dots);
            }

            cell.Child = stack;
            var capturedDay = day;
            cell.MouseLeftButtonUp += (_, _) =>
            {
                _selectedDate = capturedDay;
                if (capturedDay.Month != _calMonth.Month)
                    _calMonth = new DateTime(capturedDay.Year, capturedDay.Month, 1);
                if (DpDueDate.SelectedDate == null || DpDueDate.SelectedDate < _selectedDate)
                    DpDueDate.SelectedDate = _selectedDate.AddDays(7);
                RefreshCalendarTab();
            };

            CalendarGrid.Children.Add(cell);
        }
    }

    private void RefreshSelectedDatePanel()
    {
        string suffix = _selectedDate == DateTime.Today ? "（今天）"
            : _selectedDate == DateTime.Today.AddDays(1) ? "（明天）"
            : $"（{ChineseWeekday(_selectedDate.DayOfWeek)}）";
        LblSelectedDate.Text = $"{_selectedDate:M月d日}{suffix}的事项";

        bool isLong = RadPlanLongTerm.IsChecked == true;
        LongTermDateRow.Visibility = isLong ? Visibility.Visible : Visibility.Collapsed;
        ChkPlanPin.Visibility = (isLong || _selectedDate > DateTime.Today) ? Visibility.Visible : Visibility.Collapsed;

        var items = _bridge.Tasks.GetTasksForDate(_selectedDate);
        SelectedDayListPanel.Children.Clear();
        SelectedDayEmpty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        bool dark = ThemeManager.IsDarkActive;
        var today = DateTime.Today;
        foreach (var item in items)
        {
            string? badge = null;
            bool urgent = false;
            if (item.Kind == TaskKind.LongTerm)
                (badge, urgent) = FormatCountdownBadge(item, today);
            else if (item.IsCarriedOver)
                badge = "顺延";

            bool canPin = item.Kind == TaskKind.LongTerm || string.CompareOrdinal(item.ScheduledDate, TaskStore.DateKey(today)) > 0;
            SelectedDayListPanel.Children.Add(BuildManageTaskRow(
                item, badge, urgent, dark, delayMs: 260,
                showReorder: false, canUp: false, canDown: false, currentList: null, showPin: canPin));
        }
    }

    private void RefreshAllLongTermPanel()
    {
        var items = _bridge.Tasks.GetAllLongTermTasks();
        AllLongTermPanel.Children.Clear();
        AllLongTermEmpty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        bool dark = ThemeManager.IsDarkActive;
        var today = DateTime.Today;
        foreach (var item in items)
        {
            var (countdown, urgent) = FormatCountdownBadge(item, today);
            string range = $"{ShortDate(item.ScheduledDate)} → {ShortDate(item.DueDate)}";
            string badge = string.IsNullOrEmpty(countdown) ? range : $"{range} · {countdown}";
            AllLongTermPanel.Children.Add(BuildManageTaskRow(
                item, badge, urgent, dark, delayMs: 260,
                showReorder: false, canUp: false, canDown: false, currentList: null, showPin: true));
        }
    }

    private void OnPrevMonth(object sender, RoutedEventArgs e)
    {
        _calMonth = _calMonth.AddMonths(-1);
        RefreshCalendarTab();
    }

    private void OnNextMonth(object sender, RoutedEventArgs e)
    {
        _calMonth = _calMonth.AddMonths(1);
        RefreshCalendarTab();
    }

    private void OnJumpToday(object sender, RoutedEventArgs e)
    {
        _selectedDate = DateTime.Today;
        _calMonth = new DateTime(_selectedDate.Year, _selectedDate.Month, 1);
        RefreshCalendarTab();
    }

    private void OnPlanKindChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        bool isLong = RadPlanLongTerm.IsChecked == true;
        if (isLong)
        {
            ChkPlanPin.IsChecked = true;
            if (DpDueDate.SelectedDate == null || DpDueDate.SelectedDate < _selectedDate)
                DpDueDate.SelectedDate = _selectedDate.AddDays(7);
        }
        RefreshSelectedDatePanel();
    }

    private void OnPlanInputKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            AddPlanFromInput();
        }
    }

    private void OnAddPlanClick(object sender, RoutedEventArgs e) => AddPlanFromInput();

    private void AddPlanFromInput()
    {
        var title = TxtPlanTitle.Text.Trim();
        if (string.IsNullOrEmpty(title)) return;
        TxtPlanTitle.Clear();

        bool pin = ChkPlanPin.IsChecked == true;
        if (RadPlanLongTerm.IsChecked == true)
        {
            var due = DpDueDate.SelectedDate ?? _selectedDate.AddDays(7);
            _bridge.Tasks.AddLongTermTask(title, _selectedDate, due, pin);
        }
        else
        {
            bool allowPin = _selectedDate > DateTime.Today && pin;
            _bridge.Tasks.AddTodayTask(title, _selectedDate, allowPin);
        }
    }

    // ==================== TAB 3: DESKTOP WIDGET SETTINGS ====================

    private void OnDesktopToggleChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _bridge.Settings.DesktopTasks.Enabled = ChkDesktopEnabled.IsChecked == true;
        _bridge.ApplyDesktopTaskSettings(recreateWidget: false);
    }

    private void OnToggleWidgetLock(object sender, RoutedEventArgs e)
    {
        _bridge.Settings.DesktopTasks.Locked = !_bridge.Settings.DesktopTasks.Locked;
        if (!_bridge.Settings.DesktopTasks.Enabled)
        {
            _bridge.Settings.DesktopTasks.Enabled = true;
            ChkDesktopEnabled.IsChecked = true;
        }
        UpdateLockButtonLabels();
        _bridge.ApplyDesktopTaskSettings(recreateWidget: false);
    }

    private void OnWidgetSettingsChanged(object sender, RoutedEventArgs e)
    {
        if (_loading || !IsLoaded) return;
        var cfg = _bridge.Settings.DesktopTasks;

        var newStyle = RadStyleMinimal.IsChecked == true
            ? DesktopWidgetStyle.MinimalText
            : DesktopWidgetStyle.FrostedGlass;
        bool styleChanged = newStyle != cfg.Style;
        cfg.Style = newStyle;

        cfg.Layer = RadLayerTop.IsChecked == true
            ? DesktopWidgetLayer.AlwaysOnTop
            : DesktopWidgetLayer.DesktopBottom;

        _bridge.ApplyDesktopTaskSettings(recreateWidget: styleChanged);
    }

    private void OnSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || !IsLoaded) return;
        var cfg = _bridge.Settings.DesktopTasks;
        cfg.BackgroundOpacity = (int)Math.Round(SldBgOpacity.Value);
        cfg.FontSize = (int)Math.Round(SldFontSize.Value);
        LblBgOpacity.Text = $"{cfg.BackgroundOpacity}%";
        LblFontSize.Text = $"{cfg.FontSize} px";
        _bridge.ApplyDesktopTaskSettings(recreateWidget: false);
    }

    private void OnWidgetCheckChanged(object sender, RoutedEventArgs e)
    {
        if (_loading || !IsLoaded) return;
        var cfg = _bridge.Settings.DesktopTasks;
        cfg.SinkCompletedToBottom = ChkSinkCompleted.IsChecked == true;
        cfg.AutoCarryOver = ChkAutoCarryOver.IsChecked == true;
        cfg.ShowLongTermOnDesktop = ChkShowLongTerm.IsChecked == true;
        ChkSinkQuick.IsChecked = cfg.SinkCompletedToBottom;
        _bridge.ApplyDesktopTaskSettings(recreateWidget: false);
        RefreshTodayTab();
    }

    private void OnSnapTopLeft(object sender, RoutedEventArgs e) => _bridge.SnapDesktopWidget("TopLeft");
    private void OnSnapTopRight(object sender, RoutedEventArgs e) => _bridge.SnapDesktopWidget("TopRight");
    private void OnSnapBottomLeft(object sender, RoutedEventArgs e) => _bridge.SnapDesktopWidget("BottomLeft");
    private void OnSnapBottomRight(object sender, RoutedEventArgs e) => _bridge.SnapDesktopWidget("BottomRight");

    // ==================== HELPERS ====================

    private static (string? Text, bool Urgent) FormatCountdownBadge(TaskItem item, DateTime today)
    {
        int? days = item.DaysRemaining(today);
        if (days is not { } d) return (null, false);
        if (d < 0) return ($"逾期 {-d} 天", !item.IsCompleted);
        if (d == 0) return ("今天截止", !item.IsCompleted);
        if (d == 1) return ("明天截止", false);
        return ($"剩 {d} 天", false);
    }

    private static string ShortDate(string? ymd)
    {
        if (!string.IsNullOrEmpty(ymd) && DateTime.TryParse(ymd, out var dt))
            return dt.ToString("M/d");
        return "";
    }

    private static string ChineseWeekday(DayOfWeek d) => d switch
    {
        DayOfWeek.Monday => "周一",
        DayOfWeek.Tuesday => "周二",
        DayOfWeek.Wednesday => "周三",
        DayOfWeek.Thursday => "周四",
        DayOfWeek.Friday => "周五",
        DayOfWeek.Saturday => "周六",
        _ => "周日",
    };
}
