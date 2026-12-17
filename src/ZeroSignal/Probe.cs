using System.Text;
using ZeroSignal.Audio;
using ZeroSignal.Music;

namespace ZeroSignal;

/// <summary>
/// Headless integration checks: `ZeroSignal.exe --probe out.txt [--play]`.
/// Reports what the Apple Music media session exposes and whether per-process loopback
/// delivers real (non-silent) audio. With --play it starts playback if paused, measures,
/// and then restores the paused state. No audio is stored; only level statistics are written.
/// </summary>
internal static class Probe
{
    public static async Task<int> RunAsync(string outFile, bool allowPlay)
    {
        var log = new StringBuilder();
        void W(string s) { log.AppendLine(s); }
        try
        {
            int? pid = AppleMusicSession.FindProcessId();
            W($"apple_music_pid: {pid?.ToString() ?? "not running"}");

            using var session = new AppleMusicSession();
            await session.StartAsync();
            var np = session.Current;
            W($"all_media_sessions: [{string.Join(", ", session.SessionIds())}]");
            W($"session_connected: {np.Connected}");
            W($"status: {np.Status}");
            W($"title: {np.Title}");
            W($"artist: {np.Artist}");
            W($"album: {np.Album}");
            W($"position/duration: {np.PositionSec:F1} / {np.DurationSec:F1}");
            W($"controls: next={np.CanNext} prev={np.CanPrevious} seek={np.CanSeek} shuffle={np.Shuffle} repeat={np.Repeat}");
            W($"artwork_bytes: {session.Artwork?.Length ?? 0}");

            if (pid == null) { W("loopback: skipped (Apple Music is not running)"); return 0; }

            double sumSq = 0; long count = 0; float peak = 0; object gate = new();
            using var cap = new ProcessLoopbackCapture(pid.Value, (samples, frames) =>
            {
                double s = 0; float p = 0;
                for (int i = 0; i < samples.Length; i++) { float v = samples[i]; s += v * v; float a = Math.Abs(v); if (a > p) p = a; }
                lock (gate) { sumSq += s; count += samples.Length; if (p > peak) peak = p; }
            });
            cap.Start();
            await Task.Delay(600);
            W($"loopback_started: {cap.IsRunning}  error: {cap.Error ?? "none"}");

            bool startedPlayback = false;
            if (allowPlay && np.Connected && np.Status != "playing")
            {
                startedPlayback = await session.CommandAsync("play");
                W($"sent_play: {startedPlayback}");
                await Task.Delay(1500);
            }
            lock (gate) { sumSq = 0; count = 0; peak = 0; }
            await Task.Delay(3000);
            double rms; float pk; long n;
            lock (gate) { n = count; rms = count > 0 ? Math.Sqrt(sumSq / count) : 0; pk = peak; }
            await session.RefreshAsync(false);
            W($"status_during_measure: {session.Current.Status}");
            W($"loopback_frames_3s: {n / 2}  (expected about {ProcessLoopbackCapture.SampleRate * 3} while playing)");
            W($"loopback_rms: {rms:F5}  peak: {pk:F5}");
            W($"loopback_verdict: {(pk > 0.001f ? "REAL AUDIO RECEIVED" : n > 0 ? "packets received but silent" : "no packets (nothing rendering)")}");

            // Which processes own audio sessions right now, and does a loopback on each one carry signal?
            var peaks = new Dictionary<(int pid, string name, int state, string dev), float>();
            for (int i = 0; i < 10; i++)
            {
                foreach (var s in AudioSessions.Snapshot())
                {
                    var key = (s.ProcessId, s.ProcessName, s.State, s.Device);
                    peaks[key] = Math.Max(peaks.GetValueOrDefault(key), s.Peak);
                }
                await Task.Delay(100);
            }
            foreach (var kv in peaks.OrderByDescending(k => k.Value))
                W($"audio_session: pid={kv.Key.pid} {kv.Key.name} state={kv.Key.state} device=..{kv.Key.dev} meter_peak={kv.Value:F4}");
            foreach (int candidate in peaks.Keys.Where(k => k.state == 1 && k.pid != 0).Select(k => k.pid).Distinct())
            {
                float cpeak = 0;
                using var c2 = new ProcessLoopbackCapture(candidate, (samples, frames) =>
                {
                    float p = 0;
                    for (int i = 0; i < samples.Length; i++) { float a = Math.Abs(samples[i]); if (a > p) p = a; }
                    if (p > cpeak) cpeak = p;
                });
                c2.Start();
                await Task.Delay(1500);
                W($"loopback_by_pid: pid={candidate} frames={c2.FramesCaptured} peak={cpeak:F5} error={c2.Error ?? "none"}");
            }

            if (startedPlayback)
            {
                bool paused = await session.CommandAsync("pause");
                W($"restored_pause: {paused}");
            }
            return 0;
        }
        catch (Exception ex)
        {
            W("probe_error: " + ex);
            return 1;
        }
        finally
        {
            File.WriteAllText(outFile, log.ToString());
        }
    }
}
