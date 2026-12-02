using System.Drawing.Drawing2D;
using Microsoft.Win32;

namespace StandUpClock;

internal static class AutoStart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "StandUpClock";

    public static void Apply(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true)
                            ?? Registry.CurrentUser.CreateSubKey(RunKey);
            if (enabled)
            {
                var path = Environment.ProcessPath;
                if (string.IsNullOrEmpty(path)) return;
                var value = $"\"{path}\"";
                if (key.GetValue(ValueName) as string != value)
                    key.SetValue(ValueName, value);
            }
            else if (key.GetValue(ValueName) != null)
            {
                key.DeleteValue(ValueName, false);
            }
        }
        catch (Exception ex) { Log.Error("autostart", ex); }
    }
}

/// <summary>Draws the tray icon: a ring that fills up as the cycle progresses; red flashing while alerting.</summary>
internal static class TrayIcons
{
    public static Icon Working(double fraction, bool away)
    {
        return Draw(g =>
        {
            using var bg = new Pen(Color.FromArgb(200, 90, 90, 90), 5f);
            g.DrawEllipse(bg, 4, 4, 24, 24);
            if (!away)
            {
                var c = fraction < 0.6 ? Color.FromArgb(60, 200, 90)
                      : fraction < 0.85 ? Color.FromArgb(240, 190, 40)
                      : Color.FromArgb(245, 110, 40);
                using var fg = new Pen(c, 5f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                float sweep = (float)Math.Clamp(fraction * 360, 4, 360);
                g.DrawArc(fg, 4, 4, 24, 24, -90, sweep);
            }
            using var dot = new SolidBrush(away ? Color.FromArgb(150, 150, 150) : Color.FromArgb(230, 230, 230));
            g.FillEllipse(dot, 13, 13, 6, 6);
        });
    }

    public static Icon Alert(bool bright)
    {
        return Draw(g =>
        {
            using var b = new SolidBrush(bright ? Color.FromArgb(240, 40, 30) : Color.FromArgb(130, 20, 15));
            g.FillEllipse(b, 1, 1, 30, 30);
            // an upward arrow: "stand up"
            using var w = new SolidBrush(Color.White);
            g.FillPolygon(w, new[] { new PointF(16, 5), new PointF(25, 15), new PointF(19.5f, 15), new PointF(19.5f, 26),
                                     new PointF(12.5f, 26), new PointF(12.5f, 15), new PointF(7, 15) });
        });
    }

    private static Icon Draw(Action<Graphics> paint)
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            paint(g);
        }
        var h = bmp.GetHicon();
        try
        {
            using var tmp = Icon.FromHandle(h);
            return (Icon)tmp.Clone();
        }
        finally { Native.DestroyIcon(h); }
    }
}
