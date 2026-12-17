using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using ZeroSignal.Audio;
using ZeroSignal.Viz;

namespace ZeroSignal;

public sealed record LaunchOptions(string? Design, string? Theme, string? ShotFile, int ShotDelayMs, string? BenchFile, int BenchSeconds, int[]? Bounds, bool Dev,
    string[] Commands, string? LogFile, int ExitAfterMs);

/// <summary>
/// The window: a frameless, resizable shell whose interface is HTML in WebView2, with the
/// projectM OpenGL surface placed as a native child window over the centre viewport.
/// </summary>
public sealed class MainForm : Form
{
    private const int TopGrip = 3;      // strip above the web view so the top edge can still be resized
    private readonly Settings _settings;
    private readonly LaunchOptions _opts;
    private readonly WebView2 _web = new();
    private readonly VizSurface _viz = new();
    private readonly AppCore _core;
    private readonly SpectrumFrame _frame = new();
    private readonly System.Windows.Forms.Timer _audioTimer = new() { Interval = 33 };
    private readonly System.Windows.Forms.Timer _slowTimer = new() { Interval = 1000 };
    private readonly StringBuilder _sb = new(512);
    private Telemetry? _telemetry;
    private List<int> _pids = new();
    private bool _uiReady, _sentSilence, _vizPlaced;
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private readonly List<TelemetrySample> _bench = new();
    private readonly List<float> _benchFps = new();
    private readonly Stopwatch _uptime = Stopwatch.StartNew();

    public MainForm(Settings settings, LaunchOptions opts)
    {
        _settings = settings;
        _opts = opts;
        if (opts.Design != null) settings.Design = opts.Design;
        if (opts.Theme != null) settings.Theme = opts.Theme;

        Text = "ZERO//SIGNAL";
        BackColor = Color.Black;
        MinimumSize = new Size(760, 480);
        StartPosition = FormStartPosition.Manual;
        var area = Screen.PrimaryScreen!.WorkingArea;
        var b = opts.Bounds ?? settings.Bounds;
        Bounds = b is { Length: 4 } && b[2] >= 760 && b[3] >= 480 && Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(new Rectangle(b[0], b[1], b[2], b[3])))
            ? new Rectangle(b[0], b[1], b[2], b[3])
            : new Rectangle(area.Right - 1320, area.Top + 60, 1280, 760);
        TopMost = settings.AlwaysOnTop;
        try { Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!); } catch { }

        _web.DefaultBackgroundColor = Color.Black;
        _web.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
        _web.SetBounds(0, TopGrip, ClientSize.Width, ClientSize.Height - TopGrip);
        _viz.SetBounds(0, 0, 1, 1);
        _viz.Visible = false;
        _viz.DoubleClick += (_, _) => _core!.NextPreset();
        Controls.Add(_viz);
        Controls.Add(_web);
        _viz.BringToFront();

        _core = new AppCore(settings, _viz)
        {
            Post = PostObject,
            TermTap = Log,
            HostSet = (k, v) => BeginInvoke(() => { if (k == "top") TopMost = v == "on"; }),
        };
        _audioTimer.Tick += (_, _) => PushAudio();
        _slowTimer.Tick += (_, _) => PushTelemetry();
        Shown += async (_, _) => await InitAsync();
    }

    // ------------------------------------------------------------------ frameless window plumbing

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int dark = 1, square = 1, border = 0x00221A10;     // COLORREF BGR: deep navy edge
        DwmSetWindowAttribute(Handle, 20, ref dark, 4);     // DWMWA_USE_IMMERSIVE_DARK_MODE
        DwmSetWindowAttribute(Handle, 33, ref square, 4);   // DWMWA_WINDOW_CORNER_PREFERENCE = do not round
        DwmSetWindowAttribute(Handle, 34, ref border, 4);   // DWMWA_BORDER_COLOR
    }

    protected override void WndProc(ref Message m)
    {
        const int WM_NCCALCSIZE = 0x83, WM_NCHITTEST = 0x84;
        if (m.Msg == WM_NCCALCSIZE && m.WParam != IntPtr.Zero)
        {
            // Keep the standard resize borders but remove the caption: the page draws its own title bar.
            var before = Marshal.PtrToStructure<RECT>(m.LParam);
            base.WndProc(ref m);
            var after = Marshal.PtrToStructure<RECT>(m.LParam);
            after.Top = WindowState == FormWindowState.Maximized
                ? before.Top + GetSystemMetrics(33) + GetSystemMetrics(92)     // SM_CYSIZEFRAME + SM_CXPADDEDBORDER
                : before.Top;
            Marshal.StructureToPtr(after, m.LParam, false);
            m.Result = IntPtr.Zero;
            return;
        }
        if (m.Msg == WM_NCHITTEST)
        {
            base.WndProc(ref m);
            if (m.Result == (IntPtr)1 && WindowState == FormWindowState.Normal)     // HTCLIENT inside the top grip
            {
                var p = PointToClient(new Point((short)(m.LParam.ToInt64() & 0xFFFF), (short)((m.LParam.ToInt64() >> 16) & 0xFFFF)));
                if (p.Y < TopGrip) m.Result = (IntPtr)(p.X < 12 ? 13 : p.X > ClientSize.Width - 12 ? 14 : 12);   // HTTOPLEFT / HTTOPRIGHT / HTTOP
            }
            return;
        }
        base.WndProc(ref m);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        _viz.RenderEnabled = WindowState != FormWindowState.Minimized && _vizPlaced;
        if (WindowState == FormWindowState.Normal && _uiReady) { _settings.Bounds = new[] { Left, Top, Width, Height }; _settings.SaveSoon(); }
        if (_uiReady) PostObject(new { t = "win", maximized = WindowState == FormWindowState.Maximized });
    }

    protected override void OnMove(EventArgs e)
    {
        base.OnMove(e);
        if (WindowState == FormWindowState.Normal && _uiReady) { _settings.Bounds = new[] { Left, Top, Width, Height }; _settings.SaveSoon(); }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _audioTimer.Stop(); _slowTimer.Stop();
        _settings.Maximized = WindowState == FormWindowState.Maximized;
        _viz.Shutdown();
        _core.Dispose();
        base.OnFormClosing(e);
    }

    // ------------------------------------------------------------------ web view

    private async Task InitAsync()
    {
        try
        {
            string userData = Path.Combine(Settings.Dir, "webview");
            var envOptions = new CoreWebView2EnvironmentOptions("--disable-features=msSmartScreenProtection,msEdgeTranslate --disable-background-networking");
            var env = await CoreWebView2Environment.CreateAsync(null, userData, envOptions);
            await _web.EnsureCoreWebView2Async(env);
            var core = _web.CoreWebView2;
            core.Settings.AreDevToolsEnabled = _opts.Dev;
            core.Settings.AreDefaultContextMenusEnabled = _opts.Dev;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = _opts.Dev;
            core.Settings.IsPasswordAutosaveEnabled = false;
            core.Settings.IsGeneralAutofillEnabled = false;
            core.SetVirtualHostNameToFolderMapping("zerosignal.app", Path.Combine(AppContext.BaseDirectory, "ui"), CoreWebView2HostResourceAccessKind.Allow);
            core.WebMessageReceived += OnWebMessage;
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.NavigationStarting += (_, e) => { if (!e.Uri.StartsWith("https://zerosignal.app/")) e.Cancel = true; };

            _telemetry = new Telemetry(() => _pids);
            RefreshPids(env);
            env.ProcessInfosChanged += (_, _) => RefreshPids(env);

            _viz.Start(_core.Audio.Ring, Path.Combine(_core.PresetRoot, "textures", "textures"));
            core.Navigate("https://zerosignal.app/index.html");
            await _core.StartAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "ZERO//SIGNAL could not start its interface (WebView2 runtime required).\n\n" + ex.Message, "ZERO//SIGNAL", MessageBoxButtons.OK, MessageBoxIcon.Error);
            Close();
        }
    }

    private void RefreshPids(CoreWebView2Environment env)
    {
        var pids = new List<int> { Environment.ProcessId };
        try { pids.AddRange(env.GetProcessInfos().Select(p => p.ProcessId)); } catch { }
        _pids = pids.Distinct().ToList();
    }

    private void PostObject(object message)
    {
        if (IsDisposed) return;
        string json = JsonSerializer.Serialize(message, Json);
        if (InvokeRequired) { try { BeginInvoke(() => PostJson(json)); } catch { } }
        else PostJson(json);
    }

    private void PostJson(string json)
    {
        if (!_uiReady || _web.CoreWebView2 == null) return;
        try { _web.CoreWebView2.PostWebMessageAsJson(json); } catch { }
    }

    private void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        JsonElement m;
        try { m = JsonDocument.Parse(e.WebMessageAsJson).RootElement; } catch { return; }
        string S(string k) => m.TryGetProperty(k, out var v) ? v.ValueKind == JsonValueKind.String ? v.GetString()! : v.ToString() : "";
        double D(string k) => m.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
        switch (S("t"))
        {
            case "ready":
                _uiReady = true;
                PostObject(new { t = "init", history = _settings.CommandHistory, maximized = WindowState == FormWindowState.Maximized, version = "1.0.0" });
                PostObject(_core.SettingsMessage());
                PostObject(_core.StatusMessage());
                PostObject(_core.NowPlayingMessage());
                PostObject(_core.ArtMessage());
                PostObject(_core.PresetMessage());
                PostObject(_core.FavoritesMessage());
                _audioTimer.Start(); _slowTimer.Start();
                if (_opts.ShotFile != null) _ = ShotLaterAsync();
                if (_opts.Commands.Length > 0 || _opts.ExitAfterMs > 0) _ = RunScriptAsync();
                break;
            case "vizRect":
                PlaceViz(D("x"), D("y"), D("w"), D("h"), D("dpr"));
                break;
            case "cmd": _ = _core.HandleCommandAsync(S("text")); break;
            case "transport": _ = _core.TransportAsync(S("a")); break;
            case "seek": _ = _core.SeekAsync(D("f")); break;
            case "mode": _core.SetMode(S("m")); break;
            case "set": _core.Set(S("k"), S("v")); break;
            case "preset":
                switch (S("a"))
                {
                    case "next": _core.NextPreset(); break;
                    case "prev": _core.PreviousPreset(); break;
                    case "fav": _core.ToggleFavorite(); break;
                    case "select":
                        var p = _core.Presets.All.FirstOrDefault(x => x.RelPath == S("path"));
                        if (p != null) _core.SelectPreset(p);
                        break;
                }
                break;
            case "win":
                switch (S("a"))
                {
                    case "min": WindowState = FormWindowState.Minimized; break;
                    case "max": WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized; break;
                    case "close": Close(); break;
                    case "drag":
                        ReleaseCapture();
                        SendMessage(Handle, 0xA1 /* WM_NCLBUTTONDOWN */, (IntPtr)2 /* HTCAPTION */, IntPtr.Zero);
                        break;
                }
                break;
        }
    }

    private void PlaceViz(double x, double y, double w, double h, double dpr)
    {
        if (dpr <= 0) dpr = 1;
        var r = new Rectangle((int)Math.Round(x * dpr), TopGrip + (int)Math.Round(y * dpr), (int)Math.Round(w * dpr), (int)Math.Round(h * dpr));
        bool show = r.Width >= 16 && r.Height >= 16;
        if (show && _viz.Bounds != r) _viz.Bounds = r;
        if (_viz.Visible != show) _viz.Visible = show;
        _vizPlaced = show;
        _viz.RenderEnabled = show && WindowState != FormWindowState.Minimized;
    }

    // ------------------------------------------------------------------ periodic pushes

    private void PushAudio()
    {
        if (!_uiReady || WindowState == FormWindowState.Minimized) return;
        _core.Analyzer.Analyze(_frame);
        if (!_frame.Signal)
        {
            if (_sentSilence) return;          // one "silent" frame, then nothing until real audio returns
            _sentSilence = true;
        }
        else _sentSilence = false;

        _sb.Clear();
        _sb.Append("{\"t\":\"au\",\"s\":").Append(_frame.Signal ? 1 : 0).Append(",\"b\":[");
        for (int i = 0; i < _frame.Bands.Length; i++) { if (i > 0) _sb.Append(','); _sb.Append(_frame.Bands[i]); }
        _sb.Append("],\"l\":").Append(F(_frame.PeakL)).Append(",\"r\":").Append(F(_frame.PeakR))
           .Append(",\"rms\":").Append(F(_frame.Rms))
           .Append(",\"x\":[").Append(F(_frame.Bass)).Append(',').Append(F(_frame.Mid)).Append(',').Append(F(_frame.Treble)).Append(']')
           .Append(",\"c\":").Append((int)_frame.CentroidHz).Append(",\"p\":").Append((int)_frame.PeakHz).Append('}');
        PostJson(_sb.ToString());

        static string F(float v) => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
    }

    private void PushTelemetry()
    {
        if (!_uiReady || _telemetry == null) return;
        var s = _telemetry.Sample();
        if (_opts.BenchFile != null && _uptime.Elapsed.TotalSeconds > 8) { _bench.Add(s); _benchFps.Add(_viz.MeasuredFps); }
        if (WindowState != FormWindowState.Minimized)
            PostObject(new
            {
                t = "tm", fps = Math.Round(_viz.MeasuredFps, 1), ms = Math.Round(_viz.FrameMs, 2), cpu = Math.Round(s.CpuPercent, 1),
                mem = Math.Round(s.MemoryMb), gpu = Math.Round(s.GpuPercent, 1), standby = _viz.Standby, limit = _settings.FpsLimit,
                sig = _core.Audio.HasSignal,
            });
        if (_opts.BenchFile != null && _bench.Count >= _opts.BenchSeconds) FinishBench();
    }

    // ------------------------------------------------------------------ test hooks (screenshots and benchmarks)

    /// <summary>Test hook: runs --cmd arguments through the terminal in order, then optionally exits.</summary>
    private async Task RunScriptAsync()
    {
        await Task.Delay(5000);
        foreach (string cmd in _opts.Commands)
        {
            if (cmd.StartsWith("wait ") && int.TryParse(cmd[5..], out int ms)) { await Task.Delay(ms); continue; }
            if (cmd.StartsWith("shot ")) { await CaptureAsync(cmd[5..].Trim()); continue; }
            if (cmd.StartsWith("record "))      // record <frames> <intervalMs> <folder>: runs alongside the next commands
            {
                string[] r = cmd.Split(' ', 4);
                if (r.Length == 4 && int.TryParse(r[1], out int frames) && int.TryParse(r[2], out int interval)) _ = RecordAsync(frames, interval, r[3].Trim());
                continue;
            }
            Log("user", cmd);
            PostObject(new { t = "term", k = "user", s = cmd });
            await _core.HandleCommandAsync(cmd);
        }
        if (_opts.ExitAfterMs > 0) { await Task.Delay(_opts.ExitAfterMs); Close(); }
    }

    private void Log(string kind, string text)
    {
        if (_opts.LogFile == null) return;
        try { lock (_bench) File.AppendAllText(_opts.LogFile, $"[{DateTime.Now:HH:mm:ss}] {kind,-4} {text}\n"); } catch { }
    }

    private async Task ShotLaterAsync()
    {
        await Task.Delay(_opts.ShotDelayMs);
        await CaptureAsync(_opts.ShotFile!);
        if (_opts.BenchFile == null && _opts.Commands.Length == 0 && _opts.ExitAfterMs == 0) Close();
    }

    /// <summary>Test hook: a frame sequence of this window only (same PrintWindow path as CaptureAsync).</summary>
    private async Task RecordAsync(int frames, int intervalMs, string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            var clock = Stopwatch.StartNew();
            for (int i = 0; i < frames && !IsDisposed; i++)
            {
                var bmp = new Bitmap(Width, Height);
                using (var g = Graphics.FromImage(bmp))
                {
                    IntPtr hdc = g.GetHdc();
                    try { PrintWindow(Handle, hdc, 0x2); }
                    finally { g.ReleaseHdc(hdc); }
                }
                string file = Path.Combine(folder, $"f{i:000}.png");
                _ = Task.Run(() => { try { bmp.Save(file, ImageFormat.Png); } finally { bmp.Dispose(); } });
                long wait = (i + 1L) * intervalMs - clock.ElapsedMilliseconds;
                if (wait > 0) await Task.Delay((int)wait);
            }
        }
        catch { }
    }

    private async Task CaptureAsync(string file)
    {
        // Captures this window's own pixels through the compositor (PrintWindow), never the screen,
        // so a capture can not include any other application even if this window is covered.
        try
        {
            await Task.Delay(200);
            using var bmp = new Bitmap(Width, Height);
            using (var g = Graphics.FromImage(bmp))
            {
                IntPtr hdc = g.GetHdc();
                try { PrintWindow(Handle, hdc, 0x2 /* PW_RENDERFULLCONTENT */); }
                finally { g.ReleaseHdc(hdc); }
            }
            bmp.Save(file, ImageFormat.Png);
        }
        catch { }
    }

    private void FinishBench()
    {
        var gpu = _bench.Where(b => b.GpuPercent >= 0).Select(b => b.GpuPercent).DefaultIfEmpty(-1).Average();
        File.WriteAllText(_opts.BenchFile!, JsonSerializer.Serialize(new
        {
            design = _settings.Design, seconds = _bench.Count, window = $"{Width}x{Height}", viz = $"{_viz.Width}x{_viz.Height}",
            fps_limit = _settings.FpsLimit, fps_avg = Math.Round(_benchFps.Average(), 1), frame_ms = Math.Round(_viz.FrameMs, 2),
            cpu_avg = Math.Round(_bench.Average(b => b.CpuPercent), 2), cpu_max = Math.Round(_bench.Max(b => b.CpuPercent), 2),
            mem_mb_avg = Math.Round(_bench.Average(b => b.MemoryMb)), gpu_avg = Math.Round(gpu, 1),
            signal = _core.Audio.HasSignal, standby = _viz.Standby, processes = _pids.Count,
        }));
        Close();
    }
}
