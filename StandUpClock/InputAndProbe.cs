namespace StandUpClock;

/// <summary>
/// Tracks the time of the last *real* keyboard/mouse input.
/// Input that we inject ourselves (keyboard LED blinking) is filtered out.
/// </summary>
internal sealed class InputTracker
{
    private uint _lastSeen;
    private uint _lastReal;

    public InputTracker()
    {
        var lii = new Native.LASTINPUTINFO { cbSize = 8 };
        _lastReal = Native.GetLastInputInfo(ref lii) ? lii.dwTime : (uint)Environment.TickCount;
        _lastSeen = _lastReal;
    }

    /// <param name="lastInjectTick">Environment.TickCount when we last injected a key, or 0.</param>
    public void Poll(int lastInjectTick)
    {
        var lii = new Native.LASTINPUTINFO { cbSize = 8 };
        if (!Native.GetLastInputInfo(ref lii) || lii.dwTime == _lastSeen) return;
        _lastSeen = lii.dwTime;

        if (lastInjectTick != 0)
        {
            int delta = unchecked((int)(lii.dwTime - (uint)lastInjectTick));
            if (delta >= -50 && delta <= 300) return; // that was us
        }
        _lastReal = lii.dwTime;
    }

    public double IdleSeconds => unchecked((uint)Environment.TickCount - _lastReal) / 1000.0;

    /// <summary>Treat "now" as the last input (e.g. after unlocking the session).</summary>
    public void MarkActive() => _lastReal = (uint)Environment.TickCount;
}

/// <summary>Queries about what the user is doing (fullscreen apps, video playback).</summary>
internal static class SystemProbe
{
    public static int NotificationState()
    {
        try { return Native.SHQueryUserNotificationState(out var s) == 0 ? s : 0; }
        catch { return 0; }
    }

    /// <summary>A D3D exclusive-fullscreen app owns the screen: nothing can be drawn over it.</summary>
    public static bool IsExclusiveFullscreen(int state) => state == Native.QUNS_RUNNING_D3D_FULL_SCREEN;

    /// <summary>Some fullscreen app / presentation is running (the user is probably watching it).</summary>
    public static bool IsFullscreenActivity(int state) =>
        state is Native.QUNS_BUSY or Native.QUNS_RUNNING_D3D_FULL_SCREEN or Native.QUNS_PRESENTATION_MODE or Native.QUNS_APP;

    /// <summary>Some app (typically a video player) asks the display to stay on.</summary>
    public static bool DisplayRequired()
    {
        try
        {
            return Native.CallNtPowerInformation(Native.SystemExecutionState, IntPtr.Zero, 0, out var st, 4) == 0
                   && (st & Native.ES_DISPLAY_REQUIRED) != 0;
        }
        catch { return false; }
    }
}
