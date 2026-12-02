namespace StandUpClock;

/// <summary>Visual parameters for the glow.</summary>
internal readonly record struct GlowStyle(Color Color, int MaxThicknessDip, bool ExcludeFromCapture)
{
    public static GlowStyle From(AppSettings s) => new(s.GlowColorValue, s.GlowMaxThickness, s.ExcludeFromCapture);
}

/// <summary>
/// The red edge glow across all monitors. Each monitor gets four <see cref="GlowStrip"/> windows.
/// The layout is rebuilt automatically when monitors are plugged / unplugged or resolution / DPI changes.
/// </summary>
internal sealed class GlowOverlay : IDisposable
{
    private sealed record MonitorInfo(Rectangle Bounds, double Scale);

    private readonly List<(GlowStrip Strip, int Depth)> _strips = new();
    private string _layoutKey = "";
    private GlowStyle _style;
    private bool _visible;
    private DateTime _lastTopmost = DateTime.MinValue;

    public bool IsVisible => _visible;

    internal IEnumerable<GlowStrip> Strips => _strips.Select(s => s.Strip);

    /// <summary>Force the next update to re-enumerate monitors.</summary>
    public void InvalidateLayout() => _layoutKey = "";

    /// <param name="thickness">0..1 fraction of the max thickness.</param>
    /// <param name="opacity">0..1 overall opacity; 0 hides the overlay.</param>
    public void Update(GlowStyle style, double thickness, double opacity)
    {
        if (opacity <= 0.004)
        {
            Hide();
            return;
        }

        EnsureLayout(style);
        byte alpha = (byte)Math.Clamp(Math.Round(opacity * 255), 1, 255);
        foreach (var (strip, depth) in _strips)
        {
            // Quantize to 2px steps so we don't re-render pixels on every frame.
            int px = (int)Math.Round(Math.Clamp(thickness, 0.02, 1) * depth / 2) * 2;
            strip.Render(Math.Max(2, px), style.Color, alpha);
            strip.Show();
        }
        _visible = true;

        // Periodically re-assert topmost in case another topmost window went over us.
        if ((DateTime.UtcNow - _lastTopmost).TotalMilliseconds > 1000)
        {
            _lastTopmost = DateTime.UtcNow;
            foreach (var (strip, _) in _strips) strip.KeepOnTop();
        }
    }

    public void Hide()
    {
        if (!_visible) return;
        foreach (var (strip, _) in _strips) strip.Hide();
        _visible = false;
    }

    private DateTime _lastEnum = DateTime.MinValue;

    private void EnsureLayout(GlowStyle style)
    {
        // Monitor enumeration is cheap but not free; re-check at most once per second.
        if (_strips.Count > 0 && style == _style && _layoutKey.Length > 0
            && (DateTime.UtcNow - _lastEnum).TotalMilliseconds < 1000)
            return;
        _lastEnum = DateTime.UtcNow;

        var monitors = EnumerateMonitors();
        var key = string.Join("|", monitors.Select(m => $"{m.Bounds}@{m.Scale:F2}"))
                  + $"#{style.MaxThicknessDip}#{style.ExcludeFromCapture}";
        _style = style;
        if (key == _layoutKey && _strips.Count > 0) return;

        Log.Info($"overlay layout: {key}");
        DisposeStrips();
        _layoutKey = key;
        foreach (var m in monitors)
        {
            var b = m.Bounds;
            int depth = (int)Math.Round(style.MaxThicknessDip * m.Scale);
            depth = Math.Clamp(depth, 8, Math.Max(8, Math.Min(b.Width, b.Height) / 3));
            Add(Edge.Top, new Rectangle(b.X, b.Y, b.Width, depth), depth);
            Add(Edge.Bottom, new Rectangle(b.X, b.Bottom - depth, b.Width, depth), depth);
            Add(Edge.Left, new Rectangle(b.X, b.Y, depth, b.Height), depth);
            Add(Edge.Right, new Rectangle(b.Right - depth, b.Y, depth, b.Height), depth);
        }
        _visible = false;
    }

    private void Add(Edge edge, Rectangle rect, int depth)
    {
        try { _strips.Add((new GlowStrip(edge, rect, _style.ExcludeFromCapture), depth)); }
        catch (Exception ex) { Log.Error("create glow strip", ex); }
    }

    private static List<MonitorInfo> EnumerateMonitors()
    {
        var list = new List<MonitorInfo>();
        Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr _, ref Native.RECT _, IntPtr _) =>
        {
            var info = new Native.MONITORINFOEX { cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Native.MONITORINFOEX>() };
            if (Native.GetMonitorInfo(hMon, ref info))
            {
                var r = info.rcMonitor;
                double scale = 1;
                try
                {
                    if (Native.GetDpiForMonitor(hMon, 0, out var dx, out _) == 0 && dx > 0)
                        scale = dx / 96.0;
                }
                catch { /* older OS */ }
                list.Add(new MonitorInfo(Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom), scale));
            }
            return true;
        }, IntPtr.Zero);
        if (list.Count == 0)
            list.AddRange(Screen.AllScreens.Select(s => new MonitorInfo(s.Bounds, 1)));
        return list;
    }

    private void DisposeStrips()
    {
        foreach (var (strip, _) in _strips) strip.Dispose();
        _strips.Clear();
    }

    public void Dispose() => DisposeStrips();
}
