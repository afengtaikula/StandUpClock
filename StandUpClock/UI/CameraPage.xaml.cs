using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WpfBrush = System.Windows.Media.Brush;

namespace StandUpClock.UI;

internal partial class CameraPage : System.Windows.Controls.UserControl
{
    private enum SampleMode { None, Sit, Stand }

    private static readonly (int A, int B)[] Bones =
    {
        (PoseFrame.LeftShoulder, PoseFrame.RightShoulder),
        (PoseFrame.LeftShoulder, PoseFrame.LeftElbow), (PoseFrame.LeftElbow, PoseFrame.LeftWrist),
        (PoseFrame.RightShoulder, PoseFrame.RightElbow), (PoseFrame.RightElbow, PoseFrame.RightWrist),
        (PoseFrame.LeftShoulder, PoseFrame.LeftHip), (PoseFrame.RightShoulder, PoseFrame.RightHip),
        (PoseFrame.LeftHip, PoseFrame.RightHip),
    };

    private readonly IAppBridge _bridge;
    private readonly CameraMonitor _camera = new();
    private readonly List<PoseFrame> _samples = new();
    private readonly List<BackgroundMatcher.BgSample> _bgSamples = new();

    private CalibrationData _working = new();
    private SampleMode _mode = SampleMode.None;
    private int _camIndex;
    private bool _active;
    private bool _suppressCamEvent;

    public CameraPage(IAppBridge bridge)
    {
        _bridge = bridge;
        InitializeComponent();
        LoadFromSettings();
    }

    private void LoadFromSettings()
    {
        var s = _bridge.Settings;
        _camIndex = Math.Clamp(s.CameraIndex, 0, 3);
        _working = s.Clone().Calibration;
        _suppressCamEvent = true;
        CmbCam.SelectedIndex = _camIndex;
        _suppressCamEvent = false;
        UpdateStepLabels();
    }

    public void Activate()
    {
        if (_active) return;
        LoadFromSettings();
        if (_bridge.IsAlerting)
        {
            TxtCamPlaceholder.Text = "提醒进行中，请先完成起身活动后再进入校准";
            TxtCamPlaceholder.Visibility = Visibility.Visible;
            SetControlsEnabled(false);
            return;
        }
        _active = true;
        _bridge.SetCalibrating(true);
        SetControlsEnabled(true);
        StartCamera();
    }

    public void Deactivate()
    {
        if (!_active) return;
        _active = false;
        _mode = SampleMode.None;
        _camera.Stop();
        ImgPreview.Source = null;
        TxtCamPlaceholder.Text = "摄像头已关闭";
        TxtCamPlaceholder.Visibility = Visibility.Visible;
        _bridge.SetCalibrating(false);
    }

    public void RefreshLock()
    {
        bool locked = _bridge.IsAlerting;
        if (locked && _active) Deactivate();
        SetControlsEnabled(!locked);
    }

    private void SetControlsEnabled(bool enabled)
    {
        CmbCam.IsEnabled = enabled;
        BtnStep1.IsEnabled = enabled && _mode == SampleMode.None;
        BtnStep2.IsEnabled = enabled && _mode == SampleMode.None;
        BtnSaveCal.IsEnabled = enabled && _working.IsCalibrated && _mode == SampleMode.None;
    }

    private void StartCamera()
    {
        TxtCamPlaceholder.Text = "正在打开摄像头…";
        TxtCamPlaceholder.Visibility = Visibility.Visible;
        _camera.Start(_camIndex, _working, OnFrame);
    }

    private void OnCamChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressCamEvent || !_active) return;
        _camIndex = Math.Clamp(CmbCam.SelectedIndex, 0, 3);
        StartCamera();
    }

    private void OnSampleSit(object sender, RoutedEventArgs e)
    {
        _samples.Clear();
        _bgSamples.Clear();
        ProgSample.Value = 0;
        _mode = SampleMode.Sit;
        TxtStep1State.Text = "采集中…";
        TxtResult.Visibility = Visibility.Collapsed;
        SetControlsEnabled(true);
    }

    private void OnSampleStand(object sender, RoutedEventArgs e)
    {
        _samples.Clear();
        _bgSamples.Clear();
        ProgSample.Value = 0;
        _mode = SampleMode.Stand;
        TxtStep2State.Text = "采集中…";
        TxtResult.Visibility = Visibility.Collapsed;
        SetControlsEnabled(true);
    }

    private void OnSaveCalibration(object sender, RoutedEventArgs e)
    {
        if (_bridge.IsAlerting || !_working.IsCalibrated) return;
        var s = _bridge.Settings;
        s.CameraIndex = _camIndex;
        s.Calibration = new CalibrationData
        {
            IsCalibrated = _working.IsCalibrated,
            SeatedAnchorY = _working.SeatedAnchorY,
            SeatedHeadY = _working.SeatedHeadY,
            StandingAnchorY = _working.StandingAnchorY,
            StandingHeadOutOfFrame = _working.StandingHeadOutOfFrame,
            UseBackgroundMatching = _working.UseBackgroundMatching,
            SeatedBgEdgeB64 = _working.SeatedBgEdgeB64,
            StandingBgEdgeB64 = _working.StandingBgEdgeB64,
        };
        _bridge.ApplySettings();
        TxtResult.Foreground = (WpfBrush)FindResource("Success");
        TxtResult.Text = "校准已保存并生效！";
        TxtResult.Visibility = Visibility.Visible;
    }

    private void OnFrame(Bitmap rawBmp, PoseFrame pose, PostureState posture, BackgroundMatcher.BgSample bg)
    {
        DrawSkeleton(rawBmp, pose, posture);
        var bs = BitmapToImageSource(rawBmp);
        rawBmp.Dispose();

        Dispatcher.BeginInvoke(() =>
        {
            if (!_active) return;
            ImgPreview.Source = bs;
            TxtCamPlaceholder.Visibility = Visibility.Collapsed;
            HandleUiFrame(pose, posture, bg);
        });
    }

    private void HandleUiFrame(PoseFrame pose, PostureState posture, BackgroundMatcher.BgSample bg)
    {
        var snap = _camera.Snapshot;
        if (!snap.IsAvailable)
        {
            TxtLivePosture.Text = $"摄像头不可用：{snap.UnavailableReason}";
            TxtLivePosture.Foreground = (WpfBrush)FindResource("Danger");
            return;
        }

        string pText = posture switch
        {
            PostureState.Standing => "站立中 ✓",
            PostureState.Seated => "坐着",
            PostureState.Away => "已离开画面",
            _ => "识别中…",
        };
        TxtLivePosture.Text = $"实时识别：{pText}" + (pose.HandsRaised ? " · 举手中！" : "");
        TxtLivePosture.Foreground = (WpfBrush)FindResource(posture == PostureState.Standing ? "Success" : "TextPrimary");
        TxtStretchTest.Text = $"举手伸展测试：{snap.StretchReps} 次";

        if (_working.IsCalibrated && _working.UseBackgroundMatching && snap.BgCells > 0)
        {
            BgMatchBox.Visibility = Visibility.Visible;
            TxtBgScores.Text = $"站 {snap.BgSimStand:F2} / 坐 {snap.BgSimSit:F2}";
            double sVal = Math.Max(0.05, snap.BgSimStand);
            double cVal = Math.Max(0.05, snap.BgSimSit);
            ColBgStand.Width = new GridLength(sVal, GridUnitType.Star);
            ColBgSit.Width = new GridLength(cVal, GridUnitType.Star);
        }
        else
        {
            BgMatchBox.Visibility = Visibility.Collapsed;
        }

        if (_mode == SampleMode.Sit)
        {
            if (pose.HasPerson && pose.AnchorY != null)
            {
                _samples.Add(pose);
                _bgSamples.Add(bg);
                ProgSample.Value = Math.Min(ProgSample.Maximum, _samples.Count);
            }
            if (_samples.Count >= ProgSample.Maximum)
            {
                _working.SeatedAnchorY = Median(_samples.Select(p => p.AnchorY!.Value));
                var heads = _samples.Where(p => p.HeadY != null).Select(p => p.HeadY!.Value).ToList();
                _working.SeatedHeadY = heads.Count > 0 ? Median(heads) : Math.Max(0.1f, _working.SeatedAnchorY - 0.18f);
                _working.SeatedBgEdgeB64 = BackgroundMatcher.EncodeAverage(_bgSamples);

                _mode = SampleMode.None;
                TxtStep1State.Text = "已采集 ✓";
                TxtStep1State.Foreground = (WpfBrush)FindResource("Success");
                TxtResult.Foreground = (WpfBrush)FindResource("Accent");
                TxtResult.Text = "坐姿已记录！现在请升起升降桌并站好，点击“采集站姿”。";
                TxtResult.Visibility = Visibility.Visible;
                SetControlsEnabled(true);
            }
        }
        else if (_mode == SampleMode.Stand)
        {
            if (pose.HasPerson || pose.BodyVisible)
            {
                _samples.Add(pose);
                _bgSamples.Add(bg);
                ProgSample.Value = Math.Min(ProgSample.Maximum, _samples.Count);
            }
            if (_samples.Count >= ProgSample.Maximum)
            {
                int headOut = _samples.Count(p => (p.HeadY == null || p.HeadY < 0.08f) && p.BodyVisible);
                _working.StandingHeadOutOfFrame = headOut >= _samples.Count / 2;
                var anchors = _samples.Where(p => p.AnchorY != null).Select(p => p.AnchorY!.Value).ToList();
                _working.StandingAnchorY = anchors.Count > 0 ? Median(anchors) : 0.05f;
                _working.StandingBgEdgeB64 = BackgroundMatcher.EncodeAverage(_bgSamples);

                var sitBytes = BackgroundMatcher.Decode(_working.SeatedBgEdgeB64);
                var standBytes = BackgroundMatcher.Decode(_working.StandingBgEdgeB64);
                double bgSim = (sitBytes != null && standBytes != null)
                    ? BackgroundMatcher.Similarity(sitBytes, standBytes, out _)
                    : 1.0;
                _working.UseBackgroundMatching = bgSim < 0.90;
                _working.IsCalibrated = true;

                _mode = SampleMode.None;
                UpdateStepLabels();
                TxtResult.Foreground = (WpfBrush)FindResource("Success");
                TxtResult.Text = _working.UseBackgroundMatching
                    ? $"校准完成！已启用【升降桌背景 + 人体高度】双识别（背景差异度 {(1 - bgSim) * 100:F0}%）。现在可升降桌子测试，确认后点击保存。"
                    : "校准完成（人体高度模式）！现在可坐下/站起测试上方实时识别，确认后点击保存。";
                TxtResult.Visibility = Visibility.Visible;
                SetControlsEnabled(true);
                StartCamera(); // reload classifier with new baseline
            }
        }
    }

    private void UpdateStepLabels()
    {
        if (_working.IsCalibrated)
        {
            TxtStep1State.Text = "已校准 ✓";
            TxtStep2State.Text = "已校准 ✓";
            TxtStep1State.Foreground = (WpfBrush)FindResource("Success");
            TxtStep2State.Foreground = (WpfBrush)FindResource("Success");
        }
    }

    private void DrawSkeleton(Bitmap bmp, PoseFrame pose, PostureState posture)
    {
        bmp.RotateFlip(RotateFlipType.RotateNoneFlipX);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int w = bmp.Width, h = bmp.Height;

        if (_working.IsCalibrated && !_working.UseBackgroundMatching)
        {
            float delta = _working.SeatedAnchorY - _working.StandingAnchorY;
            float thresh = _working.SeatedAnchorY - Math.Max(0.08f, delta * 0.52f);
            float ty = Math.Clamp(thresh, 0.02f, 0.98f) * h;
            using var dash = new System.Drawing.Pen(System.Drawing.Color.FromArgb(180, 255, 220, 40), 2f) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash };
            g.DrawLine(dash, 0, ty, w, ty);
        }

        var col = posture == PostureState.Standing ? System.Drawing.Color.LimeGreen : System.Drawing.Color.DeepSkyBlue;
        using var pen = new System.Drawing.Pen(System.Drawing.Color.FromArgb(210, col), 3f);
        foreach (var (a, b) in Bones)
        {
            var pa = pose.Points[a];
            var pb = pose.Points[b];
            if (pa.Score >= 0.28f && pb.Score >= 0.28f)
                g.DrawLine(pen, (1 - pa.X) * w, pa.Y * h, (1 - pb.X) * w, pb.Y * h);
        }
        using var dot = new SolidBrush(System.Drawing.Color.White);
        for (int i = 0; i <= PoseFrame.RightHip; i++)
        {
            var p = pose.Points[i];
            if (p.Score < 0.28f) continue;
            g.FillEllipse(dot, (1 - p.X) * w - 4, p.Y * h - 4, 8, 8);
        }
    }

    private static BitmapSource BitmapToImageSource(Bitmap bmp)
    {
        var data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
        try
        {
            var bs = BitmapSource.Create(bmp.Width, bmp.Height, 96, 96, PixelFormats.Bgr24, null, data.Scan0, data.Stride * bmp.Height, data.Stride);
            bs.Freeze();
            return bs;
        }
        finally { bmp.UnlockBits(data); }
    }

    private static float Median(IEnumerable<float> vals)
    {
        var arr = vals.OrderBy(v => v).ToArray();
        return arr.Length == 0 ? 0.5f : arr[arr.Length / 2];
    }

    public void DisposeCamera() => _camera.Dispose();
}
