using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using MediaColor = System.Windows.Media.Color;

namespace StandUpClock.UI;

/// <summary>Applies Light / Dark Fluent color tokens and Windows 11 dark title bar.</summary>
internal static class ThemeManager
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;

    public static bool IsDarkActive { get; private set; }

    public static bool IsSystemDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int v)
                return v == 0;
        }
        catch { }
        return false;
    }

    private static bool s_stylesLoaded;

    public static void EnsureAppResources(ThemeMode mode, Window? window = null)
    {
        var app = System.Windows.Application.Current;
        if (app == null) return;
        if (!s_stylesLoaded)
        {
            s_stylesLoaded = true;
            app.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/UI/Styles.xaml", UriKind.Absolute),
            });
        }
        Apply(app.Resources, mode, window);
    }

    public static void Apply(ResourceDictionary target, ThemeMode mode, Window? window = null)
    {
        bool dark = mode switch
        {
            ThemeMode.Dark => true,
            ThemeMode.Light => false,
            _ => IsSystemDark(),
        };
        IsDarkActive = dark;

        void Set(string key, string hex)
        {
            var c = (MediaColor)System.Windows.Media.ColorConverter.ConvertFromString(hex);
            var b = new SolidColorBrush(c);
            b.Freeze();
            target[key] = b;
            target[key + "Color"] = c;
        }

        if (dark)
        {
            Set("WindowBg", "#14161A");
            Set("SidebarBg", "#1B1E24");
            Set("CardBg", "#20242C");
            Set("CardBorder", "#2E3440");
            Set("InputBg", "#171A20");
            Set("TextPrimary", "#F1F5F9");
            Set("TextSecondary", "#94A3B8");
            Set("NavHover", "#272C36");
            Set("NavSelected", "#2A3347");
            Set("Accent", "#60A5FA");
            Set("AccentHover", "#3B82F6");
            Set("AccentSoft", "#1E293B");
            Set("Success", "#4ADE80");
            Set("SuccessSoft", "#14291E");
            Set("Warning", "#FBBF24");
            Set("WarningSoft", "#2B2210");
            Set("Danger", "#F87171");
            Set("DangerSoft", "#32181A");
            Set("Entertainment", "#FB923C");
            Set("Neutral", "#64748B");
            Set("GridAltBg", "#1C2028");
            Set("TrackBg", "#2D3340");
        }
        else
        {
            Set("WindowBg", "#F4F6F9");
            Set("SidebarBg", "#FFFFFF");
            Set("CardBg", "#FFFFFF");
            Set("CardBorder", "#E2E8F0");
            Set("InputBg", "#F8FAFC");
            Set("TextPrimary", "#0F172A");
            Set("TextSecondary", "#64748B");
            Set("NavHover", "#F1F5F9");
            Set("NavSelected", "#EFF6FF");
            Set("Accent", "#2563EB");
            Set("AccentHover", "#1D4ED8");
            Set("AccentSoft", "#EFF6FF");
            Set("Success", "#16A34A");
            Set("SuccessSoft", "#F0FDF4");
            Set("Warning", "#D97706");
            Set("WarningSoft", "#FFFBEB");
            Set("Danger", "#DC2626");
            Set("DangerSoft", "#FEF2F2");
            Set("Entertainment", "#EA580C");
            Set("Neutral", "#94A3B8");
            Set("GridAltBg", "#F8FAFC");
            Set("TrackBg", "#E2E8F0");
        }

        if (window != null)
            ApplyTitleBar(window, dark);
    }

    public static void ApplyTitleBar(Window window, bool dark)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;
            int val = dark ? 1 : 0;
            Native.DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref val, sizeof(int));
        }
        catch { /* Windows 10 older builds */ }
    }
}
