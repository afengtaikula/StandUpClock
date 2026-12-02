using OpenCvSharp;

namespace StandUpClock;

/// <summary>
/// Lighting-invariant background signature (64x36 zero-mean grayscale + Sobel edges)
/// used to detect when a standing desk rises with the monitor-top webcam.
/// Uses a tight head+torso mask so the left/right/top room background is always preserved.
/// Only stores coarse 64x36 grids — never a recognizable photo.
/// </summary>
internal static class BackgroundMatcher
{
    public const int GridW = 64;
    public const int GridH = 36;
    public const int GridLen = GridW * GridH;

    public readonly record struct BgSample(float[] Gray, float[] Edges, bool[] ValidMask, int ValidCount);

    public static BgSample Extract(Mat bgrFrame, PoseFrame pose)
    {
        using var grayMat = new Mat();
        using var small = new Mat();
        using var blur = new Mat();
        using var gx = new Mat();
        using var gy = new Mat();
        using var mag = new Mat();

        Cv2.CvtColor(bgrFrame, grayMat, ColorConversionCodes.BGR2GRAY);
        Cv2.Resize(grayMat, small, new OpenCvSharp.Size(GridW, GridH), interpolation: InterpolationFlags.Area);
        Cv2.GaussianBlur(small, blur, new OpenCvSharp.Size(3, 3), 0);
        Cv2.Sobel(blur, gx, MatType.CV_32F, 1, 0, ksize: 3);
        Cv2.Sobel(blur, gy, MatType.CV_32F, 0, 1, ksize: 3);
        Cv2.Magnitude(gx, gy, mag);

        var valid = new bool[GridLen];
        Array.Fill(valid, true);
        MaskPersonTight(pose, valid);

        var gray = new float[GridLen];
        var edges = new float[GridLen];
        int validCount = 0;
        for (int y = 0; y < GridH; y++)
        for (int x = 0; x < GridW; x++)
        {
            int idx = y * GridW + x;
            gray[idx] = blur.At<byte>(y, x);
            edges[idx] = mag.At<float>(y, x);
            if (valid[idx]) validCount++;
        }

        // Normalize edges by RMS over valid cells so brightness scaling cancels out.
        double edgeSq = 0;
        for (int i = 0; i < GridLen; i++)
            if (valid[i]) edgeSq += edges[i] * edges[i];
        float rms = validCount > 0 ? (float)Math.Sqrt(edgeSq / validCount) : 1f;
        if (rms < 1e-3f) rms = 1f;
        for (int i = 0; i < GridLen; i++)
            edges[i] = Math.Clamp(edges[i] / rms, 0f, 4f);

        return new BgSample(gray, edges, valid, validCount);
    }

    /// <summary>
    /// Tightly masks only the head ellipse and shoulder-to-bottom torso column (NOT wide elbows/wrists),
    /// and guarantees at least the outer edges of the frame remain available for room background matching.
    /// </summary>
    private static void MaskPersonTight(PoseFrame pose, bool[] valid)
    {
        // 1. Head region (from nose / eyes / ears)
        float headCx = 0, headCy = 0;
        int headN = 0;
        for (int i = PoseFrame.Nose; i <= PoseFrame.RightEar; i++)
        {
            var p = pose.Points[i];
            if (p.Score < 0.28f) continue;
            headCx += p.X; headCy += p.Y; headN++;
        }

        // 2. Shoulder span (for torso width)
        var ls = pose.Points[PoseFrame.LeftShoulder];
        var rs = pose.Points[PoseFrame.RightShoulder];
        bool hasLs = ls.Score >= 0.28f, hasRs = rs.Score >= 0.28f;

        if (headN > 0)
        {
            headCx /= headN;
            headCy /= headN;
            float rx = hasLs && hasRs ? Math.Clamp(Math.Abs(ls.X - rs.X) * 0.42f, 0.08f, 0.16f) : 0.11f;
            float ry = rx * 1.45f; // aspect ratio ~16:9
            MaskRect(valid, headCx - rx, headCy - ry * 1.15f, headCx + rx, headCy + ry * 0.9f);
        }

        if (hasLs || hasRs)
        {
            float sx0, sx1, sy;
            if (hasLs && hasRs)
            {
                sx0 = Math.Min(ls.X, rs.X);
                sx1 = Math.Max(ls.X, rs.X);
                sy = Math.Min(ls.Y, rs.Y);
            }
            else
            {
                var s = hasLs ? ls : rs;
                sx0 = s.X - 0.14f; sx1 = s.X + 0.14f; sy = s.Y;
            }
            // Clamp torso mask width to at most 62% of frame so left/right room background always remains!
            float cx = (sx0 + sx1) * 0.5f;
            float halfW = Math.Min(0.31f, (sx1 - sx0) * 0.5f + 0.05f);
            MaskRect(valid, cx - halfW, sy - 0.04f, cx + halfW, 1.0f);
        }
    }

    private static void MaskRect(bool[] valid, float fx0, float fy0, float fx1, float fy1)
    {
        int x0 = Math.Clamp((int)Math.Floor(fx0 * GridW), 0, GridW - 1);
        int x1 = Math.Clamp((int)Math.Ceiling(fx1 * GridW), 0, GridW - 1);
        int y0 = Math.Clamp((int)Math.Floor(fy0 * GridH), 0, GridH - 1);
        int y1 = Math.Clamp((int)Math.Ceiling(fy1 * GridH), 0, GridH - 1);
        for (int y = y0; y <= y1; y++)
        for (int x = x0; x <= x1; x++)
            valid[y * GridW + x] = false;
    }

    /// <summary>
    /// Encodes averaged gray + edge signatures into a single Base64 payload:
    /// bytes [0..GridLen): gray (0 = masked, 1..255 = brightness);
    /// bytes [GridLen..2*GridLen): edges (0 = masked, 1..255 = normalized edge magnitude).
    /// </summary>
    public static string EncodeAverage(IReadOnlyList<BgSample> samples)
    {
        var gSum = new double[GridLen];
        var eSum = new double[GridLen];
        var cnt = new int[GridLen];
        foreach (var s in samples)
        {
            for (int i = 0; i < GridLen; i++)
            {
                if (!s.ValidMask[i]) continue;
                gSum[i] += s.Gray[i];
                eSum[i] += s.Edges[i];
                cnt[i]++;
            }
        }
        int minCount = Math.Max(1, samples.Count / 2);
        var bytes = new byte[GridLen * 2];
        for (int i = 0; i < GridLen; i++)
        {
            if (cnt[i] < minCount) continue;
            double gAvg = gSum[i] / cnt[i];
            double eAvg = eSum[i] / cnt[i];
            bytes[i] = (byte)Math.Clamp((int)Math.Round(gAvg / 255.0 * 254.0) + 1, 1, 255);
            bytes[GridLen + i] = (byte)Math.Clamp((int)Math.Round(eAvg / 4.0 * 254.0) + 1, 1, 255);
        }
        return Convert.ToBase64String(bytes);
    }

    public static byte[]? Decode(string? b64)
    {
        if (string.IsNullOrEmpty(b64)) return null;
        try
        {
            var raw = Convert.FromBase64String(b64);
            return raw.Length == GridLen * 2 ? raw : null;
        }
        catch { return null; }
    }

    /// <summary>
    /// Combined similarity (50% ZNCC on grayscale + 50% cosine on Sobel edges) in [-1..1].
    /// Both terms are invariant to overall brightness/exposure changes.
    /// </summary>
    public static double Similarity(BgSample cur, byte[] saved, out int sharedCells)
    {
        sharedCells = 0;
        double sumA = 0, sumB = 0;
        for (int i = 0; i < GridLen; i++)
        {
            if (!cur.ValidMask[i] || saved[i] == 0) continue;
            sumA += cur.Gray[i];
            sumB += saved[i] - 1;
            sharedCells++;
        }
        if (sharedCells < 80) return 0;

        double meanA = sumA / sharedCells;
        double meanB = sumB / sharedCells;
        double gDot = 0, gVarA = 0, gVarB = 0;
        double eDot = 0, eVarA = 0, eVarB = 0;

        for (int i = 0; i < GridLen; i++)
        {
            if (!cur.ValidMask[i] || saved[i] == 0) continue;
            double da = cur.Gray[i] - meanA;
            double db = (saved[i] - 1) - meanB;
            gDot += da * db; gVarA += da * da; gVarB += db * db;

            double ea = cur.Edges[i];
            double eb = (saved[GridLen + i] - 1) / 254.0 * 4.0;
            eDot += ea * eb; eVarA += ea * ea; eVarB += eb * eb;
        }

        double zncc = (gVarA > 1e-4 && gVarB > 1e-4) ? gDot / Math.Sqrt(gVarA * gVarB) : 0;
        double edgeCos = (eVarA > 1e-4 && eVarB > 1e-4) ? eDot / Math.Sqrt(eVarA * eVarB) : 0;
        return 0.55 * zncc + 0.45 * edgeCos;
    }

    public static double Similarity(byte[] aBytes, byte[] bBytes, out int sharedCells)
    {
        sharedCells = 0;
        double sumA = 0, sumB = 0;
        for (int i = 0; i < GridLen; i++)
        {
            if (aBytes[i] == 0 || bBytes[i] == 0) continue;
            sumA += aBytes[i] - 1;
            sumB += bBytes[i] - 1;
            sharedCells++;
        }
        if (sharedCells < 80) return 1.0;

        double meanA = sumA / sharedCells;
        double meanB = sumB / sharedCells;
        double gDot = 0, gVarA = 0, gVarB = 0;
        double eDot = 0, eVarA = 0, eVarB = 0;

        for (int i = 0; i < GridLen; i++)
        {
            if (aBytes[i] == 0 || bBytes[i] == 0) continue;
            double da = (aBytes[i] - 1) - meanA;
            double db = (bBytes[i] - 1) - meanB;
            gDot += da * db; gVarA += da * da; gVarB += db * db;

            double ea = (aBytes[GridLen + i] - 1) / 254.0 * 4.0;
            double eb = (bBytes[GridLen + i] - 1) / 254.0 * 4.0;
            eDot += ea * eb; eVarA += ea * ea; eVarB += eb * eb;
        }

        double zncc = (gVarA > 1e-4 && gVarB > 1e-4) ? gDot / Math.Sqrt(gVarA * gVarB) : 0;
        double edgeCos = (eVarA > 1e-4 && eVarB > 1e-4) ? eDot / Math.Sqrt(eVarA * eVarB) : 0;
        return 0.55 * zncc + 0.45 * edgeCos;
    }
}
