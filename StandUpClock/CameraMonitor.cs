using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using OpenCvSharp;

namespace StandUpClock;

internal readonly record struct CameraSnapshot(
    bool IsRunning,
    bool IsAvailable,
    string UnavailableReason,
    PostureState Posture,
    int StretchReps,
    bool IsHoldingStretch,
    double BgSimSit = 0,
    double BgSimStand = 0,
    int BgCells = 0);

/// <summary>
/// Captures webcam frames at ~5 FPS on a background thread and runs local MoveNet pose estimation.
/// The camera is ONLY opened while alerting (or during calibration) and is immediately released on Stop().
/// Frames stay strictly in memory — never saved to disk or sent over the network.
/// </summary>
internal sealed class CameraMonitor : IDisposable
{
    private readonly object _gate = new();
    private CancellationTokenSource? _cts;
    private Task? _worker;
    private PoseEstimator? _estimator;

    private CameraSnapshot _snapshot = new(false, false, "", PostureState.Unknown, 0, false);

    public CameraSnapshot Snapshot
    {
        get { lock (_gate) return _snapshot; }
    }

    public void Start(int cameraIndex, CalibrationData calibration,
        Action<Bitmap, PoseFrame, PostureState, BackgroundMatcher.BgSample>? previewCallback = null)
    {
        Stop();
        var cts = new CancellationTokenSource();
        _cts = cts;
        lock (_gate)
            _snapshot = new CameraSnapshot(true, false, "正在打开摄像头…", PostureState.Unknown, 0, false);

        _worker = Task.Run(() => WorkerLoop(cameraIndex, calibration, previewCallback, cts.Token), cts.Token);
    }

    public void Stop()
    {
        var cts = _cts;
        var worker = _worker;
        _cts = null;
        _worker = null;
        if (cts != null)
        {
            try { cts.Cancel(); } catch { }
            try { worker?.Wait(1500); } catch { }
            cts.Dispose();
        }
        lock (_gate)
            _snapshot = new CameraSnapshot(false, false, "", PostureState.Unknown, 0, false);
    }

    private void WorkerLoop(int cameraIndex, CalibrationData calibration,
        Action<Bitmap, PoseFrame, PostureState, BackgroundMatcher.BgSample>? previewCallback, CancellationToken ct)
    {
        var classifier = new PostureClassifier();
        PoseEstimator? estimator;
        try
        {
            estimator = _estimator ??= new PoseEstimator();
        }
        catch (Exception ex)
        {
            Log.Error("load movenet", ex);
            SetSnapshot(new CameraSnapshot(true, false, "姿态模型加载失败", PostureState.Unknown, 0, false));
            return;
        }

        VideoCapture? cap = null;
        try
        {
            int failStreak = 0;
            double darkSeconds = 0;
            var sw = Stopwatch.StartNew();
            double lastFrameTime = 0;
            DateTime nextRetry = DateTime.MinValue;

            while (!ct.IsCancellationRequested)
            {
                if (cap == null || !cap.IsOpened())
                {
                    if (DateTime.UtcNow < nextRetry)
                    {
                        Thread.Sleep(250);
                        continue;
                    }
                    cap?.Dispose();
                    cap = TryOpenCamera(cameraIndex);
                    if (cap == null)
                    {
                        SetSnapshot(new CameraSnapshot(true, false, "摄像头被占用或未连接", PostureState.Unknown, classifier.StretchReps, false));
                        nextRetry = DateTime.UtcNow.AddSeconds(8);
                        continue;
                    }
                    failStreak = 0;
                    darkSeconds = 0;
                    lastFrameTime = sw.Elapsed.TotalSeconds;
                    Log.Info($"camera #{cameraIndex} opened");
                }

                using var frame = new Mat();
                if (!cap.Read(frame) || frame.Empty())
                {
                    failStreak++;
                    if (failStreak >= 10)
                    {
                        Log.Info("camera stopped delivering frames; falling back");
                        cap.Dispose();
                        cap = null;
                        SetSnapshot(new CameraSnapshot(true, false, "摄像头信号中断", PostureState.Unknown, classifier.StretchReps, false));
                        nextRetry = DateTime.UtcNow.AddSeconds(8);
                    }
                    else
                    {
                        Thread.Sleep(150);
                    }
                    continue;
                }
                failStreak = 0;

                double now = sw.Elapsed.TotalSeconds;
                double dt = Math.Clamp(now - lastFrameTime, 0.05, 1.0);
                lastFrameTime = now;

                PoseFrame pose;
                try
                {
                    pose = estimator.Estimate(frame);
                }
                catch (Exception ex)
                {
                    Log.Error("pose estimate", ex);
                    Thread.Sleep(200);
                    continue;
                }

                BackgroundMatcher.BgSample? bg = (calibration.UseBackgroundMatching || previewCallback != null)
                    ? BackgroundMatcher.Extract(frame, pose)
                    : null;

                if (pose.IsCoveredOrDark)
                {
                    darkSeconds += dt;
                    if (darkSeconds >= 2.0)
                    {
                        SetSnapshot(new CameraSnapshot(true, false, "摄像头画面过暗或被遮挡", PostureState.Unknown, classifier.StretchReps, false));
                        if (bg is { } b) EmitPreview(frame, pose, PostureState.Unknown, b, previewCallback);
                        Thread.Sleep(200);
                        continue;
                    }
                }
                else
                {
                    darkSeconds = 0;
                }

                var posture = classifier.Update(pose, calibration, dt, bg);
                SetSnapshot(new CameraSnapshot(true, true, "", posture, classifier.StretchReps, classifier.IsHoldingStretch,
                    classifier.LastSimSit, classifier.LastSimStand, classifier.LastBgCells));
                if (bg is { } b2) EmitPreview(frame, pose, posture, b2, previewCallback);

                // ~5 FPS keeps CPU usage minimal (~2-4%).
                int sleepMs = Math.Max(40, 200 - (int)((sw.Elapsed.TotalSeconds - now) * 1000));
                if (ct.WaitHandle.WaitOne(sleepMs)) break;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Error("camera worker", ex);
            SetSnapshot(new CameraSnapshot(true, false, "摄像头异常", PostureState.Unknown, 0, false));
        }
        finally
        {
            cap?.Dispose();
            Log.Info("camera released");
        }
    }

    private static VideoCapture? TryOpenCamera(int index)
    {
        foreach (var api in new[] { VideoCaptureAPIs.DSHOW, VideoCaptureAPIs.MSMF })
        {
            VideoCapture? cap = null;
            try
            {
                cap = new VideoCapture(index, api);
                if (cap.IsOpened())
                {
                    cap.Set(VideoCaptureProperties.FrameWidth, 640);
                    cap.Set(VideoCaptureProperties.FrameHeight, 480);
                    return cap;
                }
                cap.Dispose();
            }
            catch
            {
                cap?.Dispose();
            }
        }
        return null;
    }

    private void SetSnapshot(CameraSnapshot snap)
    {
        lock (_gate) _snapshot = snap;
    }

    private static void EmitPreview(Mat bgrFrame, PoseFrame pose, PostureState posture,
        BackgroundMatcher.BgSample bg, Action<Bitmap, PoseFrame, PostureState, BackgroundMatcher.BgSample>? callback)
    {
        if (callback == null) return;
        try
        {
            var bmp = MatToBitmap(bgrFrame);
            callback(bmp, pose, posture, bg);
        }
        catch { /* preview errors must never kill the worker */ }
    }

    private static unsafe Bitmap MatToBitmap(Mat bgr)
    {
        using var cont = bgr.IsContinuous() ? bgr.Clone() : bgr.Clone();
        int w = cont.Width, h = cont.Height;
        var bmp = new Bitmap(w, h, PixelFormat.Format24bppRgb);
        var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
        try
        {
            int srcStride = (int)cont.Step();
            int dstStride = data.Stride;
            int rowBytes = Math.Min(srcStride, dstStride);
            byte* src = (byte*)cont.Data;
            byte* dst = (byte*)data.Scan0;
            for (int y = 0; y < h; y++)
                Buffer.MemoryCopy(src + (long)y * srcStride, dst + (long)y * dstStride, dstStride, rowBytes);
        }
        finally
        {
            bmp.UnlockBits(data);
        }
        return bmp;
    }

    public void Dispose()
    {
        Stop();
        _estimator?.Dispose();
        _estimator = null;
    }
}
