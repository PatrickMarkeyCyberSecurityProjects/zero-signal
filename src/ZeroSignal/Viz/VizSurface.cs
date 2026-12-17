using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using ZeroSignal.Audio;

namespace ZeroSignal.Viz;

/// <summary>
/// A native child window that hosts an OpenGL 3.3 core context and renders libprojectM into it
/// on a dedicated thread. Audio comes only from the live capture ring; when there is no signal
/// projectM simply receives no samples (nothing is synthesised).
/// </summary>
public sealed unsafe class VizSurface : Control
{
    private readonly ConcurrentQueue<Action<IntPtr>> _commands = new();
    private Thread? _thread;
    private volatile bool _stop;
    private volatile int _w = 1, _h = 1;
    private volatile bool _sizeDirty = true;
    private AudioRing? _ring;
    private string _textureDir = "";
    private GCHandle _self;

    // Settings (read by the render thread).
    private volatile int _fpsLimit = 60;
    private volatile bool _renderEnabled = true;

    public int FpsLimit { get => _fpsLimit; set => _fpsLimit = Math.Clamp(value, 5, 240); }
    /// <summary>Set false while the window is minimised or the surface is hidden: rendering stops completely.</summary>
    public bool RenderEnabled { get => _renderEnabled; set => _renderEnabled = value; }
    /// <summary>Supplied by the host: true while real audio is arriving. Used to drop to a low idle frame rate.</summary>
    public Func<bool>? SignalProbe { get; set; }
    public int IdleFps { get; set; } = 15;

    // Telemetry (written by the render thread).
    public float MeasuredFps { get; private set; }
    public float FrameMs { get; private set; }
    public bool Standby { get; private set; }
    public string Renderer { get; private set; } = "";
    public string GlVersion { get; private set; } = "";
    public string EngineVersion { get; private set; } = "";
    public string? Error { get; private set; }
    public bool Ready { get; private set; }

    public event Action<bool>? PresetSwitchRequested;      // arg: hard cut
    public event Action<string>? PresetLoadFailed;
    public event Action? Initialized;

    public VizSurface()
    {
        SetStyle(ControlStyles.Opaque | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint, true);
        SetStyle(ControlStyles.Selectable, false);
        BackColor = Color.Black;
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ClassStyle |= 0x0020;                 // CS_OWNDC: the GL context keeps one device context
            cp.Style |= 0x04000000 | 0x02000000;     // WS_CLIPSIBLINGS | WS_CLIPCHILDREN
            return cp;
        }
    }

    protected override void OnPaint(PaintEventArgs e) { /* the render thread owns the pixels */ }
    protected override void OnPaintBackground(PaintEventArgs e) { }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        _w = Math.Max(1, ClientSize.Width);
        _h = Math.Max(1, ClientSize.Height);
        _sizeDirty = true;
    }

    public void Start(AudioRing ring, string textureDir)
    {
        if (_thread != null) return;
        _ring = ring;
        _textureDir = textureDir;
        _self = GCHandle.Alloc(this);
        IntPtr hwnd = Handle;
        _w = Math.Max(1, ClientSize.Width); _h = Math.Max(1, ClientSize.Height);
        _thread = new Thread(() => RenderLoop(hwnd)) { IsBackground = true, Name = "zs-render" };
        _thread.Start();
    }

    public void Shutdown()
    {
        _stop = true;
        _thread?.Join(2000);
        _thread = null;
        if (_self.IsAllocated) _self.Free();
    }

    public void LoadPreset(string path, bool smooth)
    {
        byte[] data;
        try
        {
            var raw = File.ReadAllBytes(path);
            data = new byte[raw.Length + 1];          // NUL-terminated for the C API
            raw.CopyTo(data, 0);
        }
        catch (Exception ex) { PresetLoadFailed?.Invoke(ex.Message); return; }
        _commands.Enqueue(pm => { fixed (byte* p = data) PM.projectm_load_preset_data(pm, p, smooth); });
    }

    public void Configure(double presetSeconds, double softCutSeconds, bool locked, bool hardCuts, float beatSensitivity)
    {
        _commands.Enqueue(pm =>
        {
            PM.projectm_set_preset_duration(pm, presetSeconds);
            PM.projectm_set_soft_cut_duration(pm, softCutSeconds);
            PM.projectm_set_preset_locked(pm, locked);
            PM.projectm_set_hard_cut_enabled(pm, hardCuts);
            PM.projectm_set_hard_cut_duration(pm, 20);
            PM.projectm_set_hard_cut_sensitivity(pm, 2.0f);
            PM.projectm_set_beat_sensitivity(pm, beatSensitivity);
        });
    }

    private void RenderLoop(IntPtr hwnd)
    {
        IntPtr hdc = IntPtr.Zero, ctx = IntPtr.Zero, pm = IntPtr.Zero, timer = IntPtr.Zero;
        try
        {
            hdc = Gl.GetDC(hwnd);
            var pfd = new Gl.PIXELFORMATDESCRIPTOR
            {
                nSize = (ushort)sizeof(Gl.PIXELFORMATDESCRIPTOR), nVersion = 1,
                dwFlags = 0x4 | 0x20 | 0x1,          // DRAW_TO_WINDOW | SUPPORT_OPENGL | DOUBLEBUFFER
                iPixelType = 0, cColorBits = 32, cAlphaBits = 8, cDepthBits = 0, cStencilBits = 0,
            };
            int format = Gl.ChoosePixelFormat(hdc, ref pfd);
            if (format == 0 || !Gl.SetPixelFormat(hdc, format, ref pfd)) throw new InvalidOperationException("No suitable OpenGL pixel format.");

            IntPtr legacy = Gl.wglCreateContext(hdc);
            if (legacy == IntPtr.Zero || !Gl.wglMakeCurrent(hdc, legacy)) throw new InvalidOperationException("Could not create an OpenGL context.");
            var createAttribs = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int*, IntPtr>)Gl.wglGetProcAddress("wglCreateContextAttribsARB");
            if (createAttribs == null) throw new InvalidOperationException("OpenGL 3.3 core contexts are not supported by this driver.");
            int* attribs = stackalloc int[] { 0x2091, 3, 0x2092, 3, 0x9126, 0x1, 0 };   // 3.3, core profile
            ctx = createAttribs(hdc, IntPtr.Zero, attribs);
            Gl.wglMakeCurrent(IntPtr.Zero, IntPtr.Zero);
            Gl.wglDeleteContext(legacy);
            if (ctx == IntPtr.Zero || !Gl.wglMakeCurrent(hdc, ctx)) throw new InvalidOperationException("Could not create an OpenGL 3.3 core context.");

            // We pace frames ourselves, so the swap must never block on vsync.
            var swapInterval = (delegate* unmanaged[Stdcall]<int, int>)Gl.wglGetProcAddress("wglSwapIntervalEXT");
            if (swapInterval != null) swapInterval(0);

            Renderer = Marshal.PtrToStringAnsi(Gl.glGetString(0x1F01)) ?? "";
            GlVersion = Marshal.PtrToStringAnsi(Gl.glGetString(0x1F02)) ?? "";

            uint glew = Gl.glewInit();
            IntPtr experimental = Gl.GetProcAddress(Gl.GetModuleHandleW("glew32.dll"), "glewExperimental");
            if (glew != 0 && experimental != IntPtr.Zero)
            {
                Marshal.WriteByte(experimental, 1);       // older GLEW needs this for core profiles
                glew = Gl.glewInit();
            }
            if (glew != 0) throw new InvalidOperationException($"OpenGL loader (GLEW) failed to initialise, code {glew}.");

            pm = PM.projectm_create();
            if (pm == IntPtr.Zero) throw new InvalidOperationException("projectM failed to initialise (projectm_create returned null).");
            PM.projectm_get_version_components(out int maj, out int min, out int pat);
            EngineVersion = $"{maj}.{min}.{pat}";

            void* user = (void*)GCHandle.ToIntPtr(_self);
            PM.projectm_set_preset_switch_requested_event_callback(pm, &OnSwitchRequested, user);
            PM.projectm_set_preset_switch_failed_event_callback(pm, &OnSwitchFailed, user);
            PM.projectm_set_mesh_size(pm, 64, 48);
            PM.projectm_set_aspect_correction(pm, true);
            if (Directory.Exists(_textureDir))
            {
                byte[] path = Encoding.UTF8.GetBytes(_textureDir + "\0");
                fixed (byte* p = path) { byte* arr = p; PM.projectm_set_texture_search_paths(pm, &arr, 1); }
            }

            timer = Gl.CreateWaitableTimerExW(IntPtr.Zero, IntPtr.Zero, 0x2 /* HIGH_RESOLUTION */, 0x1F0003);
            uint maxSamples = PM.projectm_pcm_get_max_samples();
            float[] pcm = new float[4096 * 2];
            long cursor = _ring!.Written;
            var clock = Stopwatch.StartNew();
            double next = clock.Elapsed.TotalSeconds;
            double statStart = next, renderAccum = 0; int statFrames = 0;
            long lastSignal = Environment.TickCount64;
            Ready = true;
            Initialized?.Invoke();

            while (!_stop)
            {
                while (_commands.TryDequeue(out var cmd)) cmd(pm);

                if (!_renderEnabled)
                {
                    cursor = _ring.Written;
                    MeasuredFps = 0; FrameMs = 0;
                    Thread.Sleep(120);
                    next = clock.Elapsed.TotalSeconds; statStart = next; statFrames = 0; renderAccum = 0;
                    continue;
                }

                bool signal = SignalProbe?.Invoke() ?? true;
                if (signal) lastSignal = Environment.TickCount64;
                bool standby = Environment.TickCount64 - lastSignal > 8000;
                Standby = standby;
                int fps = standby ? Math.Min(_fpsLimit, IdleFps) : _fpsLimit;

                if (_sizeDirty)
                {
                    _sizeDirty = false;
                    PM.projectm_set_window_size(pm, (nuint)_w, (nuint)_h);
                }
                PM.projectm_set_fps(pm, fps);

                int frames = _ring.ReadNew(pcm, ref cursor);
                if (frames > 0 && signal)
                {
                    fixed (float* p = pcm)
                    {
                        for (int off = 0; off < frames;)
                        {
                            int chunk = (int)Math.Min((uint)(frames - off), maxSamples);
                            PM.projectm_pcm_add_float(pm, p + off * 2, (uint)chunk, 2);
                            off += chunk;
                        }
                    }
                }

                double t0 = clock.Elapsed.TotalSeconds;
                PM.projectm_opengl_render_frame(pm);
                Gl.SwapBuffers(hdc);
                double t1 = clock.Elapsed.TotalSeconds;
                renderAccum += t1 - t0; statFrames++;
                if (t1 - statStart >= 1.0)
                {
                    MeasuredFps = (float)(statFrames / (t1 - statStart));
                    FrameMs = (float)(renderAccum / statFrames * 1000.0);
                    statStart = t1; statFrames = 0; renderAccum = 0;
                }

                next += 1.0 / fps;
                double wait = next - clock.Elapsed.TotalSeconds;
                if (wait < -0.25) next = clock.Elapsed.TotalSeconds;       // fell behind: resync instead of bursting
                else if (wait > 0.0005)
                {
                    if (timer != IntPtr.Zero)
                    {
                        long due = -(long)(wait * 10_000_000);
                        Gl.SetWaitableTimer(timer, ref due, 0, IntPtr.Zero, IntPtr.Zero, false);
                        Gl.WaitForSingleObject(timer, 1000);
                    }
                    else Thread.Sleep((int)(wait * 1000));
                }
            }
        }
        catch (Exception ex)
        {
            Error = ex.Message;
            Initialized?.Invoke();
        }
        finally
        {
            Ready = false;
            if (pm != IntPtr.Zero) PM.projectm_destroy(pm);
            if (timer != IntPtr.Zero) Gl.CloseHandle(timer);
            Gl.wglMakeCurrent(IntPtr.Zero, IntPtr.Zero);
            if (ctx != IntPtr.Zero) Gl.wglDeleteContext(ctx);
            if (hdc != IntPtr.Zero) Gl.ReleaseDC(hwnd, hdc);
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void OnSwitchRequested(byte hardCut, void* user)
    {
        if (GCHandle.FromIntPtr((IntPtr)user).Target is VizSurface s)
        {
            bool hard = hardCut != 0;
            ThreadPool.QueueUserWorkItem(_ => s.PresetSwitchRequested?.Invoke(hard));
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void OnSwitchFailed(byte* filename, byte* message, void* user)
    {
        if (GCHandle.FromIntPtr((IntPtr)user).Target is VizSurface s)
        {
            string msg = message != null ? Marshal.PtrToStringUTF8((IntPtr)message) ?? "" : "";
            ThreadPool.QueueUserWorkItem(_ => s.PresetLoadFailed?.Invoke(msg));
        }
    }
}
