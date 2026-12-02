namespace StandUpClock;

internal enum Phase { Working, Alerting }

/// <summary>
/// The reminder state machine.
///   Working  --(sat for WorkMinutes)-->  Alerting  --(left keyboard/mouse for LeaveSeconds)-->  Working
/// Sitting time only counts while the user is present; leaving naturally for AwayResetMinutes resets the cycle.
/// There is deliberately no snooze / skip.
/// </summary>
internal sealed class ReminderEngine
{
    private readonly AppSettings _s;
    private readonly AppState _state;

    private bool _away;          // user is currently away (in Working phase)
    private bool _locked;
    private DateTime _lockStartUtc;
    private double _standAccumulated;
    private double _awayAccumulated;

    public ReminderEngine(AppSettings settings, AppState state)
    {
        _s = settings;
        _state = state;
    }

    public event Action? AlertStarted;
    public event Action? AlertCompleted;
    public event Action? PeriodicBreakReset;

    public Phase Phase => _state.Phase;
    public double WorkElapsed => _state.WorkElapsed;
    public double CycleWorkSeconds => _state.CycleWorkSeconds;
    public double AlertElapsed => _state.AlertElapsed;
    public double Remaining => Math.Max(0, _state.CycleWorkSeconds - _state.WorkElapsed);
    public bool IsAway => _away;
    public bool IsLocked => _locked;
    public DailyStats Today => _state.Today;

    /// <summary>0..1 progress of the "get up" requirement while alerting.</summary>
    public double LeaveProgress { get; private set; }
    public double StandAccumulated => _standAccumulated;
    public int StretchReps { get; private set; }
    /// <summary>True when periodic check during Working detected Standing/Away and is counting toward reset.</summary>
    public bool IsStandingBreak { get; private set; }
    public double StandingBreakAccumulated { get; private set; }
    /// <summary>True when camera mode is selected but camera is unavailable, so we fell back to keyboard/mouse idle.</summary>
    public bool UsingFallback { get; private set; }
    public PostureState LastPosture { get; private set; } = PostureState.Unknown;

    public bool InPrewarn => Phase == Phase.Working && !_away && !_locked
                             && _s.PrewarnSeconds > 0 && Remaining <= _s.PrewarnSeconds;

    /// <summary>Called once at startup: continue where we left off before the app was closed.</summary>
    public void Restore()
    {
        _state.Today = DailyStats.EnsureToday(_state.Today);
        double gap = _state.SavedAtUtc == default ? double.MaxValue
            : Math.Max(0, (DateTime.UtcNow - _state.SavedAtUtc).TotalSeconds);

        if (_state.CycleWorkSeconds <= 0)
        {
            StartNewCycle("first run");
            return;
        }

        if (_state.Phase == Phase.Alerting)
        {
            if (gap >= _s.LeaveSeconds)
                CompleteAlert($"app was off for {gap:F0}s");
            else
            {
                Log.Info($"resume alert after {gap:F0}s off");
                AlertStarted?.Invoke();
            }
        }
        else if (gap >= _s.AwayResetMinutes * 60)
        {
            StartNewCycle($"app was off for {gap:F0}s");
        }
        else
        {
            Log.Info($"resume cycle at {_state.WorkElapsed:F0}/{_state.CycleWorkSeconds:F0}s");
        }
    }

    /// <param name="dt">Seconds since the last tick.</param>
    /// <param name="idleSeconds">Seconds since the last real keyboard/mouse input.</param>
    /// <param name="presenceHint">True when the user is probably present without typing (fullscreen video etc.).</param>
    /// <param name="camera">Latest camera posture snapshot (when camera monitoring is running).</param>
    public void Tick(double dt, double idleSeconds, bool presenceHint, CameraSnapshot? camera = null)
    {
        _state.Today = DailyStats.EnsureToday(_state.Today);
        if (_locked) return;

        if (_state.Phase == Phase.Working)
        {
            // Periodic camera posture check during Working:
            // If standing or away, pause sitting timer and count toward StandSeconds -> reset countdown.
            if (camera is { IsRunning: true, IsAvailable: true })
            {
                LastPosture = camera.Value.Posture;
                if (camera.Value.Posture is PostureState.Standing or PostureState.Away)
                {
                    IsStandingBreak = true;
                    StandingBreakAccumulated += dt;
                    _state.Today.ActivitySeconds += dt;
                    if (StandingBreakAccumulated >= Math.Max(1, _s.StandSeconds))
                    {
                        if (_state.WorkElapsed > 60)
                        {
                            RecordSitting(_state.WorkElapsed);
                            _state.Today.StandCount++;
                        }
                        StartNewCycle(camera.Value.Posture == PostureState.Away
                            ? "periodic check: away long enough"
                            : "periodic check: standing long enough");
                        PeriodicBreakReset?.Invoke();
                    }
                    return;
                }
                else if (camera.Value.Posture == PostureState.Seated)
                {
                    IsStandingBreak = false;
                    StandingBreakAccumulated = 0;
                }
            }
            else
            {
                IsStandingBreak = false;
                StandingBreakAccumulated = 0;
            }

            double awayThreshold = _s.AwayResetMinutes * 60;
            if (idleSeconds >= awayThreshold && !presenceHint)
            {
                if (!_away)
                {
                    _away = true;
                    RecordSitting(_state.WorkElapsed - awayThreshold);
                    Log.Info("user away; cycle will restart on return");
                }
                return;
            }
            if (_away)
            {
                _away = false;
                StartNewCycle("user returned after a break");
                return;
            }

            _state.WorkElapsed += dt;
            _state.Today.SittingSeconds += dt;
            if (_state.WorkElapsed >= _state.CycleWorkSeconds)
                BeginAlert();
        }
        else
        {
            _state.AlertElapsed += dt;
            bool wantCamera = _s.DismissMode is DismissMode.CameraStandHold or DismissMode.CameraStandAndStretch;
            bool camReady = wantCamera && camera is { IsRunning: true, IsAvailable: true };
            UsingFallback = wantCamera && !camReady;

            if (camReady)
            {
                var snap = camera!.Value;
                LastPosture = snap.Posture;
                StretchReps = snap.StretchReps;

                if (snap.Posture == PostureState.Seated)
                    _state.Today.SittingSeconds += dt;

                if (_s.DismissMode == DismissMode.CameraStandHold)
                {
                    // Standing (even while typing!) OR walking away both count; sitting pauses without resetting.
                    if (snap.Posture is PostureState.Standing or PostureState.Away)
                    {
                        _standAccumulated += dt;
                        _state.Today.ActivitySeconds += dt;
                    }
                    LeaveProgress = Math.Clamp(_standAccumulated / Math.Max(1, _s.StandSeconds), 0, 1);
                    if (LeaveProgress >= 1)
                        CompleteAlert(snap.Posture == PostureState.Away ? "camera away" : "stood up long enough");
                }
                else // CameraStandAndStretch
                {
                    if (snap.Posture is PostureState.Standing or PostureState.Away || snap.IsHoldingStretch)
                        _state.Today.ActivitySeconds += dt;
                    if (snap.Posture == PostureState.Away)
                        _awayAccumulated += dt;
                    double stretchProg = (double)snap.StretchReps / Math.Max(1, _s.StretchTargetReps);
                    double awayProg = _awayAccumulated / Math.Max(1, _s.LeaveSeconds);
                    LeaveProgress = Math.Clamp(Math.Max(stretchProg, awayProg), 0, 1);
                    if (LeaveProgress >= 1)
                        CompleteAlert(stretchProg >= 1 ? "completed stretches" : "camera away");
                }
            }
            else
            {
                LastPosture = PostureState.Unknown;
                double awayFor = Math.Min(idleSeconds, _state.AlertElapsed);
                if (idleSeconds < 10) _state.Today.SittingSeconds += dt;
                else _state.Today.ActivitySeconds += dt;
                double kbProg = Math.Clamp(awayFor / Math.Max(1, _s.LeaveSeconds), 0, 1);
                double prevStandProg = _s.DismissMode == DismissMode.CameraStandHold
                    ? Math.Clamp(_standAccumulated / Math.Max(1, _s.StandSeconds), 0, 1)
                    : 0;
                LeaveProgress = Math.Max(kbProg, prevStandProg);
                if (kbProg >= 1)
                    CompleteAlert(UsingFallback ? "camera unavailable; left keyboard/mouse" : "left keyboard/mouse long enough");
            }
        }
    }

    /// <summary>User chose to get up now (tray menu).</summary>
    public void TriggerNow()
    {
        if (_state.Phase == Phase.Working) BeginAlert();
    }

    public void OnLock()
    {
        if (_locked) return;
        _locked = true;
        _lockStartUtc = DateTime.UtcNow;
        Log.Info("session locked / suspended");
    }

    public void OnUnlock()
    {
        if (!_locked) return;
        _locked = false;
        double dur = (DateTime.UtcNow - _lockStartUtc).TotalSeconds;
        Log.Info($"session unlocked after {dur:F0}s");
        if (_state.Phase == Phase.Working && dur >= _s.AwayResetMinutes * 60)
        {
            RecordSitting(_state.WorkElapsed);
            _state.Today.ActivitySeconds += Math.Min(dur, 1800);
            StartNewCycle("locked long enough");
        }
        else if (_state.Phase == Phase.Alerting && dur >= _s.LeaveSeconds)
        {
            _state.Today.ActivitySeconds += Math.Min(dur, 1800);
            CompleteAlert("locked long enough");
        }
    }

    private void BeginAlert()
    {
        _state.Phase = Phase.Alerting;
        _state.AlertElapsed = 0;
        LeaveProgress = 0;
        _standAccumulated = 0;
        _awayAccumulated = 0;
        StretchReps = 0;
        IsStandingBreak = false;
        StandingBreakAccumulated = 0;
        UsingFallback = false;
        LastPosture = PostureState.Unknown;
        Log.Info($"ALERT after sitting {_state.WorkElapsed:F0}s");
        AlertStarted?.Invoke();
    }

    private void CompleteAlert(string reason)
    {
        double targetSec = _s.DismissMode == DismissMode.CameraStandHold ? _s.StandSeconds : _s.LeaveSeconds;
        double response = Math.Max(0, _state.AlertElapsed - targetSec);
        RecordSitting(_state.WorkElapsed + response);
        _state.Today.StandCount++;
        _state.Today.TotalResponseSeconds += response;
        Log.Info($"alert complete ({reason}); response {response:F0}s");
        StartNewCycle(reason);
        AlertCompleted?.Invoke();
    }

    private void StartNewCycle(string reason)
    {
        _state.Phase = Phase.Working;
        _state.WorkElapsed = 0;
        _state.AlertElapsed = 0;
        _state.CycleWorkSeconds = _s.WorkMinutes * 60;
        LeaveProgress = 0;
        _standAccumulated = 0;
        _awayAccumulated = 0;
        StretchReps = 0;
        IsStandingBreak = false;
        StandingBreakAccumulated = 0;
        UsingFallback = false;
        LastPosture = PostureState.Unknown;
        _away = false;
        Log.Info($"new cycle ({reason}), {_state.CycleWorkSeconds:F0}s");
    }

    private void RecordSitting(double seconds)
    {
        if (seconds > _state.Today.LongestSittingSeconds)
            _state.Today.LongestSittingSeconds = seconds;
    }
}
