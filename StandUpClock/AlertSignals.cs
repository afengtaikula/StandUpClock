using System.IO;
using System.Media;

namespace StandUpClock;

/// <summary>
/// Non-visual reminders, used when an exclusive-fullscreen app hides the glow
/// (or always, if the user wants sound): a soft two-tone chime and keyboard LED blinking.
/// </summary>
internal sealed class AlertSignals : IDisposable
{
    private SoundPlayer? _player;
    private MemoryStream? _wav;
    private int _wavVolume = -1;
    private DateTime _nextSound = DateTime.MinValue;

    private LedKey _ledKey = LedKey.None;
    private bool _ledToggled;          // LED currently toggled away from the user's state
    private DateTime _nextLedEvent = DateTime.MinValue;

    /// <summary>Environment.TickCount of our last injected key event (so idle tracking can ignore it).</summary>
    public int LastInjectTick { get; private set; }

    public void Tick(bool soundActive, bool ledActive, AppSettings s)
    {
        var now = DateTime.UtcNow;

        // ---- sound ----
        if (soundActive && s.SoundVolume > 0)
        {
            if (now >= _nextSound)
            {
                PlayChime(s.SoundVolume);
                _nextSound = now.AddSeconds(s.SoundIntervalSeconds);
            }
        }
        else
        {
            _nextSound = DateTime.MinValue; // play immediately next time it becomes active
        }

        // ---- keyboard LED ----
        var wantedKey = ledActive ? s.FallbackLed : LedKey.None;
        if (wantedKey != _ledKey)
        {
            RestoreLed();
            _ledKey = wantedKey;
            _nextLedEvent = now;
        }
        if (_ledKey != LedKey.None && now >= _nextLedEvent)
        {
            ToggleKey(_ledKey);
            _ledToggled = !_ledToggled;
            // short flash, longer pause
            _nextLedEvent = now.AddMilliseconds(_ledToggled ? 350 : 900);
        }
    }

    public void Stop()
    {
        RestoreLed();
        _ledKey = LedKey.None;
        _nextSound = DateTime.MinValue;
    }

    /// <summary>Play a single chime now (used by the settings preview).</summary>
    public void PlayChime(int volume)
    {
        try
        {
            if (_player == null || _wavVolume != volume)
            {
                _player?.Dispose();
                _wav?.Dispose();
                _wav = BuildChime(volume / 100.0);
                _player = new SoundPlayer(_wav);
                _player.Load();
                _wavVolume = volume;
            }
            _player.Play();
        }
        catch (Exception ex) { Log.Error("play chime", ex); }
    }

    private void RestoreLed()
    {
        if (_ledToggled && _ledKey != LedKey.None)
            ToggleKey(_ledKey);
        _ledToggled = false;
    }

    private void ToggleKey(LedKey key)
    {
        (byte vk, byte scan, uint ext) = key switch
        {
            LedKey.ScrollLock => ((byte)0x91, (byte)0x46, 0u),
            LedKey.NumLock => ((byte)0x90, (byte)0x45, 1u),
            LedKey.CapsLock => ((byte)0x14, (byte)0x3A, 0u),
            _ => ((byte)0, (byte)0, 0u),
        };
        if (vk == 0) return;
        LastInjectTick = Environment.TickCount;
        Native.keybd_event(vk, scan, ext, UIntPtr.Zero);
        Native.keybd_event(vk, scan, ext | 0x2 /* KEYEVENTF_KEYUP */, UIntPtr.Zero);
    }

    /// <summary>Generate a soft two-tone chime as an in-memory 16-bit PCM WAV.</summary>
    private static MemoryStream BuildChime(double volume)
    {
        const int rate = 22050;
        var samples = new List<short>();
        void Tone(double freq, double seconds)
        {
            int n = (int)(rate * seconds);
            for (int i = 0; i < n; i++)
            {
                double t = (double)i / rate;
                double env = Math.Min(1, t / 0.01) * Math.Exp(-4.0 * t / seconds);
                double v = Math.Sin(2 * Math.PI * freq * t) * 0.8 + Math.Sin(4 * Math.PI * freq * t) * 0.2;
                samples.Add((short)(v * env * volume * 0.7 * short.MaxValue));
            }
        }
        void Silence(double seconds) => samples.AddRange(new short[(int)(rate * seconds)]);

        Tone(659.25, 0.22);  // E5
        Silence(0.05);
        Tone(880.00, 0.35);  // A5
        Silence(0.05);

        var ms = new MemoryStream();
        var w = new BinaryWriter(ms);
        int dataLen = samples.Count * 2;
        w.Write("RIFF"u8.ToArray()); w.Write(36 + dataLen); w.Write("WAVE"u8.ToArray());
        w.Write("fmt "u8.ToArray()); w.Write(16); w.Write((short)1); w.Write((short)1);
        w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8.ToArray()); w.Write(dataLen);
        foreach (var s in samples) w.Write(s);
        w.Flush();
        ms.Position = 0;
        return ms;
    }

    public void Dispose()
    {
        Stop();
        _player?.Dispose();
        _wav?.Dispose();
    }
}
