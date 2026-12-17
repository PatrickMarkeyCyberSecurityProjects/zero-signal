using System.Diagnostics;

namespace ZeroSignal.Audio;

/// <summary>
/// Keeps a process-specific loopback attached to Apple Music. The Apple Music app renders its
/// sound from the helper process AMPLibraryAgent.exe (verified by probing), so that is the
/// preferred target; AppleMusic.exe is the fallback. No other application is ever captured.
/// </summary>
public sealed class AppleMusicAudio : IDisposable
{
    private static readonly string[] Targets = { "AMPLibraryAgent", "AppleMusic" };

    public AudioRing Ring { get; } = new();
    private ProcessLoopbackCapture? _capture;
    private readonly System.Threading.Timer _watch;
    private readonly object _gate = new();

    public string TargetName { get; private set; } = "";
    public int TargetPid { get; private set; }
    public string State { get; private set; } = "waiting";    // waiting | capturing | error
    public string? Error { get; private set; }
    public event Action? StateChanged;

    public AppleMusicAudio()
    {
        _watch = new System.Threading.Timer(_ => Check(), null, 0, 2000);
    }

    /// <summary>True when non-silent audio arrived within the last half second.</summary>
    public bool HasSignal => _capture != null && Environment.TickCount64 - _capture.LastSignalTick < 500;

    private void Check()
    {
        lock (_gate)
        {
            try
            {
                if (_capture != null)
                {
                    bool alive = IsAlive(_capture.ProcessId);
                    if (alive && _capture.Error == null) { Set("capturing", null); return; }
                    string? err = _capture.Error;
                    _capture.Dispose();
                    _capture = null;
                    if (alive && err != null) { Set("error", err); return; }
                }
                foreach (string name in Targets)
                {
                    var procs = Process.GetProcessesByName(name);
                    int pid = procs.Length > 0 ? procs[0].Id : 0;
                    foreach (var p in procs) p.Dispose();
                    if (pid == 0) continue;
                    TargetName = name;
                    TargetPid = pid;
                    _capture = new ProcessLoopbackCapture(pid, Ring.Write);
                    _capture.Start();
                    Set("capturing", null);
                    return;
                }
                TargetName = ""; TargetPid = 0;
                Set("waiting", null);
            }
            catch (Exception ex) { Set("error", ex.Message); }
        }
    }

    private static bool IsAlive(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return !p.HasExited; }
        catch { return false; }
    }

    private void Set(string state, string? error)
    {
        if (State == state && Error == error) return;
        State = state; Error = error;
        StateChanged?.Invoke();
    }

    public void Dispose()
    {
        _watch.Dispose();
        lock (_gate) { _capture?.Dispose(); _capture = null; }
    }
}
