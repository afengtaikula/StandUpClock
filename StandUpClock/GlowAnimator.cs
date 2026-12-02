namespace StandUpClock;

/// <summary>Turns engine state into glow thickness / opacity each frame (escalation, breathing, fade-out).</summary>
internal sealed class GlowAnimator
{
    private double _envThickness;   // smoothed 0..1
    private double _envOpacity;     // smoothed 0..1
    private double _phase;          // pulse phase accumulator (cycles)

    public bool Active => _envOpacity > 0.004;

    /// <summary>Returns (thickness 0..1, opacity 0..1) for this frame.</summary>
    public (double Thickness, double Opacity) Step(double dt, GlowTarget target, AppSettings s)
    {
        double maxOp = s.GlowMaxOpacity / 100.0;
        double tThick, tOp, freq, pulseDepth;

        switch (target.Mode)
        {
            case GlowMode.Alert:
            {
                if (target.IsActiveBreak)
                {
                    // User stood up / left seat: dim glow to 10% thickness and 10% brightness
                    // until the full activity duration completes (re-brightens immediately if they sit back down).
                    tThick = 0.10;
                    tOp = maxOp * 0.10;
                    freq = 0.25;
                    pulseDepth = 0.15;
                }
                else
                {
                    double level = Math.Clamp(target.AlertElapsed / (s.EscalateMinutes * 60.0), 0, 1);
                    tThick = Lerp(0.35, 1.0, level);
                    tOp = maxOp * Lerp(0.6, 1.0, level);
                    freq = Lerp(0.35, 1.2, level);
                    pulseDepth = 0.45;
                }
                break;
            }
            case GlowMode.Prewarn:
                tThick = 0.16;
                tOp = maxOp * 0.4;
                freq = 0.25;
                pulseDepth = 0.25;
                break;
            case GlowMode.Preview:
                tThick = 1.0;
                tOp = maxOp;
                freq = 1.0;
                pulseDepth = 0.45;
                break;
            default:
                tThick = _envThickness;
                tOp = 0;
                freq = 0.5;
                pulseDepth = 0;
                break;
        }

        // Smooth the envelope so changes (start, progress, fade-out) never pop.
        double k = Math.Min(1, dt * 4);
        _envThickness += (tThick - _envThickness) * k;
        _envOpacity += (tOp - _envOpacity) * k;
        if (target.Mode == GlowMode.Off && _envOpacity < 0.01) _envOpacity = 0;

        _phase = (_phase + freq * dt) % 1.0;
        double pulse = 0.5 + 0.5 * Math.Sin(2 * Math.PI * _phase);
        double opacity = _envOpacity * (1 - pulseDepth + pulseDepth * pulse);
        return (_envThickness, opacity);
    }

    private static double Lerp(double a, double b, double t) => a + (b - a) * t;
}

internal enum GlowMode { Off, Prewarn, Alert, Preview }

internal readonly record struct GlowTarget(GlowMode Mode, double AlertElapsed = 0, double Progress = 0, bool IsActiveBreak = false);
