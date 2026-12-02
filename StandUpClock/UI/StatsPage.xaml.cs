using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WpfBrush = System.Windows.Media.Brush;
using WpfComboBox = System.Windows.Controls.ComboBox;

namespace StandUpClock.UI;

internal partial class StatsPage : System.Windows.Controls.UserControl
{
    public sealed class AppRow
    {
        public static readonly string[] AllChoices = { "工作", "娱乐", "其他" };
        public string[] Choices => AllChoices;
        public string DisplayName { get; init; } = "";
        public string ProcessName { get; init; } = "";
        public string CategoryLabel { get; set; } = "其他";
        public string DurationText { get; init; } = "";
        public string PercentText { get; init; } = "";
    }

    private readonly IAppBridge _bridge;
    private List<DailyStats> _history = new();
    private bool _suppressEvents;
    private bool _isDropdownOpen;

    public StatsPage(IAppBridge bridge)
    {
        _bridge = bridge;
        InitializeComponent();
        ReloadDates();
        Refresh();
    }

    public void ReloadDates()
    {
        _suppressEvents = true;
        int prev = CmbDate.SelectedIndex;
        _history = DailyStats.LoadHistory();
        CmbDate.Items.Clear();
        CmbDate.Items.Add($"今日 ({_bridge.Engine.Today.Date})");
        foreach (var h in _history)
            CmbDate.Items.Add(h.Date);
        CmbDate.SelectedIndex = prev >= 0 && prev < CmbDate.Items.Count ? prev : 0;
        _suppressEvents = false;
    }

    private DailyStats SelectedStats()
    {
        if (CmbDate.SelectedIndex <= 0) return _bridge.Engine.Today;
        int idx = CmbDate.SelectedIndex - 1;
        return idx < _history.Count ? _history[idx] : _bridge.Engine.Today;
    }

    public void Refresh()
    {
        if (_isDropdownOpen) return;
        var stats = SelectedStats();
        var s = _bridge.Settings;
        var apps = stats.Apps?.Values.OrderByDescending(a => a.Seconds).ToList() ?? new List<AppUsageEntry>();

        double workSec = 0, entSec = 0, otherSec = 0;
        foreach (var a in apps)
        {
            switch (AppUsageTracker.GetCategory(a.ProcessName, s))
            {
                case AppCategory.Work: workSec += a.Seconds; break;
                case AppCategory.Entertainment: entSec += a.Seconds; break;
                default: otherSec += a.Seconds; break;
            }
        }
        double totalApp = workSec + entSec + otherSec;
        double actSec = stats.ActivitySeconds;

        ValWork.Text = UiFormat.Duration(workSec);
        SubWork.Text = totalApp > 0 ? $"占电脑使用 {workSec / totalApp * 100:F1}%" : "暂无记录";
        ValEnt.Text = UiFormat.Duration(entSec);
        SubEnt.Text = totalApp > 0 ? $"占电脑使用 {entSec / totalApp * 100:F1}%" : "暂无记录";
        ValAct.Text = UiFormat.Duration(actSec);
        SubAct.Text = $"起身 {stats.StandCount} 次";
        ValSit.Text = UiFormat.Duration(stats.LongestSittingSeconds);
        SubSit.Text = $"累计久坐 {UiFormat.Duration(stats.SittingSeconds)}";

        double barTotal = workSec + entSec + otherSec + actSec;
        if (barTotal > 0)
        {
            ColBarWork.Width = new GridLength(workSec, GridUnitType.Star);
            ColBarEnt.Width = new GridLength(entSec, GridUnitType.Star);
            ColBarOther.Width = new GridLength(otherSec, GridUnitType.Star);
            ColBarAct.Width = new GridLength(actSec, GridUnitType.Star);
            ColBarEmpty.Width = new GridLength(0, GridUnitType.Star);
        }
        else
        {
            ColBarWork.Width = ColBarEnt.Width = ColBarOther.Width = ColBarAct.Width = new GridLength(0, GridUnitType.Star);
            ColBarEmpty.Width = new GridLength(1, GridUnitType.Star);
        }

        LegWork.Text = $"工作 {UiFormat.Duration(workSec)}";
        LegEnt.Text = $"娱乐 {UiFormat.Duration(entSec)}";
        LegOther.Text = $"其他 {UiFormat.Duration(otherSec)}";
        LegAct.Text = $"起身活动 {UiFormat.Duration(actSec)}";

        string filter = (CmbFilter.SelectedItem as ComboBoxItem)?.Content as string ?? "全部";
        string query = (TxtSearch.Text ?? "").Trim();

        var rows = new List<AppRow>();
        foreach (var a in apps)
        {
            if (a.Seconds < 1) continue;
            var catLabel = AppUsageTracker.CategoryLabel(AppUsageTracker.GetCategory(a.ProcessName, s));
            if (filter != "全部" && filter != catLabel) continue;
            if (query.Length > 0
                && !a.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)
                && !a.ProcessName.Contains(query, StringComparison.OrdinalIgnoreCase))
                continue;

            rows.Add(new AppRow
            {
                DisplayName = a.DisplayName,
                ProcessName = a.ProcessName,
                CategoryLabel = catLabel,
                DurationText = UiFormat.Duration(a.Seconds),
                PercentText = totalApp > 0 ? $"{a.Seconds / totalApp * 100:F1}%" : "0%",
            });
        }

        _suppressEvents = true;
        AppGrid.ItemsSource = rows;
        _suppressEvents = false;

        DrawTrendChart();
    }

    private void DrawTrendChart()
    {
        TrendCanvas.Children.Clear();
        double w = TrendCanvas.ActualWidth;
        double h = TrendCanvas.ActualHeight;
        if (w < 60 || h < 40) return;

        // Gather last 7 days (oldest -> today).
        var map = new Dictionary<string, DailyStats>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in _history) map[item.Date] = item;
        var today = _bridge.Engine.Today;
        map[today.Date] = today;

        var days = new List<(string Label, double SitSec, int Stands)>();
        for (int i = 6; i >= 0; i--)
        {
            var d = DateTime.Today.AddDays(-i);
            var key = d.ToString("yyyy-MM-dd");
            map.TryGetValue(key, out var st);
            days.Add((i == 0 ? "今天" : d.ToString("MM-dd"), st?.SittingSeconds ?? 0, st?.StandCount ?? 0));
        }

        double maxSit = Math.Max(3600, days.Max(x => x.SitSec)); // at least 1 hour scale
        double slotW = w / 7.0;
        double barW = Math.Min(36, slotW * 0.42);
        double topPad = 20, bottomPad = 20;
        double chartH = Math.Max(10, h - topPad - bottomPad);

        var accent = (WpfBrush)FindResource("Accent");
        var success = (WpfBrush)FindResource("Success");
        var muted = (WpfBrush)FindResource("TextSecondary");
        var track = (WpfBrush)FindResource("TrackBg");

        for (int i = 0; i < 7; i++)
        {
            var (label, sit, stands) = days[i];
            double cx = slotW * i + slotW / 2;

            // Background track bar
            var bg = new Border
            {
                Width = barW, Height = chartH, CornerRadius = new CornerRadius(4),
                Background = track, Opacity = 0.45,
            };
            Canvas.SetLeft(bg, cx - barW / 2);
            Canvas.SetTop(bg, topPad);
            TrendCanvas.Children.Add(bg);

            // Actual sitting bar
            double bh = sit > 0 ? Math.Max(4, sit / maxSit * chartH) : 0;
            if (bh > 0)
            {
                var bar = new Border
                {
                    Width = barW, Height = bh, CornerRadius = new CornerRadius(4),
                    Background = accent,
                    ToolTip = $"{label}\n累计久坐：{UiFormat.Duration(sit)}\n起身次数：{stands} 次",
                };
                Canvas.SetLeft(bar, cx - barW / 2);
                Canvas.SetTop(bar, topPad + chartH - bh);
                TrendCanvas.Children.Add(bar);
            }

            // Stand count badge at top
            var topTxt = new TextBlock
            {
                Text = stands > 0 ? $"{stands}次" : "-",
                FontSize = 11, FontWeight = FontWeights.SemiBold,
                Foreground = stands > 0 ? success : muted,
                Width = slotW, TextAlignment = TextAlignment.Center,
            };
            Canvas.SetLeft(topTxt, slotW * i);
            Canvas.SetTop(topTxt, 2);
            TrendCanvas.Children.Add(topTxt);

            // Date label at bottom
            var botTxt = new TextBlock
            {
                Text = label, FontSize = 11, Foreground = muted,
                Width = slotW, TextAlignment = TextAlignment.Center,
            };
            Canvas.SetLeft(botTxt, slotW * i);
            Canvas.SetTop(botTxt, h - bottomPad + 3);
            TrendCanvas.Children.Add(botTxt);
        }
    }

    private void OnFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_suppressEvents && IsLoaded) Refresh();
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        if (!_suppressEvents && IsLoaded) Refresh();
    }

    private void OnTrendSizeChanged(object sender, SizeChangedEventArgs e) => DrawTrendChart();

    private void OnComboDropDownOpened(object? sender, EventArgs e) => _isDropdownOpen = true;

    private void OnComboDropDownClosed(object? sender, EventArgs e) => _isDropdownOpen = false;

    private void OnRowCategoryChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents) return;
        if (sender is WpfComboBox cb && cb.IsLoaded && cb.DataContext is AppRow row && cb.SelectedItem is string label)
        {
            var newCat = AppUsageTracker.ParseCategoryLabel(label);
            var oldCat = AppUsageTracker.GetCategory(row.ProcessName, _bridge.Settings);
            // Ignore initial binding realization events where the value did not actually change.
            if (newCat == oldCat) return;

            _bridge.Settings.AppCategories[row.ProcessName.ToLowerInvariant()] = newCat;
            _bridge.Settings.Save();
            _isDropdownOpen = false;
            Dispatcher.BeginInvoke(Refresh);
        }
    }

    private void OnExportCsv(object sender, RoutedEventArgs e)
    {
        var stats = SelectedStats();
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "CSV 文件 (*.csv)|*.csv",
            FileName = $"StandUpClock_{stats.Date}.csv",
        };
        if (dlg.ShowDialog() != true) return;

        var sb = new StringBuilder();
        sb.AppendLine("日期,软件名称,进程名,分类,使用时长(秒),使用时长");
        foreach (var a in (stats.Apps?.Values ?? Enumerable.Empty<AppUsageEntry>()).OrderByDescending(x => x.Seconds))
        {
            if (a.Seconds < 1) continue;
            var cat = AppUsageTracker.CategoryLabel(AppUsageTracker.GetCategory(a.ProcessName, _bridge.Settings));
            string safe = a.DisplayName.Replace("\"", "\"\"");
            sb.AppendLine($"{stats.Date},\"{safe}\",{a.ProcessName},{cat},{a.Seconds:F0},{UiFormat.Duration(a.Seconds)}");
        }
        sb.AppendLine($"{stats.Date},\"[汇总] 起身活动\",,起身活动,{stats.ActivitySeconds:F0},{UiFormat.Duration(stats.ActivitySeconds)}");
        sb.AppendLine($"{stats.Date},\"[汇总] 累计久坐\",,久坐,{stats.SittingSeconds:F0},{UiFormat.Duration(stats.SittingSeconds)}");
        File.WriteAllText(dlg.FileName, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }
}
