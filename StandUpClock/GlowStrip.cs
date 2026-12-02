using System.Runtime.InteropServices;

namespace StandUpClock;

internal enum Edge { Top, Bottom, Left, Right }

/// <summary>
/// One edge strip of the glow: a raw Win32 layered window that is
/// click-through, never activated, never in the taskbar / Alt+Tab, and topmost.
/// Pixels are only re-rendered when the visible thickness changes; pulsing is done
/// by changing the window's constant alpha, which is very cheap.
/// </summary>
internal sealed unsafe class GlowStrip : IDisposable
{
    private const string ClassName = "StandUpClock.GlowStrip";
    private static Native.WndProc? s_proc;   // keep the delegate alive
    private static bool s_registered;

    private readonly IntPtr _hwnd;
    private readonly IntPtr _memDc;
    private readonly IntPtr _bitmap;
    private readonly IntPtr _oldBitmap;
    private readonly uint* _bits;
    private readonly Rectangle _bounds;
    private readonly Edge _edge;

    private int _renderedThickness = -1;
    private int _renderedColor;
    private byte _alpha;
    private bool _visible;
    private bool _disposed;

    public GlowStrip(Edge edge, Rectangle bounds, bool excludeFromCapture)
    {
        _edge = edge;
        _bounds = bounds;
        EnsureClass();

        const int exStyle = Native.WS_EX_LAYERED | Native.WS_EX_TRANSPARENT | Native.WS_EX_TOOLWINDOW
                          | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOPMOST;
        _hwnd = Native.CreateWindowEx(exStyle, ClassName, "StandUpClock Glow", Native.WS_POPUP,
            bounds.X, bounds.Y, bounds.Width, bounds.Height,
            IntPtr.Zero, IntPtr.Zero, Native.GetModuleHandle(null), IntPtr.Zero);
        if (_hwnd == IntPtr.Zero)
            throw new InvalidOperationException($"CreateWindowEx failed: {Marshal.GetLastWin32Error()}");

        if (excludeFromCapture)
            Native.SetWindowDisplayAffinity(_hwnd, Native.WDA_EXCLUDEFROMCAPTURE);

        var bmi = new Native.BITMAPINFOHEADER
        {
            biSize = (uint)sizeof(Native.BITMAPINFOHEADER),
            biWidth = bounds.Width,
            biHeight = -bounds.Height, // top-down
            biPlanes = 1,
            biBitCount = 32,
        };
        _memDc = Native.CreateCompatibleDC(IntPtr.Zero);
        _bitmap = Native.CreateDIBSection(_memDc, ref bmi, 0, out var bits, IntPtr.Zero, 0);
        if (_bitmap == IntPtr.Zero)
        {
            Native.DeleteDC(_memDc);
            Native.DestroyWindow(_hwnd);
            throw new InvalidOperationException($"CreateDIBSection failed: {Marshal.GetLastWin32Error()}");
        }
        _bits = (uint*)bits;
        _oldBitmap = Native.SelectObject(_memDc, _bitmap);
    }

    private static void EnsureClass()
    {
        if (s_registered) return;
        s_proc = WindowProc;
        var wc = new Native.WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<Native.WNDCLASSEX>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(s_proc),
            hInstance = Native.GetModuleHandle(null),
            lpszClassName = ClassName,
        };
        if (Native.RegisterClassEx(ref wc) == 0)
            throw new InvalidOperationException($"RegisterClassEx failed: {Marshal.GetLastWin32Error()}");
        s_registered = true;
    }

    private static IntPtr WindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case Native.WM_NCHITTEST: return new IntPtr(Native.HTTRANSPARENT);
            case Native.WM_MOUSEACTIVATE: return new IntPtr(Native.MA_NOACTIVATE);
        }
        return Native.DefWindowProc(hWnd, msg, wParam, lParam);
    }

    private int Depth => _edge is Edge.Top or Edge.Bottom ? _bounds.Height : _bounds.Width;

    /// <summary>Draw the gradient so that it fades out after <paramref name="thickness"/> pixels from the screen edge.</summary>
    public void Render(int thickness, Color color, byte alpha)
    {
        thickness = Math.Clamp(thickness, 1, Depth);
        int colorKey = color.ToArgb();
        if (thickness != _renderedThickness || colorKey != _renderedColor)
        {
            FillPixels(thickness, color);
            _renderedThickness = thickness;
            _renderedColor = colorKey;
            _alpha = alpha;
            PushBitmap(alpha);
        }
        else if (alpha != _alpha)
        {
            _alpha = alpha;
            PushAlpha(alpha);
        }
    }

    private void FillPixels(int thickness, Color color)
    {
        int depth = Depth;
        // Premultiplied BGRA value for each distance from the outer edge.
        var profile = new uint[depth];
        for (int i = 0; i < depth; i++)
        {
            int dist = _edge is Edge.Top or Edge.Left ? i : depth - 1 - i;
            double d = (double)dist / thickness;
            double a = d >= 1 ? 0 : Math.Pow(1 - d, 2.2);
            uint A = (uint)Math.Round(a * 255);
            uint r = (uint)(color.R * A / 255), g = (uint)(color.G * A / 255), b = (uint)(color.B * A / 255);
            profile[i] = (A << 24) | (r << 16) | (g << 8) | b;
        }

        int w = _bounds.Width, h = _bounds.Height;
        if (_edge is Edge.Top or Edge.Bottom)
        {
            for (int y = 0; y < h; y++)
                new Span<uint>(_bits + (long)y * w, w).Fill(profile[y]);
        }
        else
        {
            var row = new Span<uint>(_bits, w);
            profile.AsSpan(0, w).CopyTo(row);
            for (int y = 1; y < h; y++)
                row.CopyTo(new Span<uint>(_bits + (long)y * w, w));
        }
    }

    private Native.BLENDFUNCTION Blend(byte alpha) => new()
    {
        BlendOp = Native.AC_SRC_OVER,
        SourceConstantAlpha = alpha,
        AlphaFormat = Native.AC_SRC_ALPHA,
    };

    private void PushBitmap(byte alpha)
    {
        var dst = new Native.POINT(_bounds.X, _bounds.Y);
        var size = new Native.SIZE(_bounds.Width, _bounds.Height);
        var src = new Native.POINT(0, 0);
        var blend = Blend(alpha);
        Native.UpdateLayeredWindow(_hwnd, IntPtr.Zero, ref dst, ref size, _memDc, ref src, 0, ref blend, Native.ULW_ALPHA);
    }

    private void PushAlpha(byte alpha)
    {
        var blend = Blend(alpha);
        if (!Native.UpdateLayeredWindowAlpha(_hwnd, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                0, ref blend, Native.ULW_ALPHA))
            PushBitmap(alpha);
    }

    public void Show()
    {
        if (_visible || _renderedThickness < 0) return;
        Native.ShowWindow(_hwnd, Native.SW_SHOWNOACTIVATE);
        _visible = true;
        KeepOnTop();
    }

    public void Hide()
    {
        if (!_visible) return;
        Native.ShowWindow(_hwnd, Native.SW_HIDE);
        _visible = false;
    }

    /// <summary>Re-assert topmost without activating (other topmost windows may have covered us).</summary>
    public void KeepOnTop()
    {
        if (!_visible) return;
        Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, 0, 0, 0, 0,
            Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER);
    }

    /// <summary>Self-test helper: composite this strip (as the screen would show it) onto a canvas.</summary>
    public void CompositeOnto(Bitmap canvas, Point monitorOrigin)
    {
        if (_renderedThickness < 0) return;
        int w = _bounds.Width, h = _bounds.Height;
        int ox = _bounds.X - monitorOrigin.X, oy = _bounds.Y - monitorOrigin.Y;
        for (int y = 0; y < h; y += 1)
        for (int x = 0; x < w; x += 1)
        {
            int cx = ox + x, cy = oy + y;
            if (cx < 0 || cy < 0 || cx >= canvas.Width || cy >= canvas.Height) continue;
            uint p = _bits[(long)y * w + x];
            double ca = _alpha / 255.0;
            double a = (p >> 24) / 255.0 * ca;
            if (a <= 0) continue;
            var d = canvas.GetPixel(cx, cy);
            int r = (int)Math.Min(255, ((p >> 16) & 0xFF) * ca + d.R * (1 - a));
            int g = (int)Math.Min(255, ((p >> 8) & 0xFF) * ca + d.G * (1 - a));
            int b = (int)Math.Min(255, (p & 0xFF) * ca + d.B * (1 - a));
            canvas.SetPixel(cx, cy, Color.FromArgb(r, g, b));
        }
    }

    public IntPtr Handle => _hwnd;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Native.DestroyWindow(_hwnd);
        Native.SelectObject(_memDc, _oldBitmap);
        Native.DeleteObject(_bitmap);
        Native.DeleteDC(_memDc);
    }
}
