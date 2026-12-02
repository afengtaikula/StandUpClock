using System.Diagnostics;

namespace StandUpClock;

internal enum AppCategory
{
    Work,
    Entertainment,
    Other,
}

internal sealed class AppUsageEntry
{
    public string ProcessName { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public double Seconds { get; set; }
}

/// <summary>
/// Tracks which foreground desktop app is currently active (cached by HWND for near-zero CPU).
/// Classifies apps into Work / Entertainment / Other using user overrides + sensible defaults.
/// </summary>
internal sealed class AppUsageTracker
{
    private static readonly HashSet<string> DefaultWork = new(StringComparer.OrdinalIgnoreCase)
    {
        "code", "devenv", "rider64", "idea64", "pycharm64", "webstorm64", "clion64", "goland64",
        "cursor", "windsurf", "antigravity", "sublime_text", "notepad++", "notepad",
        "winword", "excel", "powerpnt", "onenote", "outlook", "wps", "et", "wpp",
        "notion", "obsidian", "typora", "logseq", "xmind", "figma",
        "feishu", "lark", "dingtalk", "wxwork", "slack", "teams", "ms-teams", "zoom", "wemeetapp",
        "windowsterminal", "powershell", "pwsh", "cmd", "wt", "git-bash",
        "photoshop", "illustrator", "premiere", "afterfx", "blender", "acad", "solidworks",
        "postman", "datagrip64", "dbeaver", "navicat", "ssms",
    };

    private static readonly HashSet<string> DefaultEntertainment = new(StringComparer.OrdinalIgnoreCase)
    {
        "steam", "steamwebhelper", "epicgameslauncher", "wegame", "battle.net", "riotclientservices",
        "leagueclient", "league of legends", "valorant", "cs2", "dota2", "genshinimpact", "yuanshen",
        "starrail", "zenlesszonezero", "blackmyth", "cyberpunk2077", "eldenring", "minecraft",
        "bilibili", "potplayer", "potplayermini64", "vlc", "mpv", "iina", "iqiyi", "qqlive", "youku",
        "cloudmusic", "qqmusic", "kugou", "spotify", "foobar2000",
        "douyin", "tiktok", "kuaishou", "huya", "douyu",
    };

    private static readonly HashSet<string> IgnoredProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "idle", "lockapp", "logonui", "searchhost", "shellexperiencehost", "startmenuexperiencehost",
        "applicationframehost", "standupclock",
    };

    private IntPtr _lastHwnd;
    private string _lastProc = "";
    private string _lastDisplay = "";

    public (string ProcessName, string DisplayName)? GetActiveApp()
    {
        var hwnd = Native.GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return null;
        if (hwnd == _lastHwnd)
            return string.IsNullOrEmpty(_lastProc) ? null : (_lastProc, _lastDisplay);

        _lastHwnd = hwnd;
        _lastProc = "";
        _lastDisplay = "";

        try
        {
            Native.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0) return null;
            using var proc = Process.GetProcessById((int)pid);
            string name = proc.ProcessName;
            if (string.IsNullOrWhiteSpace(name) || IgnoredProcesses.Contains(name))
                return null;

            string display = name;
            try
            {
                var desc = proc.MainModule?.FileVersionInfo?.FileDescription;
                if (!string.IsNullOrWhiteSpace(desc))
                    display = desc.Trim();
            }
            catch { /* elevated / protected process: fall back to ProcessName */ }

            _lastProc = name.ToLowerInvariant();
            _lastDisplay = display;
            return (_lastProc, _lastDisplay);
        }
        catch
        {
            return null;
        }
    }

    public static AppCategory GetCategory(string processName, AppSettings settings, bool isExclusiveFullscreen = false)
    {
        var key = processName.ToLowerInvariant();
        if (settings.AppCategories.TryGetValue(key, out var custom))
            return custom;
        if (isExclusiveFullscreen)
            return AppCategory.Entertainment;
        if (DefaultEntertainment.Contains(key))
            return AppCategory.Entertainment;
        if (DefaultWork.Contains(key))
            return AppCategory.Work;
        return AppCategory.Other;
    }

    public static string CategoryLabel(AppCategory cat) => cat switch
    {
        AppCategory.Work => "工作",
        AppCategory.Entertainment => "娱乐",
        _ => "其他",
    };

    public static AppCategory ParseCategoryLabel(string label) => label switch
    {
        "工作" => AppCategory.Work,
        "娱乐" => AppCategory.Entertainment,
        _ => AppCategory.Other,
    };
}
