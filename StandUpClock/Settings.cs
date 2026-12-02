using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace StandUpClock;

internal static class Storage
{
    /// <summary>%APPDATA%\StandUpClock, or STANDUPCLOCK_DATA if set (used for testing).</summary>
    public static string Dir { get; } =
        Environment.GetEnvironmentVariable("STANDUPCLOCK_DATA") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StandUpClock");

    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
    };

    public static T Load<T>(string fileName) where T : new()
    {
        try
        {
            var path = Path.Combine(Dir, fileName);
            if (File.Exists(path))
                return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json) ?? new T();
        }
        catch (Exception ex) { Log.Error($"load {fileName}", ex); }
        return new T();
    }

    public static void Save<T>(string fileName, T value)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            var path = Path.Combine(Dir, fileName);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(value, Json));
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception ex) { Log.Error($"save {fileName}", ex); }
    }
}

internal static class Log
{
    public static void Error(string where, Exception ex) => Write($"[ERROR] {where}: {ex}");

    public static void Info(string msg) => Write($"[INFO] {msg}");

    private static readonly object Gate = new();

    private static void Write(string line)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Storage.Dir);
                var path = Path.Combine(Storage.Dir, "app.log");
                if (File.Exists(path) && new FileInfo(path).Length > 1_000_000)
                    File.Delete(path);
                File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {line}{Environment.NewLine}");
            }
        }
        catch { /* logging must never crash the app */ }
    }
}

internal enum LedKey { None, ScrollLock, NumLock, CapsLock }
internal enum ThemeMode { System, Light, Dark }

internal sealed class DesktopTaskSettings
{
    public bool Enabled { get; set; } = true;
    public DesktopWidgetStyle Style { get; set; } = DesktopWidgetStyle.FrostedGlass;
    public DesktopWidgetLayer Layer { get; set; } = DesktopWidgetLayer.DesktopBottom;
    public bool SinkCompletedToBottom { get; set; } = true;
    public bool AutoCarryOver { get; set; } = true;
    public bool Locked { get; set; } = true;
    public bool ShowLongTermOnDesktop { get; set; } = true;
    public double Left { get; set; } = double.NaN;
    public double Top { get; set; } = double.NaN;
    public double Width { get; set; } = 320;
    public double Height { get; set; } = 420;
    public int BackgroundOpacity { get; set; } = 70;
    public int FontSize { get; set; } = 14;

    public void Clamp()
    {
        Width = Math.Clamp(double.IsNaN(Width) ? 320 : Width, 220, 1200);
        Height = Math.Clamp(double.IsNaN(Height) ? 420 : Height, 180, 1200);
        BackgroundOpacity = Math.Clamp(BackgroundOpacity, 0, 95);
        FontSize = Math.Clamp(FontSize, 12, 40);
    }

    public DesktopTaskSettings Clone() => (DesktopTaskSettings)MemberwiseClone();
}

/// <summary>User-editable settings (settings.json).</summary>
internal sealed class AppSettings
{
    public const string FileName = "settings.json";

    // ---- timing ----
    public int WorkMinutes { get; set; } = 40;
    public int LeaveSeconds { get; set; } = 120;
    public int PrewarnSeconds { get; set; } = 60;
    public int AwayResetMinutes { get; set; } = 3;

    // ---- dismiss / camera (v2) ----
    public DismissMode DismissMode { get; set; } = DismissMode.CameraStandHold;
    public int StandSeconds { get; set; } = 120;
    public int StretchTargetReps { get; set; } = 3;
    public int PeriodicCheckMinutes { get; set; } = 2; // 0 = off
    public int CameraIndex { get; set; } = 0;
    public CalibrationData Calibration { get; set; } = new();

    // ---- glow ----
    public string GlowColor { get; set; } = "#FF2A1A";
    public int GlowMaxThickness { get; set; } = 140;   // DIP
    public int GlowMaxOpacity { get; set; } = 85;      // %
    public int EscalateMinutes { get; set; } = 3;
    public bool ExcludeFromCapture { get; set; } = true;

    // ---- sound / LED ----
    public bool FallbackSound { get; set; } = true;
    public bool AlwaysSound { get; set; } = false;
    public int SoundVolume { get; set; } = 60;
    public int SoundIntervalSeconds { get; set; } = 20;
    public LedKey FallbackLed { get; set; } = LedKey.ScrollLock;

    // ---- misc ----
    public bool AutoStart { get; set; } = true;
    public ThemeMode Theme { get; set; } = ThemeMode.System;
    public Dictionary<string, AppCategory> AppCategories { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    // ---- desktop tasks widget ----
    public DesktopTaskSettings DesktopTasks { get; set; } = new();

    [JsonIgnore]
    public Color GlowColorValue
    {
        get
        {
            try { return ColorTranslator.FromHtml(GlowColor); }
            catch { return Color.FromArgb(255, 42, 26); }
        }
        set => GlowColor = $"#{value.R:X2}{value.G:X2}{value.B:X2}";
    }

    public static AppSettings Load()
    {
        var s = Storage.Load<AppSettings>(FileName);
        s.Clamp();
        return s;
    }

    public void Save() => Storage.Save(FileName, this);

    public void Clamp()
    {
        WorkMinutes = Math.Clamp(WorkMinutes, 1, 180);
        LeaveSeconds = Math.Clamp(LeaveSeconds, 10, 1800);
        StandSeconds = Math.Clamp(StandSeconds, 10, 1800);
        StretchTargetReps = Math.Clamp(StretchTargetReps, 1, 30);
        PeriodicCheckMinutes = Math.Clamp(PeriodicCheckMinutes, 0, 60);
        CameraIndex = Math.Clamp(CameraIndex, 0, 10);
        Calibration ??= new CalibrationData();
        PrewarnSeconds = Math.Clamp(PrewarnSeconds, 0, 600);
        AwayResetMinutes = Math.Clamp(AwayResetMinutes, 1, 60);
        GlowMaxThickness = Math.Clamp(GlowMaxThickness, 20, 600);
        GlowMaxOpacity = Math.Clamp(GlowMaxOpacity, 10, 100);
        EscalateMinutes = Math.Clamp(EscalateMinutes, 1, 30);
        SoundVolume = Math.Clamp(SoundVolume, 0, 100);
        SoundIntervalSeconds = Math.Clamp(SoundIntervalSeconds, 3, 600);
        AppCategories ??= new(StringComparer.OrdinalIgnoreCase);
        DesktopTasks ??= new DesktopTaskSettings();
        DesktopTasks.Clamp();
    }

    public AppSettings Clone()
    {
        var copy = (AppSettings)MemberwiseClone();
        copy.AppCategories = new Dictionary<string, AppCategory>(AppCategories, StringComparer.OrdinalIgnoreCase);
        copy.DesktopTasks = DesktopTasks.Clone();
        copy.Calibration = new CalibrationData
        {
            IsCalibrated = Calibration.IsCalibrated,
            SeatedAnchorY = Calibration.SeatedAnchorY,
            SeatedHeadY = Calibration.SeatedHeadY,
            StandingAnchorY = Calibration.StandingAnchorY,
            StandingHeadOutOfFrame = Calibration.StandingHeadOutOfFrame,
            UseBackgroundMatching = Calibration.UseBackgroundMatching,
            SeatedBgEdgeB64 = Calibration.SeatedBgEdgeB64,
            StandingBgEdgeB64 = Calibration.StandingBgEdgeB64,
        };
        return copy;
    }
}

/// <summary>Runtime state persisted across restarts (state.json), so quitting the app is not an escape hatch.</summary>
internal sealed class AppState
{
    public const string FileName = "state.json";

    public Phase Phase { get; set; } = Phase.Working;
    public double WorkElapsed { get; set; }
    public double CycleWorkSeconds { get; set; }
    public double AlertElapsed { get; set; }
    public DateTime SavedAtUtc { get; set; }
    public DailyStats Today { get; set; } = new();

    public static AppState Load() => Storage.Load<AppState>(FileName);

    public void Save()
    {
        SavedAtUtc = DateTime.UtcNow;
        Storage.Save(FileName, this);
    }
}

internal sealed class DailyStats
{
    public string Date { get; set; } = DateTime.Today.ToString("yyyy-MM-dd");
    public double SittingSeconds { get; set; }
    public double ActivitySeconds { get; set; }
    public int StandCount { get; set; }
    public double LongestSittingSeconds { get; set; }
    public double TotalResponseSeconds { get; set; }
    public Dictionary<string, AppUsageEntry> Apps { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public void RecordApp(string processName, string displayName, double dt)
    {
        Apps ??= new(StringComparer.OrdinalIgnoreCase);
        var key = processName.ToLowerInvariant();
        if (!Apps.TryGetValue(key, out var entry))
        {
            entry = new AppUsageEntry { ProcessName = key, DisplayName = displayName };
            Apps[key] = entry;
        }
        else if (!string.IsNullOrWhiteSpace(displayName) && entry.DisplayName == key)
        {
            entry.DisplayName = displayName;
        }
        entry.Seconds += dt;
    }

    /// <summary>Rolls over to a fresh record on a new day; archives the old one to history.</summary>
    public static DailyStats EnsureToday(DailyStats current)
    {
        current.Apps ??= new(StringComparer.OrdinalIgnoreCase);
        var today = DateTime.Today.ToString("yyyy-MM-dd");
        if (current.Date == today) return current;
        try
        {
            Directory.CreateDirectory(Storage.Dir);
            File.AppendAllText(Path.Combine(Storage.Dir, "history.jsonl"),
                JsonSerializer.Serialize(current, Storage.Json) + Environment.NewLine);
        }
        catch (Exception ex) { Log.Error("archive stats", ex); }
        return new DailyStats { Date = today };
    }

    /// <summary>Reads archived daily stats from history.jsonl (newest first).</summary>
    public static List<DailyStats> LoadHistory()
    {
        var list = new List<DailyStats>();
        try
        {
            var path = Path.Combine(Storage.Dir, "history.jsonl");
            if (!File.Exists(path)) return list;
            foreach (var line in File.ReadLines(path))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    var item = JsonSerializer.Deserialize<DailyStats>(line, Storage.Json);
                    if (item != null)
                    {
                        item.Apps ??= new(StringComparer.OrdinalIgnoreCase);
                        list.Add(item);
                    }
                }
                catch { /* skip corrupt line */ }
            }
            list.Reverse();
        }
        catch (Exception ex) { Log.Error("load history", ex); }
        return list;
    }
}
