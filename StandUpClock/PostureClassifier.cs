namespace StandUpClock;

internal enum PostureState
{
    Unknown,
    Seated,
    Standing,
    Away,
}

internal enum DismissMode
{
    /// <summary>Camera: stand up for N seconds (can keep typing/using mouse) OR walk away.</summary>
    CameraStandHold,
    /// <summary>Camera: stand up + overhead stretch N reps (or walk away for full duration).</summary>
    CameraStandAndStretch,
    /// <summary>No camera: leave keyboard & mouse idle for N seconds.</summary>
    LeaveKeyboard,
}

/// <summary>Saved baseline from the 2-step sit/stand calibration wizard.</summary>
internal sealed class CalibrationData
{
    public bool IsCalibrated { get; set; }
    public float SeatedAnchorY { get; set; } = 0.65f;
    public float SeatedHeadY { get; set; } = 0.45f;
    public float StandingAnchorY { get; set; } = 0.28f;
    /// <summary>True if standing close to a monitor-top webcam puts the head above the top edge of the frame.</summary>
    public bool StandingHeadOutOfFrame { get; set; }
    /// <summary>True when a standing desk rises with the camera so background edge signatures separate seated vs standing.</summary>
    public bool UseBackgroundMatching { get; set; }
    public string SeatedBgEdgeB64 { get; set; } = "";
    public string StandingBgEdgeB64 { get; set; } = "";
}

/// <summary>
/// Turns raw MoveNet poses (+ optional standing-desk background edge signatures) into
/// smoothed PostureState + height-independent overhead stretch rep count.
/// </summary>
internal sealed class PostureClassifier
{
    private readonly Queue<PostureState> _window = new();
    private const int WindowSize = 4; // ~0.8s at 5 FPS

    private double _noPersonSeconds;
    private double _handsRaisedSeconds;
    private bool _stretchLatched;

    private string? _cachedSitB64, _cachedStandB64;
    private byte[]? _seatedBg, _standingBg;

    public PostureState Current { get; private set; } = PostureState.Unknown;
    public int StretchReps { get; private set; }
    public bool IsHoldingStretch => _handsRaisedSeconds > 0.15 && !_stretchLatched;
    public bool MatchedByBackground { get; private set; }
    public double LastSimSit { get; private set; }
    public double LastSimStand { get; private set; }
    public int LastBgCells { get; private set; }

    public void Reset()
    {
        _window.Clear();
        _noPersonSeconds = 0;
        _handsRaisedSeconds = 0;
        _stretchLatched = false;
        Current = PostureState.Unknown;
        StretchReps = 0;
        MatchedByBackground = false;
        LastSimSit = 0;
        LastSimStand = 0;
        LastBgCells = 0;
    }

    public PostureState Update(PoseFrame pose, CalibrationData cal, double dt, BackgroundMatcher.BgSample? bg = null)
    {
        EnsureBgCache(cal);
        PostureState raw = ClassifyRaw(pose, cal, dt, bg);

        _window.Enqueue(raw);
        while (_window.Count > WindowSize) _window.Dequeue();

        // Majority vote in the short window to eliminate single-frame flicker.
        Current = _window
            .GroupBy(s => s)
            .OrderByDescending(g => g.Count())
            .First().Key;

        // Height-independent overhead stretch tracking: works regardless of standing-desk height.
        if (pose.HasPerson && pose.HandsRaised)
        {
            _handsRaisedSeconds += dt;
            if (!_stretchLatched && _handsRaisedSeconds >= 0.8)
            {
                _stretchLatched = true;
                StretchReps++;
            }
        }
        else if (!pose.HandsRaised)
        {
            _handsRaisedSeconds = 0;
            _stretchLatched = false;
        }

        return Current;
    }

    private void EnsureBgCache(CalibrationData cal)
    {
        if (cal.SeatedBgEdgeB64 != _cachedSitB64)
        {
            _cachedSitB64 = cal.SeatedBgEdgeB64;
            _seatedBg = BackgroundMatcher.Decode(_cachedSitB64);
        }
        if (cal.StandingBgEdgeB64 != _cachedStandB64)
        {
            _cachedStandB64 = cal.StandingBgEdgeB64;
            _standingBg = BackgroundMatcher.Decode(_cachedStandB64);
        }
    }

    private PostureState ClassifyRaw(PoseFrame pose, CalibrationData cal, double dt, BackgroundMatcher.BgSample? bg)
    {
        MatchedByBackground = false;
        if (!pose.HasPerson)
        {
            _noPersonSeconds += dt;
            return _noPersonSeconds >= 1.5 ? PostureState.Away : Current == PostureState.Unknown ? PostureState.Seated : Current;
        }
        _noPersonSeconds = 0;

        // Case 0 (Standing desk): background behind the user shifted because the desk & monitor rose.
        bool bgSaysSeated = false;
        if (cal.IsCalibrated && cal.UseBackgroundMatching && bg is { } curBg
            && _seatedBg != null && _standingBg != null)
        {
            double simSit = BackgroundMatcher.Similarity(curBg, _seatedBg, out int cSit);
            double simStand = BackgroundMatcher.Similarity(curBg, _standingBg, out int cStand);
            LastSimSit = simSit;
            LastSimStand = simStand;
            LastBgCells = Math.Min(cSit, cStand);

            if (LastBgCells >= 80)
            {
                if (simStand > simSit + 0.03 && simStand >= 0.35)
                {
                    MatchedByBackground = true;
                    return PostureState.Standing;
                }
                if (simSit > simStand + 0.03)
                    bgSaysSeated = true;
            }
        }

        float? headY = pose.HeadY;
        float? anchorY = pose.AnchorY;

        // Case 1: Head rose out of the top of the frame (standing without raising the desk),
        // while shoulders/torso/arms/hips are still visible.
        bool headOut = (headY == null || headY < 0.08f) && pose.BodyVisible;
        if (headOut && (!cal.IsCalibrated || cal.StandingHeadOutOfFrame || cal.SeatedHeadY > 0.22f))
            return PostureState.Standing;

        // Case 2: Head/shoulders are in frame — compare vertical position against seated baseline.
        if (cal.IsCalibrated)
        {
            if (bgSaysSeated)
            {
                // Desk is clearly at seated height; only count as standing if user stood up high without raising desk.
                if (anchorY is { } ay2 && cal.SeatedAnchorY - ay2 >= 0.18f) return PostureState.Standing;
                return PostureState.Seated;
            }
            if (anchorY is { } ay)
            {
                float delta = cal.SeatedAnchorY - cal.StandingAnchorY;
                // Guard against negative delta when a standing desk puts the head lower than seated.
                float requiredLift = delta > 0.06f ? Math.Max(0.08f, delta * 0.52f) : 0.14f;
                if (ay <= cal.SeatedAnchorY - requiredLift) return PostureState.Standing;
            }
            if (headY is { } hy && cal.SeatedHeadY - hy >= 0.14f)
                return PostureState.Standing;
            return PostureState.Seated;
        }
        else
        {
            // Uncalibrated heuristic for monitor-top webcam:
            // standing raises shoulders/head into the upper ~28% of the frame.
            if (pose.ShoulderY is { } sy && sy < 0.30f) return PostureState.Standing;
            if (headY is { } hy && hy < 0.14f && pose.BodyVisible) return PostureState.Standing;
            return PostureState.Seated;
        }
    }
}
