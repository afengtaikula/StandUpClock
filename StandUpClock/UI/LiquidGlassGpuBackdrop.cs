using System.Diagnostics;
using System.Runtime.InteropServices;
using SharpGen.Runtime;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DirectComposition;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace StandUpClock.UI;

/// <summary>
/// True 60 FPS GPU-accelerated Apple Liquid Glass backdrop:
/// DXGI Desktop Duplication (VRAM zero-copy) -> Direct3D 11 HLSL Optical Refraction Shader ->
/// DirectComposition Premultiplied SwapChain on a click-through companion HWND locked behind DesktopTaskWidget.
/// </summary>
internal sealed class LiquidGlassGpuBackdrop : IDisposable
{
    private const string WindowClassName = "StandUpClock_LiquidGlassGpuBackdrop";
    private static bool s_classRegistered;
    private static Native.WndProc? s_wndProcDelegate;

    [StructLayout(LayoutKind.Sequential)]
    private struct GlassConstants
    {
        public float SizeW;
        public float SizeH;
        public float OffsetX;
        public float OffsetY;
        public float DesktopW;
        public float DesktopH;
        public float DpiScale;
        public float OpacityNorm;
        public float DarkTheme;
        public float UnlockedBorder;
        public float Pad0;
        public float Pad1;
    }

    private const string HlslSource = @"
Texture2D DesktopTex : register(t0);
SamplerState LinearClamp : register(s0);

cbuffer GlassParams : register(b0)
{
    float2 SizePx;
    float2 OffsetPx;
    float2 DesktopSizePx;
    float  DpiScale;
    float  OpacityNorm;
    float  DarkTheme;
    float  UnlockedBorder;
    float2 _pad;
};

struct VSOut
{
    float4 Pos : SV_POSITION;
    float2 UV  : TEXCOORD0;
};

VSOut VSMain(uint id : SV_VertexID)
{
    VSOut o;
    float2 uv = float2((id << 1) & 2, id & 2);
    o.UV = uv;
    o.Pos = float4(uv * float2(2.0, -2.0) + float2(-1.0, 1.0), 0.0, 1.0);
    return o;
}

// Fast 13-tap Golden-Angle disk blur when OpacityNorm > 0; 1-tap razor-sharp at 0%!
float3 SampleDesktop(float2 deskPx, float blurRadius)
{
    float2 uv = clamp(deskPx / DesktopSizePx, 0.0005, 0.9995);
    if (blurRadius < 0.35)
        return DesktopTex.SampleLevel(LinearClamp, uv, 0).rgb;

    static const float2 offsets[12] = {
        float2( 0.326, -0.406), float2(-0.840, -0.074), float2(-0.696,  0.457),
        float2(-0.203,  0.621), float2( 0.962, -0.195), float2( 0.473, -0.480),
        float2( 0.519,  0.767), float2( 0.185, -0.893), float2( 0.507,  0.064),
        float2( 0.896,  0.412), float2(-0.322, -0.933), float2(-0.792, -0.598)
    };

    float3 acc = DesktopTex.SampleLevel(LinearClamp, uv, 0).rgb;
    float2 invSize = 1.0 / DesktopSizePx;
    [unroll]
    for (int i = 0; i < 12; i++)
    {
        float2 suv = clamp((deskPx + offsets[i] * blurRadius) * invSize, 0.0005, 0.9995);
        acc += DesktopTex.SampleLevel(LinearClamp, suv, 0).rgb;
    }
    return acc / 13.0;
}

float4 PSMain(VSOut input) : SV_TARGET
{
    float2 pos = input.UV * SizePx;
    float2 halfSize = SizePx * 0.5;
    float radius = min(20.0 * DpiScale, min(halfSize.x, halfSize.y) - 1.0);

    float2 p = pos - halfSize;
    float2 b = halfSize - radius - 0.5;
    float2 a = abs(p) - b;
    float2 q = max(a, 0.0);
    float2 sgn = float2(p.x >= 0.0 ? 1.0 : -1.0, p.y >= 0.0 ? 1.0 : -1.0);

    float outsideLen = length(q);
    float insideDist = min(max(a.x, a.y), 0.0);
    float sdf = outsideLen + insideDist - radius;

    if (sdf > 1.0)
        return float4(0, 0, 0, 0);

    float alpha = saturate(0.5 - sdf);
    float distFromEdge = max(0.0, -sdf);

    float bevelW = 26.0 * DpiScale;
    float blurRadius = (OpacityNorm <= 0.001) ? 0.0 : pow(OpacityNorm, 1.15) * 14.0 * DpiScale;
    float tintA = (OpacityNorm <= 0.001) ? 0.0 : pow(OpacityNorm, 1.25) * 0.58;
    float3 tintCol = lerp(float3(0.988, 0.992, 1.0), float3(0.070, 0.094, 0.149), DarkTheme);

    float2 baseDeskPx = OffsetPx + pos;
    float3 rgb;

    if (distFromEdge < bevelW)
    {
        // Outward surface normal of rounded rectangle
        float2 n;
        if (outsideLen > 0.0001)
            n = (q / outsideLen) * sgn;
        else if (a.x > a.y)
            n = float2(sgn.x, 0.0);
        else
            n = float2(0.0, sgn.y);

        float u = 1.0 - (distFromEdge / bevelW);
        float u2 = u * u;
        float curve = u2 * u;

        float maxShift = 16.0 * DpiScale;
        float dispDelta = 2.6 * DpiScale;
        float baseShift = curve * maxShift;
        float disp = u2 * dispDelta;

        // Real optical RGB chromatic dispersion along curved glass bevel
        float r = SampleDesktop(baseDeskPx - n * (baseShift + disp), blurRadius).r;
        float g = SampleDesktop(baseDeskPx - n * baseShift, blurRadius).g;
        float bl = SampleDesktop(baseDeskPx - n * max(0.0, baseShift - disp), blurRadius).b;
        rgb = float3(r, g, bl);

        if (tintA > 0.0)
            rgb = lerp(rgb, tintCol, tintA);

        float topLeftLight = saturate(-n.x * 0.72 - n.y * 0.72);
        float botRightBounce = saturate(n.x * 0.58 + n.y * 0.58);
        float dirFactor = 0.24 + 0.76 * topLeftLight + 0.48 * botRightBounce;

        // Delicate iridescent rainbow dispersion along the outer 6px bevel
        float irisPx = 6.0 * DpiScale;
        if (distFromEdge < irisPx)
        {
            float irT = 1.0 - (distFromEdge / irisPx);
            irT *= irT;
            float angle = atan2(n.y, n.x);
            float phase = angle * 2.2 + (p.x + p.y) * 0.0045;
            float3 irCol = (165.0 + 90.0 * float3(cos(phase), cos(phase + 2.094), cos(phase + 4.188))) / 255.0;
            float irStrength = irT * dirFactor * lerp(0.36, 0.30, DarkTheme);
            rgb = lerp(rgb, irCol, irStrength);
        }

        // Crisp Apple Liquid Glass outer specular rim highlight
        float rimPx = 1.65 * DpiScale;
        if (distFromEdge < rimPx)
        {
            float rimT = 1.0 - (distFromEdge / rimPx);
            if (UnlockedBorder > 0.5)
            {
                rgb = lerp(rgb, float3(0.231, 0.510, 0.965), rimT * 0.85);
            }
            else
            {
                float spec = rimT * (0.20 + 0.68 * topLeftLight + 0.38 * botRightBounce);
                rgb = saturate(rgb + (1.0 - rgb) * spec);
            }
        }
        else if (distFromEdge < bevelW * 0.35)
        {
            float caustic = (1.0 - distFromEdge / (bevelW * 0.35)) * topLeftLight * 0.14;
            rgb = saturate(rgb + caustic);
        }
    }
    else
    {
        rgb = SampleDesktop(baseDeskPx, blurRadius);
        if (tintA > 0.0)
            rgb = lerp(rgb, tintCol, tintA);
    }

    // Premultiplied alpha output for DirectComposition
    return float4(rgb * alpha, alpha);
}
";

    private readonly object _stateGate = new();
    private IntPtr _hwnd;
    private IntPtr _wpfHwnd;
    private int _screenX, _screenY, _widthPx = 320, _heightPx = 320;
    private float _dpiScale = 1.0f;
    private int _opacityPercent;
    private bool _darkTheme;
    private bool _unlockedBorder;
    private bool _bottomLayer = true;
    private bool _visible = true;
    private bool _dirty = true;
    private bool _resizeNeeded;
    private bool _disposed;

    private Thread? _renderThread;
    private volatile bool _running;
    private volatile bool _gpuAvailable;

    public bool IsGpuAvailable => _gpuAvailable;
    public IntPtr Handle => _hwnd;

    public LiquidGlassGpuBackdrop(IntPtr wpfHwnd)
    {
        _wpfHwnd = wpfHwnd;
        EnsureWindowClass();

        int exStyle = Native.WS_EX_NOREDIRECTIONBITMAP
                    | Native.WS_EX_TRANSPARENT
                    | Native.WS_EX_TOOLWINDOW
                    | Native.WS_EX_NOACTIVATE;

        _hwnd = Native.CreateWindowEx(
            exStyle,
            WindowClassName,
            "",
            Native.WS_POPUP,
            0, 0, 320, 320,
            IntPtr.Zero, IntPtr.Zero,
            Native.GetModuleHandle(null), IntPtr.Zero);

        if (_hwnd != IntPtr.Zero)
        {
            // Permanently exclude from DXGI capture so we NEVER capture ourselves (zero feedback, zero flicker)
            Native.SetWindowDisplayAffinity(_hwnd, Native.WDA_EXCLUDEFROMCAPTURE);
            Native.ShowWindow(_hwnd, Native.SW_SHOWNOACTIVATE);
        }
    }

    public void Start()
    {
        if (_hwnd == IntPtr.Zero || _running) return;
        _running = true;
        _renderThread = new Thread(RenderLoop)
        {
            Name = "LiquidGlassGPU",
            IsBackground = true,
            Priority = ThreadPriority.AboveNormal,
        };
        _renderThread.Start();
    }

    public void UpdateState(
        IntPtr wpfHwnd,
        int screenX, int screenY,
        int widthPx, int heightPx,
        double dpiScale,
        int opacityPercent,
        bool darkTheme,
        bool unlockedBorder,
        bool bottomLayer,
        bool visible)
    {
        if (_disposed || _hwnd == IntPtr.Zero) return;

        widthPx = Math.Max(16, widthPx);
        heightPx = Math.Max(16, heightPx);

        bool sizeChanged;
        lock (_stateGate)
        {
            _wpfHwnd = wpfHwnd;
            sizeChanged = widthPx != _widthPx || heightPx != _heightPx;
            _screenX = screenX;
            _screenY = screenY;
            _widthPx = widthPx;
            _heightPx = heightPx;
            _dpiScale = (float)Math.Max(1.0, dpiScale);
            _opacityPercent = opacityPercent;
            _darkTheme = darkTheme;
            _unlockedBorder = unlockedBorder;
            _bottomLayer = bottomLayer;
            _visible = visible;
            _dirty = true;
            if (sizeChanged) _resizeNeeded = true;
        }

        // Keep backdrop HWND pixel-exact and strictly right behind the WPF window in Z-order
        if (visible)
        {
            IntPtr insertAfter = wpfHwnd != IntPtr.Zero ? wpfHwnd : (bottomLayer ? Native.HWND_BOTTOM : Native.HWND_TOPMOST);
            Native.SetWindowPos(_hwnd, insertAfter, screenX, screenY, widthPx, heightPx,
                Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
        }
        else
        {
            Native.ShowWindow(_hwnd, Native.SW_HIDE);
        }
    }

    public void SyncZOrder(IntPtr wpfHwnd, bool bottomLayer)
    {
        if (_disposed || _hwnd == IntPtr.Zero || !_visible) return;
        IntPtr insertAfter = wpfHwnd != IntPtr.Zero ? wpfHwnd : (bottomLayer ? Native.HWND_BOTTOM : Native.HWND_TOPMOST);
        Native.SetWindowPos(_hwnd, insertAfter, 0, 0, 0, 0,
            Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
    }

    private void RenderLoop()
    {
        IDXGIFactory2? factory = null;
        ID3D11Device? device = null;
        ID3D11DeviceContext? ctx = null;
        IDXGISwapChain1? swapChain = null;
        ID3D11RenderTargetView? rtv = null;
        IDCompositionDevice? dcomp = null;
        IDCompositionTarget? dcompTarget = null;
        IDCompositionVisual? dcompVisual = null;
        ID3D11VertexShader? vs = null;
        ID3D11PixelShader? ps = null;
        ID3D11Buffer? cb = null;
        ID3D11SamplerState? sampler = null;

        IDXGIOutputDuplication? dupl = null;
        ID3D11Texture2D? desktopCopy = null;
        ID3D11ShaderResourceView? desktopSrv = null;
        int monLeft = 0, monTop = 0, monW = 1920, monH = 1080;
        int currentOutputIndex = -1;
        bool hasDesktopFrame = false;

        try
        {
            factory = DXGI.CreateDXGIFactory2<IDXGIFactory2>(false);

            // Find primary adapter (adapter 0) and create D3D11 device with BGRA support
            factory.EnumAdapters1(0, out IDXGIAdapter1? adapter);
            if (adapter == null) return;

            var levels = new[] { FeatureLevel.Level_11_1, FeatureLevel.Level_11_0, FeatureLevel.Level_10_1 };
            D3D11.D3D11CreateDevice(
                adapter,
                DriverType.Unknown,
                DeviceCreationFlags.BgraSupport,
                levels,
                out device,
                out ctx);
            if (device == null || ctx == null) { adapter.Dispose(); return; }

            // Compile HLSL shaders
            var vsBytes = Compiler.Compile(HlslSource, "VSMain", "LiquidGlass.hlsl", "vs_5_0");
            var psBytes = Compiler.Compile(HlslSource, "PSMain", "LiquidGlass.hlsl", "ps_5_0");
            vs = device.CreateVertexShader(vsBytes.Span);
            ps = device.CreatePixelShader(psBytes.Span);

            cb = device.CreateBuffer(new BufferDescription
            {
                ByteWidth = (uint)Marshal.SizeOf<GlassConstants>(),
                Usage = ResourceUsage.Dynamic,
                BindFlags = BindFlags.ConstantBuffer,
                CPUAccessFlags = CpuAccessFlags.Write,
            });

            sampler = device.CreateSamplerState(new SamplerDescription
            {
                Filter = Filter.MinMagMipLinear,
                AddressU = TextureAddressMode.Clamp,
                AddressV = TextureAddressMode.Clamp,
                AddressW = TextureAddressMode.Clamp,
            });

            int initW, initH;
            lock (_stateGate) { initW = _widthPx; initH = _heightPx; }

            var scDesc = new SwapChainDescription1
            {
                Width = (uint)Math.Max(16, initW),
                Height = (uint)Math.Max(16, initH),
                Format = Format.B8G8R8A8_UNorm,
                BufferCount = 2,
                BufferUsage = Usage.RenderTargetOutput,
                SwapEffect = SwapEffect.FlipSequential,
                AlphaMode = AlphaMode.Premultiplied,
                SampleDescription = new SampleDescription(1, 0),
                Scaling = Scaling.Stretch,
            };
            swapChain = factory.CreateSwapChainForComposition(device, scDesc);
            using (var backBuf = swapChain.GetBuffer<ID3D11Texture2D>(0))
                rtv = device.CreateRenderTargetView(backBuf);

            using (var dxgiDevice = device.QueryInterface<IDXGIDevice>())
            {
                dcomp = DComp.DCompositionCreateDevice<IDCompositionDevice>(dxgiDevice);
            }
            dcomp.CreateTargetForHwnd(_hwnd, true, out dcompTarget);
            dcompVisual = dcomp.CreateVisual();
            dcompVisual.SetContent(swapChain);
            dcompTarget!.SetRoot(dcompVisual);
            dcomp.Commit();

            _gpuAvailable = true;
            Log.Info("LiquidGlass GPU pipeline initialized (DXGI + D3D11 + DirectComposition)");

            int swapW = initW, swapH = initH;
            var frameClock = Stopwatch.StartNew();
            double lastOcclusionCheckMs = -1000;
            double drmPauseUntilMs = 0;
            bool isOccluded = false;

            while (_running)
            {
                int sx, sy, w, h, opacity;
                float dpi;
                bool dark, unlocked, bottom, visible, dirty, needResize;
                IntPtr wpfHwnd;

                lock (_stateGate)
                {
                    sx = _screenX; sy = _screenY;
                    w = _widthPx; h = _heightPx;
                    dpi = _dpiScale;
                    opacity = _opacityPercent;
                    dark = _darkTheme;
                    unlocked = _unlockedBorder;
                    bottom = _bottomLayer;
                    visible = _visible;
                    dirty = _dirty;
                    needResize = _resizeNeeded;
                    wpfHwnd = _wpfHwnd;
                    _dirty = false;
                    _resizeNeeded = false;
                }

                if (!visible || w < 16 || h < 16)
                {
                    if (dupl != null) { dupl.Dispose(); dupl = null; }
                    Thread.Sleep(80);
                    continue;
                }

                // Proper cached occlusion check walking DOWN from top of Z-order:
                // when covered by another window in DesktopBottom mode, completely release IDXGIOutputDuplication.
                double nowMs = frameClock.Elapsed.TotalMilliseconds;
                if (nowMs < drmPauseUntilMs)
                {
                    if (dupl != null) { dupl.Dispose(); dupl = null; }
                    Thread.Sleep(200);
                    continue;
                }
                if (bottom && wpfHwnd != IntPtr.Zero)
                {
                    if (isOccluded || nowMs - lastOcclusionCheckMs >= 120.0)
                    {
                        isOccluded = Native.IsRectOccludedAbove(wpfHwnd, _hwnd, sx, sy, sx + w, sy + h);
                        lastOcclusionCheckMs = nowMs;
                    }
                    if (isOccluded)
                    {
                        if (dupl != null)
                        {
                            dupl.Dispose();
                            dupl = null;
                        }
                        Thread.Sleep(150);
                        continue;
                    }
                }
                else
                {
                    isOccluded = false;
                }

                // Resize swap chain if widget dimensions changed
                if (needResize && (w != swapW || h != swapH))
                {
                    rtv?.Dispose();
                    rtv = null;
                    swapChain.ResizeBuffers(2, (uint)w, (uint)h, Format.B8G8R8A8_UNorm, SwapChainFlags.None);
                    using (var backBuf = swapChain.GetBuffer<ID3D11Texture2D>(0))
                        rtv = device.CreateRenderTargetView(backBuf);
                    swapW = w;
                    swapH = h;
                    dirty = true;
                }

                // Ensure DXGI OutputDuplication matches the monitor containing the widget center
                int centerX = sx + w / 2;
                int centerY = sy + h / 2;
                int targetOutIdx = FindOutputForPoint(adapter, centerX, centerY, out int mL, out int mT, out int mW, out int mH);

                if (dupl == null || targetOutIdx != currentOutputIndex)
                {
                    dupl?.Dispose(); dupl = null;
                    desktopSrv?.Dispose(); desktopSrv = null;
                    desktopCopy?.Dispose(); desktopCopy = null;
                    hasDesktopFrame = false;

                    if (TryCreateDuplication(adapter, device, targetOutIdx, out dupl))
                    {
                        currentOutputIndex = targetOutIdx;
                        monLeft = mL; monTop = mT; monW = mW; monH = mH;
                    }
                    else
                    {
                        Thread.Sleep(250);
                        continue;
                    }
                }

                // Acquire next desktop frame directly in VRAM (blocks cleanly up to 16ms -> native 60fps!)
                if (dupl == null) { Thread.Sleep(50); continue; }
                bool gotNewFrame = false;
                Result acq = dupl.AcquireNextFrame(16, out OutduplFrameInfo frameInfo, out IDXGIResource? desktopRes);
                if (acq.Success && desktopRes != null)
                {
                    try
                    {
                        if (frameInfo.ProtectedContentMaskedOut)
                        {
                            drmPauseUntilMs = frameClock.Elapsed.TotalMilliseconds + 5000;
                            desktopRes.Dispose();
                            try { dupl.ReleaseFrame(); } catch { }
                            dupl.Dispose();
                            dupl = null;
                            continue;
                        }
                        using var frameTex = desktopRes.QueryInterface<ID3D11Texture2D>();
                        var fDesc = frameTex.Description;
                        if (desktopCopy == null || desktopCopy.Description.Width != fDesc.Width || desktopCopy.Description.Height != fDesc.Height)
                        {
                            desktopSrv?.Dispose();
                            desktopCopy?.Dispose();
                            desktopCopy = device.CreateTexture2D(new Texture2DDescription
                            {
                                Width = fDesc.Width,
                                Height = fDesc.Height,
                                MipLevels = 1,
                                ArraySize = 1,
                                Format = fDesc.Format,
                                SampleDescription = new SampleDescription(1, 0),
                                Usage = ResourceUsage.Default,
                                BindFlags = BindFlags.ShaderResource,
                            });
                            desktopSrv = device.CreateShaderResourceView(desktopCopy);
                            monW = (int)fDesc.Width;
                            monH = (int)fDesc.Height;
                        }
                        // Pure GPU-to-GPU copy inside VRAM (~0.05ms)
                        ctx.CopyResource(desktopCopy, frameTex);
                        gotNewFrame = true;
                        hasDesktopFrame = true;
                    }
                    finally
                    {
                        desktopRes.Dispose();
                        try { dupl?.ReleaseFrame(); } catch { }
                    }
                }
                else if (acq == Vortice.DXGI.ResultCode.AccessLost || (acq.Failure && acq != Vortice.DXGI.ResultCode.WaitTimeout))
                {
                    dupl.Dispose();
                    dupl = null;
                    Thread.Sleep(150);
                    continue;
                }

                if ((!gotNewFrame && !dirty) || !hasDesktopFrame || desktopSrv == null || rtv == null)
                    continue;

                // Update constant buffer
                var constants = new GlassConstants
                {
                    SizeW = w,
                    SizeH = h,
                    OffsetX = sx - monLeft,
                    OffsetY = sy - monTop,
                    DesktopW = monW,
                    DesktopH = monH,
                    DpiScale = dpi,
                    OpacityNorm = Math.Clamp(opacity / 95.0f, 0f, 1f),
                    DarkTheme = dark ? 1f : 0f,
                    UnlockedBorder = unlocked ? 1f : 0f,
                };
                var mapped = ctx.Map(cb, 0, MapMode.WriteDiscard, Vortice.Direct3D11.MapFlags.None);
                Marshal.StructureToPtr(constants, mapped.DataPointer, false);
                ctx.Unmap(cb, 0);

                // Draw fullscreen triangle with Liquid Glass HLSL shader
                ctx.OMSetRenderTargets(rtv);
                ctx.ClearRenderTargetView(rtv, new Color4(0, 0, 0, 0));
                ctx.RSSetViewport(0, 0, w, h);
                ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
                ctx.IASetInputLayout(null);
                ctx.VSSetShader(vs);
                ctx.PSSetShader(ps);
                ctx.PSSetConstantBuffer(0, cb);
                ctx.PSSetShaderResource(0, desktopSrv);
                ctx.PSSetSampler(0, sampler);
                ctx.Draw(3, 0);

                swapChain.Present(0, PresentFlags.None);
                dcomp.Commit();
            }

            adapter.Dispose();
        }
        catch (Exception ex)
        {
            _gpuAvailable = false;
            Log.Error("LiquidGlassGpuBackdrop loop", ex);
        }
        finally
        {
            dupl?.Dispose();
            desktopSrv?.Dispose();
            desktopCopy?.Dispose();
            sampler?.Dispose();
            cb?.Dispose();
            ps?.Dispose();
            vs?.Dispose();
            dcompVisual?.Dispose();
            dcompTarget?.Dispose();
            dcomp?.Dispose();
            rtv?.Dispose();
            swapChain?.Dispose();
            ctx?.Dispose();
            device?.Dispose();
            factory?.Dispose();
        }
    }

    private static int FindOutputForPoint(IDXGIAdapter1 adapter, int x, int y, out int left, out int top, out int width, out int height)
    {
        left = 0; top = 0; width = 1920; height = 1080;
        int fallbackIdx = 0;
        for (uint i = 0; adapter.EnumOutputs(i, out IDXGIOutput? output).Success && output != null; i++)
        {
            using (output)
            {
                var r = output.Description.DesktopCoordinates;
                if (i == 0)
                {
                    left = r.Left; top = r.Top; width = r.Right - r.Left; height = r.Bottom - r.Top;
                }
                if (x >= r.Left && x < r.Right && y >= r.Top && y < r.Bottom)
                {
                    left = r.Left; top = r.Top; width = r.Right - r.Left; height = r.Bottom - r.Top;
                    return (int)i;
                }
            }
        }
        return fallbackIdx;
    }

    private static bool TryCreateDuplication(IDXGIAdapter1 adapter, ID3D11Device device, int outputIndex, out IDXGIOutputDuplication? dupl)
    {
        dupl = null;
        try
        {
            if (!adapter.EnumOutputs((uint)outputIndex, out IDXGIOutput? output).Success || output == null)
                return false;
            using (output)
            using (var output1 = output.QueryInterface<IDXGIOutput1>())
            {
                dupl = output1.DuplicateOutput(device);
                return dupl != null;
            }
        }
        catch
        {
            return false;
        }
    }

    private static void EnsureWindowClass()
    {
        if (s_classRegistered) return;
        s_wndProcDelegate = static (h, m, w, l) => Native.DefWindowProc(h, m, w, l);
        var wc = new Native.WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<Native.WNDCLASSEX>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(s_wndProcDelegate),
            hInstance = Native.GetModuleHandle(null),
            lpszClassName = WindowClassName,
        };
        Native.RegisterClassEx(ref wc);
        s_classRegistered = true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _running = false;
        _renderThread?.Join(500);
        if (_hwnd != IntPtr.Zero)
        {
            Native.DestroyWindow(_hwnd);
            _hwnd = IntPtr.Zero;
        }
    }
}
