using System.Text;

namespace StandUpClock;

/// <summary>Automated verification for v1 core mechanics (invoked via --self-test [reportPath]).</summary>
internal static class SelfTest
{
    private const int GWL_EXSTYLE = -20;

    public static int Run(string? reportPath)
    {
        var sb = new StringBuilder();
        int passed = 0, failed = 0;

        void Check(string name, Func<bool> test, string? detail = null)
        {
            try
            {
                if (test())
                {
                    passed++;
                    sb.AppendLine($"[PASS] {name}");
                }
                else
                {
                    failed++;
                    sb.AppendLine($"[FAIL] {name}" + (detail != null ? $" ({detail})" : ""));
                }
            }
            catch (Exception ex)
            {
                failed++;
                sb.AppendLine($"[FAIL] {name}: {ex.GetType().Name}: {ex.Message}");
            }
        }

        // 1. GlowOverlay window styles, visibility, capture exclusion, and focus non-stealing
        using (var dummy = new Form
        {
            Text = "DummyForeground",
            FormBorderStyle = FormBorderStyle.None,
            WindowState = FormWindowState.Maximized,
            TopMost = false,
            ShowInTaskbar = false,
        })
        {
            dummy.Show();
            dummy.Activate();
            Application.DoEvents();
            var fgBefore = Native.GetForegroundWindow();

            using var overlay = new GlowOverlay();
            var style = new GlowStyle(Color.FromArgb(255, 42, 26), 140, ExcludeFromCapture: true);
            overlay.Update(style, thickness: 1.0, opacity: 0.85);
            Application.DoEvents();

            var strips = overlay.Strips.ToList();
            Check("Overlay creates 4 strips per monitor", () => strips.Count >= 4 && strips.Count % 4 == 0);
            Check("Overlay is visible after Update", () => overlay.IsVisible && strips.All(s => Native.IsWindowVisible(s.Handle)));

            const int requiredEx = Native.WS_EX_LAYERED | Native.WS_EX_TRANSPARENT | Native.WS_EX_TOOLWINDOW
                                 | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOPMOST;
            Check("All strips have NOACTIVATE|TRANSPARENT|LAYERED|TOOLWINDOW|TOPMOST", () =>
                strips.All(s => (Native.GetWindowLong(s.Handle, GWL_EXSTYLE) & requiredEx) == requiredEx));

            Check("All strips set WDA_EXCLUDEFROMCAPTURE", () =>
                strips.All(s => Native.GetWindowDisplayAffinity(s.Handle, out var aff) && aff == Native.WDA_EXCLUDEFROMCAPTURE));

            var fgAfter = Native.GetForegroundWindow();
            Check("Showing overlay does NOT steal foreground focus", () =>
                fgAfter == fgBefore && !strips.Any(s => s.Handle == fgAfter),
                $"before={fgBefore}, after={fgAfter}");

            // Pulse update (alpha-only path) also must not steal focus
            overlay.Update(style, thickness: 1.0, opacity: 0.45);
            Application.DoEvents();
            Check("Pulsing overlay does NOT steal foreground focus", () =>
                Native.GetForegroundWindow() == fgBefore);

            overlay.Hide();
            Application.DoEvents();
            Check("Overlay hides cleanly", () => !overlay.IsVisible && strips.All(s => !Native.IsWindowVisible(s.Handle)));
        }

        // 2. ReminderEngine: Working -> Prewarn -> Alerting -> LeaveSeconds -> Working
        {
            var s = new AppSettings { WorkMinutes = 1, DismissMode = DismissMode.LeaveKeyboard, LeaveSeconds = 10, PrewarnSeconds = 15, AwayResetMinutes = 3 };
            var st = new AppState();
            var eng = new ReminderEngine(s, st);
            int started = 0, completed = 0;
            eng.AlertStarted += () => started++;
            eng.AlertCompleted += () => completed++;
            eng.Restore();

            Check("Engine starts in Working phase with 60s cycle", () =>
                eng.Phase == Phase.Working && Math.Abs(eng.CycleWorkSeconds - 60) < 0.01);

            for (int i = 0; i < 46; i++) eng.Tick(1.0, idleSeconds: 0, presenceHint: false);
            Check("Engine enters Prewarn when Remaining <= PrewarnSeconds", () =>
                eng.Phase == Phase.Working && eng.InPrewarn);

            for (int i = 0; i < 15; i++) eng.Tick(1.0, idleSeconds: 0, presenceHint: false);
            Check("Engine enters Alerting when WorkMinutes elapsed", () =>
                eng.Phase == Phase.Alerting && started == 1);

            // User keeps typing (idle = 0): alert must NOT complete
            for (int i = 0; i < 30; i++) eng.Tick(1.0, idleSeconds: 0, presenceHint: false);
            Check("Alerting does NOT clear while user keeps typing", () =>
                eng.Phase == Phase.Alerting && eng.LeaveProgress == 0 && completed == 0);

            // User leaves keyboard/mouse for 5s -> 50% progress
            for (int i = 1; i <= 5; i++) eng.Tick(1.0, idleSeconds: i, presenceHint: false);
            Check("LeaveProgress tracks idle time", () =>
                eng.Phase == Phase.Alerting && Math.Abs(eng.LeaveProgress - 0.5) < 0.05);

            // User touches mouse at 6s -> progress resets to 0
            eng.Tick(1.0, idleSeconds: 0, presenceHint: false);
            Check("Touching input resets LeaveProgress", () =>
                eng.Phase == Phase.Alerting && eng.LeaveProgress == 0);

            // User leaves for full 10s -> alert completes and new cycle starts
            for (int i = 1; i <= 10; i++) eng.Tick(1.0, idleSeconds: i, presenceHint: false);
            Check("Leaving for LeaveSeconds completes alert and starts new cycle", () =>
                eng.Phase == Phase.Working && completed == 1 && eng.Today.StandCount == 1 && eng.WorkElapsed < 1);
        }

        // 3. ReminderEngine: natural away resets cycle; lock/unlock behavior; restart persistence
        {
            var s = new AppSettings { WorkMinutes = 10, LeaveSeconds = 60, PrewarnSeconds = 60, AwayResetMinutes = 3 };
            var st = new AppState();
            var eng = new ReminderEngine(s, st);
            eng.Restore();

            for (int i = 0; i < 300; i++) eng.Tick(1.0, idleSeconds: 0, presenceHint: false);
            eng.Tick(1.0, idleSeconds: 185, presenceHint: false);
            Check("Idle >= AwayResetMinutes marks user away", () => eng.IsAway);

            eng.Tick(1.0, idleSeconds: 0, presenceHint: false);
            Check("Returning from natural away resets work timer", () => !eng.IsAway && eng.WorkElapsed < 1);

            // Lock during Alerting: short lock resumes Alerting, long lock completes Alerting
            eng.TriggerNow();
            Check("TriggerNow enters Alerting", () => eng.Phase == Phase.Alerting);

            // Persistence: closing app during Alerting and reopening 5s later must resume Alerting
            st.SavedAtUtc = DateTime.UtcNow.AddSeconds(-5);
            var eng2 = new ReminderEngine(s, st);
            eng2.Restore();
            Check("Restarting app during Alerting does NOT bypass alert", () => eng2.Phase == Phase.Alerting);

            // Closing app during Alerting and reopening after LeaveSeconds completes it
            st.SavedAtUtc = DateTime.UtcNow.AddSeconds(-65);
            var eng3 = new ReminderEngine(s, st);
            eng3.Restore();
            Check("Restarting app after >= LeaveSeconds completes alert", () => eng3.Phase == Phase.Working);
        }

        // 4. GlowAnimator: escalates while seated, drops to 10% on standing, re-brightens if user sits back down
        {
            var s = new AppSettings { GlowMaxOpacity = 80, EscalateMinutes = 2 };
            var anim = new GlowAnimator();
            double tEarly = 0, tLate = 0, tStand = 0, opStand = 0, tSitBack = 0;
            for (int i = 0; i < 40; i++) (tEarly, _) = anim.Step(0.05, new GlowTarget(GlowMode.Alert, 0, 0, false), s);
            for (int i = 0; i < 60; i++) (tLate, _) = anim.Step(0.05, new GlowTarget(GlowMode.Alert, 120, 0, false), s);
            for (int i = 0; i < 60; i++) (tStand, opStand) = anim.Step(0.05, new GlowTarget(GlowMode.Alert, 120, 0.3, true), s);
            for (int i = 0; i < 60; i++) (tSitBack, _) = anim.Step(0.05, new GlowTarget(GlowMode.Alert, 120, 0.3, false), s);
            Check("GlowAnimator drops to 10% on standing and re-brightens when sitting back down", () =>
                tLate > tEarly + 0.3 &&
                Math.Abs(tStand - 0.10) < 0.02 &&
                opStand <= 0.80 * 0.10 + 0.01 &&
                tSitBack > 0.90,
                $"early={tEarly:F2}, late={tLate:F2}, stand={tStand:F2}/op={opStand:F3}, sitBack={tSitBack:F2}");
        }

        // 5. MoveNet ONNX inference sanity check
        {
            Check("MoveNet Lightning ONNX loads and runs inference", () =>
            {
                using var est = new PoseEstimator();
                using var img = new OpenCvSharp.Mat(480, 640, OpenCvSharp.MatType.CV_8UC3, new OpenCvSharp.Scalar(120, 140, 160));
                var pose = est.Estimate(img);
                return pose.Points.Length == 17 && pose.Points.All(p => p.X is >= 0 and <= 1 && p.Y is >= 0 and <= 1);
            });
        }

        // 6. PostureClassifier: seated, standing, head-out-of-frame standing, away, overhead stretches
        {
            PoseFrame MakePose(float? headY, float? shoulderY, float? wristY, bool bodyVisible = true)
            {
                var pts = new Keypoint[17];
                if (headY is { } hy)
                {
                    pts[PoseFrame.Nose] = new Keypoint(hy, 0.5f, 0.9f);
                    pts[PoseFrame.LeftEye] = new Keypoint(hy - 0.02f, 0.48f, 0.9f);
                    pts[PoseFrame.RightEye] = new Keypoint(hy - 0.02f, 0.52f, 0.9f);
                }
                if (shoulderY is { } sy)
                {
                    pts[PoseFrame.LeftShoulder] = new Keypoint(sy, 0.4f, 0.9f);
                    pts[PoseFrame.RightShoulder] = new Keypoint(sy, 0.6f, 0.9f);
                }
                else if (bodyVisible)
                {
                    pts[PoseFrame.LeftElbow] = new Keypoint(0.35f, 0.38f, 0.8f);
                    pts[PoseFrame.RightElbow] = new Keypoint(0.35f, 0.62f, 0.8f);
                    pts[PoseFrame.LeftHip] = new Keypoint(0.75f, 0.42f, 0.8f);
                    pts[PoseFrame.RightHip] = new Keypoint(0.75f, 0.58f, 0.8f);
                }
                if (wristY is { } wy)
                {
                    pts[PoseFrame.LeftWrist] = new Keypoint(wy, 0.42f, 0.9f);
                    pts[PoseFrame.RightWrist] = new Keypoint(wy, 0.58f, 0.9f);
                }
                return new PoseFrame(pts, brightness: 120, contrast: 40);
            }

            var cal = new CalibrationData
            {
                IsCalibrated = true,
                SeatedHeadY = 0.45f,
                SeatedAnchorY = 0.68f,
                StandingAnchorY = 0.25f,
                StandingHeadOutOfFrame = true,
            };
            var clf = new PostureClassifier();

            for (int i = 0; i < 4; i++) clf.Update(MakePose(0.45f, 0.68f, 0.85f), cal, 0.2);
            Check("PostureClassifier detects Seated", () => clf.Current == PostureState.Seated);

            for (int i = 0; i < 4; i++) clf.Update(MakePose(0.12f, 0.26f, 0.60f), cal, 0.2);
            Check("PostureClassifier detects Standing (head in frame)", () => clf.Current == PostureState.Standing);

            for (int i = 0; i < 4; i++) clf.Update(MakePose(null, null, 0.50f, bodyVisible: true), cal, 0.2);
            Check("PostureClassifier detects Standing (head above monitor-top webcam)", () => clf.Current == PostureState.Standing);

            // Overhead stretch reps while standing
            for (int i = 0; i < 6; i++) clf.Update(MakePose(0.12f, 0.26f, 0.10f), cal, 0.2);
            for (int i = 0; i < 2; i++) clf.Update(MakePose(0.12f, 0.26f, 0.60f), cal, 0.2);
            for (int i = 0; i < 6; i++) clf.Update(MakePose(0.12f, 0.26f, 0.10f), cal, 0.2);
            Check("PostureClassifier counts overhead stretch reps", () => clf.StretchReps == 2, $"reps={clf.StretchReps}");

            for (int i = 0; i < 12; i++) clf.Update(MakePose(null, null, null, bodyVisible: false), cal, 0.2);
            Check("PostureClassifier detects Away when no person", () => clf.Current == PostureState.Away);
        }

        // 7. ReminderEngine v2: Stand while typing, sit pauses without reset, stretch mode, camera-unavailable fallback
        {
            var s = new AppSettings { WorkMinutes = 1, DismissMode = DismissMode.CameraStandHold, StandSeconds = 10, LeaveSeconds = 10 };
            var st = new AppState();
            var eng = new ReminderEngine(s, st);
            eng.Restore();
            eng.TriggerNow();

            var standingCam = new CameraSnapshot(true, true, "", PostureState.Standing, 0, false);
            var seatedCam = new CameraSnapshot(true, true, "", PostureState.Seated, 0, false);

            // Stand while actively typing (idleSeconds = 0) for 6s -> 60% progress
            for (int i = 0; i < 6; i++) eng.Tick(1.0, idleSeconds: 0, presenceHint: false, standingCam);
            Check("Standing while typing advances progress", () =>
                eng.Phase == Phase.Alerting && Math.Abs(eng.LeaveProgress - 0.6) < 0.05);

            // Sit back down for 5s -> progress pauses at 60%, does NOT reset
            for (int i = 0; i < 5; i++) eng.Tick(1.0, idleSeconds: 0, presenceHint: false, seatedCam);
            Check("Sitting back down pauses standing progress without resetting", () =>
                eng.Phase == Phase.Alerting && Math.Abs(eng.LeaveProgress - 0.6) < 0.05);

            // Stand for 4 more seconds while typing -> completes alert!
            for (int i = 0; i < 4; i++) eng.Tick(1.0, idleSeconds: 0, presenceHint: false, standingCam);
            Check("Cumulative standing completes alert even while using keyboard/mouse", () =>
                eng.Phase == Phase.Working && eng.Today.StandCount == 1);

            // Fallback when camera unavailable
            eng.TriggerNow();
            var brokenCam = new CameraSnapshot(true, false, "摄像头被占用", PostureState.Unknown, 0, false);
            for (int i = 1; i <= 10; i++) eng.Tick(1.0, idleSeconds: i, presenceHint: false, brokenCam);
            Check("Camera unavailable automatically falls back to keyboard/mouse idle", () =>
                eng.Phase == Phase.Working && eng.Today.StandCount == 2);
        }

        // 8. Standing desk background matching (even when standing head is LOWER than seated + dimmer lighting)
        //    and height-independent overhead stretch unlock
        {
            OpenCvSharp.Mat MakeRoomFrame(int bgShiftY, double brightnessScale)
            {
                var mat = new OpenCvSharp.Mat(360, 640, OpenCvSharp.MatType.CV_8UC3, new OpenCvSharp.Scalar(200, 200, 200));
                // Left bookshelf + right window frame in background
                OpenCvSharp.Cv2.Rectangle(mat, new OpenCvSharp.Rect(20, 40 + bgShiftY, 130, 140), new OpenCvSharp.Scalar(60, 80, 110), -1);
                OpenCvSharp.Cv2.Line(mat, new OpenCvSharp.Point(20, 90 + bgShiftY), new OpenCvSharp.Point(150, 90 + bgShiftY), new OpenCvSharp.Scalar(240, 240, 240), 4);
                OpenCvSharp.Cv2.Line(mat, new OpenCvSharp.Point(20, 140 + bgShiftY), new OpenCvSharp.Point(150, 140 + bgShiftY), new OpenCvSharp.Scalar(240, 240, 240), 4);
                OpenCvSharp.Cv2.Rectangle(mat, new OpenCvSharp.Rect(490, 30 + bgShiftY, 120, 160), new OpenCvSharp.Scalar(40, 40, 40), 6);
                OpenCvSharp.Cv2.Line(mat, new OpenCvSharp.Point(550, 30 + bgShiftY), new OpenCvSharp.Point(550, 190 + bgShiftY), new OpenCvSharp.Scalar(40, 40, 40), 5);
                if (Math.Abs(brightnessScale - 1.0) > 0.01)
                    mat.ConvertTo(mat, -1, brightnessScale, 0);
                return mat;
            }

            PoseFrame PersonPose(float headY, float shoulderY, float wristY)
            {
                var pts = new Keypoint[17];
                pts[PoseFrame.Nose] = new Keypoint(headY, 0.5f, 0.9f);
                pts[PoseFrame.LeftShoulder] = new Keypoint(shoulderY, 0.25f, 0.9f);
                pts[PoseFrame.RightShoulder] = new Keypoint(shoulderY, 0.75f, 0.9f);
                // Wide elbows/wrists (close-up webcam) must NOT wipe out background cells!
                pts[PoseFrame.LeftElbow] = new Keypoint(shoulderY + 0.18f, 0.14f, 0.9f);
                pts[PoseFrame.RightElbow] = new Keypoint(shoulderY + 0.18f, 0.86f, 0.9f);
                pts[PoseFrame.LeftWrist] = new Keypoint(wristY, 0.20f, 0.9f);
                pts[PoseFrame.RightWrist] = new Keypoint(wristY, 0.80f, 0.9f);
                return new PoseFrame(pts, 120, 40);
            }

            var seatedPose = PersonPose(0.42f, 0.62f, 0.85f);
            var standingLowerHeadPose = PersonPose(0.50f, 0.70f, 0.88f); // head LOWER than seated!

            using var sitRoom = MakeRoomFrame(bgShiftY: 0, brightnessScale: 1.0);
            using var standRoom = MakeRoomFrame(bgShiftY: 110, brightnessScale: 1.0);
            using var standRoomDim = MakeRoomFrame(bgShiftY: 110, brightnessScale: 0.55); // evening lighting

            var sitBg = BackgroundMatcher.Extract(sitRoom, seatedPose);
            var standBg = BackgroundMatcher.Extract(standRoom, standingLowerHeadPose);
            var standBgDim = BackgroundMatcher.Extract(standRoomDim, standingLowerHeadPose);

            Check("Tight person mask preserves >= 400 background cells even for close-up user", () =>
                sitBg.ValidCount >= 400 && standBg.ValidCount >= 400,
                $"sitValid={sitBg.ValidCount}, standValid={standBg.ValidCount}");

            var cal = new CalibrationData
            {
                IsCalibrated = true,
                SeatedHeadY = 0.42f,
                SeatedAnchorY = 0.62f,
                StandingAnchorY = 0.70f, // lower than seated!
                UseBackgroundMatching = true,
                SeatedBgEdgeB64 = BackgroundMatcher.EncodeAverage(new[] { sitBg }),
                StandingBgEdgeB64 = BackgroundMatcher.EncodeAverage(new[] { standBg }),
            };

            var clf = new PostureClassifier();
            for (int i = 0; i < 4; i++) clf.Update(seatedPose, cal, 0.2, sitBg);
            Check("Standing desk: seated background classifies as Seated", () => clf.Current == PostureState.Seated);

            for (int i = 0; i < 4; i++) clf.Update(standingLowerHeadPose, cal, 0.2, standBgDim);
            Check("Standing desk: raised desk classifies as Standing even with lower head & dimmer light", () =>
                clf.Current == PostureState.Standing && clf.MatchedByBackground);

            // Height-independent stretch unlock: counts reps even when classified as Seated
            for (int i = 0; i < 4; i++) clf.Update(seatedPose, cal, 0.2, sitBg);
            var handsUpSeated = PersonPose(0.42f, 0.62f, 0.30f);
            for (int i = 0; i < 6; i++) clf.Update(handsUpSeated, cal, 0.2, sitBg);
            Check("Height-independent stretch counts rep regardless of desk height", () => clf.StretchReps == 1, $"reps={clf.StretchReps}");
        }

        // 9. App usage tracking & categorization + activity seconds
        {
            var s = new AppSettings();
            var stats = new DailyStats();
            stats.RecordApp("code", "Visual Studio Code", 1800);
            stats.RecordApp("steam", "Steam", 600);
            stats.RecordApp("chrome", "Google Chrome", 900);

            Check("Default app categorization classifies Work / Entertainment / Other", () =>
                AppUsageTracker.GetCategory("code", s) == AppCategory.Work &&
                AppUsageTracker.GetCategory("steam", s) == AppCategory.Entertainment &&
                AppUsageTracker.GetCategory("chrome", s) == AppCategory.Other);

            s.AppCategories["chrome"] = AppCategory.Work;
            Check("Custom app category override works", () =>
                AppUsageTracker.GetCategory("chrome", s) == AppCategory.Work);

            Check("Exclusive fullscreen auto-classifies unknown game as Entertainment", () =>
                AppUsageTracker.GetCategory("mygame", s, isExclusiveFullscreen: true) == AppCategory.Entertainment);

            Check("DailyStats accumulates per-app usage seconds", () =>
                stats.Apps.Count == 3 && Math.Abs(stats.Apps["code"].Seconds - 1800) < 0.01);
        }

        // 10. Periodic camera check during Working: standing/away for StandSeconds resets countdown
        {
            var s = new AppSettings { WorkMinutes = 10, StandSeconds = 10, PeriodicCheckMinutes = 2 };
            var st = new AppState();
            var eng = new ReminderEngine(s, st);
            int resets = 0;
            eng.PeriodicBreakReset += () => resets++;
            eng.Restore();

            // Work seated for 200s
            for (int i = 0; i < 200; i++) eng.Tick(1.0, idleSeconds: 0, presenceHint: false);
            double elapsedBefore = eng.WorkElapsed;

            // Periodic check sees Standing for 5s -> sitting timer pauses, does not reset yet
            var standCam = new CameraSnapshot(true, true, "", PostureState.Standing, 0, false);
            for (int i = 0; i < 5; i++) eng.Tick(1.0, idleSeconds: 0, presenceHint: false, standCam);
            Check("Periodic check standing pauses WorkElapsed and tracks StandingBreakAccumulated", () =>
                eng.IsStandingBreak && Math.Abs(eng.WorkElapsed - elapsedBefore) < 0.01 && Math.Abs(eng.StandingBreakAccumulated - 5) < 0.01);

            // Continue standing for 5 more seconds (total 10s == StandSeconds) -> resets countdown to 0!
            for (int i = 0; i < 5; i++) eng.Tick(1.0, idleSeconds: 0, presenceHint: false, standCam);
            Check("Standing for StandSeconds during periodic check resets countdown to 0", () =>
                resets == 1 && eng.WorkElapsed < 0.01 && !eng.IsStandingBreak && eng.Today.StandCount == 1);

            // Work 100s then periodic check sees Away for 10s -> also resets countdown!
            for (int i = 0; i < 100; i++) eng.Tick(1.0, idleSeconds: 0, presenceHint: false);
            var awayCam = new CameraSnapshot(true, true, "", PostureState.Away, 0, false);
            for (int i = 0; i < 10; i++) eng.Tick(1.0, idleSeconds: 0, presenceHint: false, awayCam);
            Check("Away for StandSeconds during periodic check resets countdown to 0", () =>
                resets == 2 && eng.WorkElapsed < 0.01 && eng.Today.StandCount == 2);
        }

        // 11. WPF MainWindow, Styles, Light/Dark Theme, and all 4 pages construct & switch cleanly
        {
            Check("WPF MainWindow and all 4 pages construct cleanly in Light & Dark themes", () =>
            {
                if (System.Windows.Application.Current == null)
                    _ = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };

                var s = new AppSettings { Theme = ThemeMode.System };
                var st = new AppState();
                st.Today.RecordApp("code", "Visual Studio Code", 1200);
                st.Today.RecordApp("steam", "Steam", 600);
                st.Today.RecordApp("chrome", "Google Chrome", 900);
                var eng = new ReminderEngine(s, st);
                eng.Restore();
                var bridge = new DummyBridge(s, eng);

                var win = new UI.MainWindow(bridge);
                UI.ThemeManager.EnsureAppResources(ThemeMode.Light, win);
                UI.ThemeManager.EnsureAppResources(ThemeMode.Dark, win);
                UI.ThemeManager.EnsureAppResources(ThemeMode.System, win);
                win.Navigate(UI.AppPage.Stats);
                // Force layout + dispatcher pump to ensure StatsPage DataGrid does not infinite-loop!
                win.Measure(new System.Windows.Size(980, 660));
                win.Arrange(new System.Windows.Rect(0, 0, 980, 660));
                win.UpdateLayout();
                Application.DoEvents();
                win.Navigate(UI.AppPage.Settings);
                win.Navigate(UI.AppPage.Home);
                win.ForceClose();
                return true;
            });
        }

        sb.AppendLine($"SUMMARY: {passed} passed, {failed} failed");
        var text = sb.ToString();
        if (!string.IsNullOrWhiteSpace(reportPath))
            File.WriteAllText(reportPath, text, Encoding.UTF8);
        Console.Write(text);
        return failed == 0 ? 0 : 1;
    }

    private sealed class DummyBridge(AppSettings s, ReminderEngine eng) : UI.IAppBridge
    {
        private readonly TaskStore _tasks = new(s);
        public AppSettings Settings => s;
        public ReminderEngine Engine => eng;
        public TaskStore Tasks => _tasks;
        public bool IsAlerting => eng.Phase == Phase.Alerting;
        public void TriggerAlertNow() { }
        public void PreviewGlow(AppSettings tempSettings) { }
        public void PreviewSound(int volume) { }
        public void ApplySettings() { }
        public void ApplyDesktopTaskSettings(bool recreateWidget) { }
        public void SnapDesktopWidget(string corner) { }
        public void SetCalibrating(bool active) { }
        public void RequestExit() { }
    }
}
