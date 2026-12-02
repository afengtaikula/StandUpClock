using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using OpenCvSharp;

namespace StandUpClock;

/// <summary>One keypoint from MoveNet (normalized 0..1 in the original camera frame).</summary>
internal readonly record struct Keypoint(float Y, float X, float Score);

/// <summary>17 COCO keypoints predicted for a single camera frame.</summary>
internal sealed class PoseFrame
{
    public const int Nose = 0, LeftEye = 1, RightEye = 2, LeftEar = 3, RightEar = 4;
    public const int LeftShoulder = 5, RightShoulder = 6;
    public const int LeftElbow = 7, RightElbow = 8;
    public const int LeftWrist = 9, RightWrist = 10;
    public const int LeftHip = 11, RightHip = 12;

    public Keypoint[] Points { get; }
    public double Brightness { get; }
    public double Contrast { get; }

    public PoseFrame(Keypoint[] points, double brightness, double contrast)
    {
        Points = points;
        Brightness = brightness;
        Contrast = contrast;
    }

    public bool IsCoveredOrDark => Brightness < 5.0 && Contrast < 3.5;

    public float? AvgY(float minScore, params int[] indices)
    {
        float sum = 0;
        int n = 0;
        foreach (int idx in indices)
        {
            if (Points[idx].Score >= minScore)
            {
                sum += Points[idx].Y;
                n++;
            }
        }
        return n > 0 ? sum / n : null;
    }

    public float? HeadY => AvgY(0.28f, Nose, LeftEye, RightEye, LeftEar, RightEar);
    public float? ShoulderY => AvgY(0.28f, LeftShoulder, RightShoulder);
    public float? TorsoOrLowerY => AvgY(0.25f, LeftShoulder, RightShoulder, LeftElbow, RightElbow, LeftHip, RightHip);

    /// <summary>Primary vertical anchor for sitting vs standing (prefers shoulders, falls back to head).</summary>
    public float? AnchorY => ShoulderY ?? HeadY;

    public bool BodyVisible =>
        Points[LeftShoulder].Score >= 0.25f || Points[RightShoulder].Score >= 0.25f ||
        Points[LeftElbow].Score >= 0.25f || Points[RightElbow].Score >= 0.25f ||
        Points[LeftWrist].Score >= 0.25f || Points[RightWrist].Score >= 0.25f ||
        Points[LeftHip].Score >= 0.25f || Points[RightHip].Score >= 0.25f;

    public bool HasPerson
    {
        get
        {
            int good = 0;
            for (int i = 0; i <= RightHip; i++)
                if (Points[i].Score >= 0.28f) good++;
            return good >= 2;
        }
    }

    /// <summary>True when both hands are raised overhead (for stretch detection).</summary>
    public bool HandsRaised
    {
        get
        {
            var lw = Points[LeftWrist];
            var rw = Points[RightWrist];
            if (lw.Score < 0.25f || rw.Score < 0.25f) return false;

            float? sy = ShoulderY;
            if (sy is { } s)
                return lw.Y < s - 0.05f && rw.Y < s - 0.05f;

            // If shoulders rose out of frame (standing close to monitor-top webcam),
            // check that both wrists are near the top of the frame.
            return lw.Y < 0.28f && rw.Y < 0.28f;
        }
    }
}

/// <summary>Runs local MoveNet SinglePose Lightning ONNX inference on CPU.</summary>
internal sealed class PoseEstimator : IDisposable
{
    private const int InputSize = 192;
    private readonly InferenceSession _session;
    private readonly string _inputName;
    private readonly bool _isInt32;
    private readonly bool _isNchw;
    private bool _disposed;

    public string InputSummary { get; }

    public static string DefaultModelPath =>
        Path.Combine(AppContext.BaseDirectory, "models", "movenet_lightning.onnx");

    public PoseEstimator(string? modelPath = null)
    {
        var path = modelPath ?? DefaultModelPath;
        if (!File.Exists(path))
            throw new FileNotFoundException("找不到姿态识别模型文件", path);

        using var opts = new SessionOptions
        {
            IntraOpNumThreads = 2,
            InterOpNumThreads = 1,
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
        };
        _session = new InferenceSession(path, opts);

        var meta = _session.InputMetadata.First();
        _inputName = meta.Key;
        _isInt32 = meta.Value.ElementType == typeof(int);
        var dims = meta.Value.Dimensions;
        // NHWC: [1, 192, 192, 3], NCHW: [1, 3, 192, 192]
        _isNchw = dims.Length == 4 && dims[1] == 3;
        InputSummary = $"{_inputName} ({meta.Value.ElementType.Name} [{string.Join(",", dims)}])";
    }

    public PoseFrame Estimate(Mat bgrFrame)
    {
        // Measure brightness / contrast on a small grayscale copy to detect covered lens.
        double brightness, contrast;
        using (var gray = new Mat())
        {
            Cv2.CvtColor(bgrFrame, gray, ColorConversionCodes.BGR2GRAY);
            Cv2.MeanStdDev(gray, out var mean, out var std);
            brightness = mean.Val0;
            contrast = std.Val0;
        }

        // Letterbox into 192x192 square so aspect ratio is preserved.
        int srcW = bgrFrame.Width, srcH = bgrFrame.Height;
        double scale = Math.Min((double)InputSize / srcW, (double)InputSize / srcH);
        int newW = Math.Clamp((int)Math.Round(srcW * scale), 1, InputSize);
        int newH = Math.Clamp((int)Math.Round(srcH * scale), 1, InputSize);
        int padX = (InputSize - newW) / 2;
        int padY = (InputSize - newH) / 2;

        using var rgb = new Mat();
        using var resized = new Mat();
        using var square = new Mat(InputSize, InputSize, MatType.CV_8UC3, Scalar.Black);
        Cv2.CvtColor(bgrFrame, rgb, ColorConversionCodes.BGR2RGB);
        Cv2.Resize(rgb, resized, new OpenCvSharp.Size(newW, newH), interpolation: InterpolationFlags.Linear);
        using (var roi = new Mat(square, new Rect(padX, padY, newW, newH)))
            resized.CopyTo(roi);

        NamedOnnxValue input = BuildInput(square);
        using var results = _session.Run(new[] { input });
        var raw = results.First().AsEnumerable<float>().ToArray();

        // Output is [1, 1, 17, 3] => 51 floats: (y, x, score) in letterboxed [0..1].
        var pts = new Keypoint[17];
        for (int i = 0; i < 17; i++)
        {
            float ly = raw[i * 3];
            float lx = raw[i * 3 + 1];
            float sc = raw[i * 3 + 2];
            // Un-letterbox back to original frame normalized [0..1].
            float y = (ly * InputSize - padY) / newH;
            float x = (lx * InputSize - padX) / newW;
            pts[i] = new Keypoint(Math.Clamp(y, 0f, 1f), Math.Clamp(x, 0f, 1f), sc);
        }

        return new PoseFrame(pts, brightness, contrast);
    }

    private unsafe NamedOnnxValue BuildInput(Mat rgbSquare)
    {
        int step = (int)rgbSquare.Step();
        byte* data = (byte*)rgbSquare.Data;
        if (_isInt32)
        {
            var dims = _isNchw ? new[] { 1, 3, InputSize, InputSize } : new[] { 1, InputSize, InputSize, 3 };
            var t = new DenseTensor<int>(dims);
            for (int y = 0; y < InputSize; y++)
            {
                byte* row = data + y * step;
                for (int x = 0; x < InputSize; x++)
                {
                    int o = x * 3;
                    if (_isNchw) { t[0, 0, y, x] = row[o]; t[0, 1, y, x] = row[o + 1]; t[0, 2, y, x] = row[o + 2]; }
                    else { t[0, y, x, 0] = row[o]; t[0, y, x, 1] = row[o + 1]; t[0, y, x, 2] = row[o + 2]; }
                }
            }
            return NamedOnnxValue.CreateFromTensor(_inputName, t);
        }
        else
        {
            var dims = _isNchw ? new[] { 1, 3, InputSize, InputSize } : new[] { 1, InputSize, InputSize, 3 };
            var t = new DenseTensor<float>(dims);
            for (int y = 0; y < InputSize; y++)
            {
                byte* row = data + y * step;
                for (int x = 0; x < InputSize; x++)
                {
                    int o = x * 3;
                    if (_isNchw) { t[0, 0, y, x] = row[o]; t[0, 1, y, x] = row[o + 1]; t[0, 2, y, x] = row[o + 2]; }
                    else { t[0, y, x, 0] = row[o]; t[0, y, x, 1] = row[o + 1]; t[0, y, x, 2] = row[o + 2]; }
                }
            }
            return NamedOnnxValue.CreateFromTensor(_inputName, t);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _session.Dispose();
    }
}
