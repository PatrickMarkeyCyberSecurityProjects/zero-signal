using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Automation;

namespace ZeroSignal.Music;

public enum PlayIntent { Play, Next, Append }

public sealed record UiResult(bool Ok, string Detail);

/// <summary>
/// Drives the official Apple Music app for Windows the way a person (or a screen reader) would:
/// it opens content with the app's own music:// links and presses the app's own buttons through
/// Windows UI Automation. Playback, decryption and queueing all stay inside Apple Music.
/// Menu labels are matched in English.
/// </summary>
public static class AppleMusicUi
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static string? _lastPath;
    private static string? _lastSignature;

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int cmd);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    private static IntPtr Hwnd(AutomationElement? win)
    {
        try { return win != null ? new IntPtr(win.Current.NativeWindowHandle) : IntPtr.Zero; } catch { return IntPtr.Zero; }
    }

    /// <summary>
    /// Opening a link makes Apple Music jump in front. Put things back: focus returns to the window
    /// the listener was using, and Apple Music goes back to minimised or behind, as it was.
    /// </summary>
    private static void RestoreWindows(IntPtr userWindow, IntPtr appleMusic, bool wasMinimized)
    {
        if (appleMusic == IntPtr.Zero) return;
        Refocus(userWindow);
        if (wasMinimized) ShowWindow(appleMusic, 7);                                     // SW_SHOWMINNOACTIVE
        else SetWindowPos(appleMusic, new IntPtr(1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);   // HWND_BOTTOM, no move/size/activate
    }

    [DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hwnd);

    private static bool Refocus(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) return false;
        if (GetForegroundWindow() == hwnd) return true;
        SetForegroundWindow(hwnd);
        if (GetForegroundWindow() == hwnd) return true;
        // Windows only lets a process hand focus over right after it received input. A bare Alt
        // press and release satisfies that rule without typing anything anywhere.
        keybd_event(0x12, 0, 0, UIntPtr.Zero);
        SetForegroundWindow(hwnd);
        keybd_event(0x12, 0, 0x0002, UIntPtr.Zero);
        return GetForegroundWindow() == hwnd;
    }

    // The window the listener was actually using. During a multi-track queue Apple Music itself is
    // briefly the foreground window between steps, so the original window is remembered across them.
    private static IntPtr _userWindow;
    private static long _lastOpTick;

    public static bool IsAllowedUrl(string url, out string deepLink)
    {
        deepLink = "";
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return false;
        if (u.Scheme is not ("https" or "music" or "musics")) return false;
        if (!u.Host.Equals("music.apple.com", StringComparison.OrdinalIgnoreCase)) return false;
        deepLink = "music://music.apple.com" + u.PathAndQuery;
        return true;
    }

    private static AutomationElement? Window()
    {
        int? pid = AppleMusicSession.FindProcessId();
        if (pid == null) return null;
        return AutomationElement.RootElement.FindFirst(TreeScope.Children,
            new PropertyCondition(AutomationElement.ProcessIdProperty, pid.Value));
    }

    private static AutomationElement? ById(AutomationElement root, string id) =>
        root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, id));

    private static bool Invoke(AutomationElement? el)
    {
        if (el == null) return false;
        try
        {
            if (!el.Current.IsEnabled) return false;
            if (el.TryGetCurrentPattern(InvokePattern.Pattern, out object p)) { ((InvokePattern)p).Invoke(); return true; }
            if (el.TryGetCurrentPattern(TogglePattern.Pattern, out object t)) { ((TogglePattern)t).Toggle(); return true; }
        }
        catch { }
        return false;
    }

    /// <summary>A cheap fingerprint of the page currently shown, used to tell when navigation has finished.</summary>
    private static string Signature(AutomationElement win)
    {
        try
        {
            foreach (string id in new[] { "AlbumDetailHeaderLockupContent", "PlaylistDetailHeaderLockupContent" })
            {
                var h = ById(win, id);
                if (h != null) return id + ":" + h.Current.Name;
            }
            var rows = win.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem));
            return "rows:" + rows.Count + ":" + string.Join("|", rows.Cast<AutomationElement>().Skip(20).Take(4).Select(r => r.Current.Name));
        }
        catch { return ""; }
    }

    /// <summary>Opens a music.apple.com link in the Apple Music app and plays or queues it.</summary>
    public static async Task<UiResult> OpenAsync(string url, string? trackTitle, PlayIntent intent)
    {
        if (!IsAllowedUrl(url, out string deep)) return new UiResult(false, "Only music.apple.com links can be opened.");
        await Gate.WaitAsync();
        try { return await Task.Run(() => Open(deep, trackTitle, intent)); }
        catch (Exception ex) { return new UiResult(false, "Apple Music automation failed: " + ex.Message); }
        finally { Gate.Release(); }
    }

    private static UiResult Open(string deep, string? trackTitle, PlayIntent intent)
    {
        string path = new Uri(deep).AbsolutePath;
        var win = Window();
        string before = win != null ? Signature(win) : "";
        bool samePage = win != null && path == _lastPath && before.Length > 0 && before == _lastSignature;

        IntPtr foreground = GetForegroundWindow(), apple = Hwnd(win);
        bool wasMinimized = apple != IntPtr.Zero && IsIconic(apple);
        bool appleInFront = apple != IntPtr.Zero && apple == foreground;
        bool chained = appleInFront && _userWindow != IntPtr.Zero && Environment.TickCount64 - _lastOpTick < 5000;
        // If the listener is genuinely working in Apple Music, leave its window exactly where it is.
        bool wasForeground = appleInFront && !chained;
        if (chained) foreground = _userWindow; else if (!appleInFront) _userWindow = foreground;
        try
        {
            if (!samePage)
            {
                Process.Start(new ProcessStartInfo(deep) { UseShellExecute = true })?.Dispose();
                var sw = Stopwatch.StartNew();
                bool refocused = false;
                string after = before;
                while (sw.ElapsedMilliseconds < 15000)
                {
                    Thread.Sleep(250);
                    // Hand keyboard focus straight back; the window itself is put away once the action is done
                    // (a minimised window stops exposing its controls, so it has to stay open until then).
                    if (!refocused && !wasForeground && sw.ElapsedMilliseconds > 350 && GetForegroundWindow() != foreground)
                        refocused = Refocus(foreground);
                    win ??= Window();
                    if (win == null) continue;
                    if (apple == IntPtr.Zero) apple = Hwnd(win);
                    after = Signature(win);
                    if (after.Length > 0 && after != before && ById(win, "PlayButtonElement") != null) break;
                    if (before.Length > 0 && sw.ElapsedMilliseconds > 6000) break;     // same page re-opened, or nothing changed
                }
                if (win == null) return new UiResult(false, "The Apple Music app did not open.");
                Thread.Sleep(350);                                                    // let the track list finish populating
                _lastPath = path;
                _lastSignature = Signature(win);
            }
            return Act(win!, trackTitle, intent);
        }
        finally
        {
            if (!wasForeground) RestoreWindows(foreground, apple, wasMinimized);
            _lastOpTick = Environment.TickCount64;
        }
    }

    private static UiResult Act(AutomationElement win, string? trackTitle, PlayIntent intent)
    {

        if (!string.IsNullOrWhiteSpace(trackTitle))
        {
            var row = FindTrackRow(win, trackTitle);
            if (row != null)
            {
                var more = row.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.NameProperty, "More"));
                if (Invoke(more))
                {
                    AutomationElement? item = null;
                    var sw = Stopwatch.StartNew();
                    while (item == null && sw.ElapsedMilliseconds < 2500)
                    {
                        Thread.Sleep(150);
                        item = MenuItems().FirstOrDefault(m => intent switch
                        {
                            PlayIntent.Next => m.Current.Name == "Play Next",
                            PlayIntent.Append => m.Current.Name == "Add to Queue",
                            _ => m.Current.Name.StartsWith("Play \u201C") || m.Current.Name.StartsWith("Play \""),
                        });
                    }
                    if (Invoke(item))
                        return new UiResult(true, intent switch
                        {
                            PlayIntent.Next => $"queued next: {trackTitle}",
                            PlayIntent.Append => $"added to queue: {trackTitle}",
                            _ => $"playing: {trackTitle}",
                        });
                    return new UiResult(false, "The track menu did not offer the expected action (Apple Music UI may not be in English).");
                }
            }
            if (intent != PlayIntent.Play) return new UiResult(false, $"Could not find the track \"{trackTitle}\" on the page to queue it.");
        }

        if (intent != PlayIntent.Play) return new UiResult(false, "Queueing needs a specific song; albums and playlists can only be played.");
        if (Invoke(ById(win, "PlayButtonElement"))) return new UiResult(true, trackTitle != null ? "playing from the start of the album (track row not found)" : "playing");
        return new UiResult(false, "No Play button was found on the opened page.");
    }

    private static AutomationElement? FindTrackRow(AutomationElement win, string title)
    {
        var rows = win.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem));
        string wanted = Normalize(title);
        AutomationElement? loose = null;
        foreach (AutomationElement row in rows)
        {
            string name = row.Current.Name;
            var m = Regex.Match(name, @"^Track \d+ (.+?) (\d+ (hour|minute|second)s?,? ?)+$");
            if (!m.Success) continue;
            string rowTitle = Normalize(m.Groups[1].Value);
            if (rowTitle == wanted) return row;
            if (loose == null && (rowTitle.StartsWith(wanted) || wanted.StartsWith(rowTitle))) loose = row;
        }
        return loose;
    }

    private static string Normalize(string s) =>
        Regex.Replace(s.ToLowerInvariant().Replace('\u2019', '\''), @"\s+", " ").Trim();

    private static IEnumerable<AutomationElement> MenuItems()
    {
        int? pid = AppleMusicSession.FindProcessId();
        if (pid == null) yield break;
        var windows = AutomationElement.RootElement.FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ProcessIdProperty, pid.Value));
        foreach (AutomationElement w in windows)
            foreach (AutomationElement m in w.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem)))
                yield return m;
    }

    /// <summary>Transport fallback for when Apple Music has not registered a media session yet.</summary>
    public static Task<bool> TransportAsync(string action) => Task.Run(() =>
    {
        var win = Window();
        if (win == null) return false;
        string id = action switch
        {
            "next" => "TransportControl_SkipForward",
            "previous" => "TransportControl_SkipBack",
            "shuffle" => "ShuffleButton",
            "repeat" => "RepeatButton",
            _ => "TransportControl_PlayPauseStop",
        };
        var el = ById(win, id);
        if (el == null) return false;
        if (action is "play" or "pause")
        {
            string name = el.Current.Name;
            if (action == "play" && name != "Play") return name == "Pause";
            if (action == "pause" && name != "Pause") return true;
        }
        return Invoke(el);
    });

    /// <summary>Seeks through the app's own scrubber (the media session does not expose seeking).</summary>
    public static Task<bool> SeekAsync(double fraction) => Task.Run(() =>
    {
        var win = Window();
        var slider = win != null ? ById(win, "LCDScrubber") : null;
        if (slider == null || !slider.TryGetCurrentPattern(RangeValuePattern.Pattern, out object p)) return false;
        var range = (RangeValuePattern)p;
        try
        {
            double min = range.Current.Minimum, max = range.Current.Maximum;
            range.SetValue(min + (max - min) * Math.Clamp(fraction, 0, 1));
            return true;
        }
        catch { return false; }
    });

    /// <summary>Reads shuffle and repeat state from the app's toggle buttons.</summary>
    public static (bool? shuffle, string? repeat) ReadModes()
    {
        try
        {
            var win = Window();
            if (win == null) return (null, null);
            bool? shuffle = null; string? repeat = null;
            var s = ById(win, "ShuffleButton");
            if (s != null && s.TryGetCurrentPattern(TogglePattern.Pattern, out object t)) shuffle = ((TogglePattern)t).Current.ToggleState == ToggleState.On;
            var r = ById(win, "RepeatButton");
            if (r != null)
            {
                string n = r.Current.Name;
                repeat = n.Contains("One", StringComparison.OrdinalIgnoreCase) ? "one" : n.StartsWith("Do Not", StringComparison.OrdinalIgnoreCase) ? "off" : "all";
            }
            return (shuffle, repeat);
        }
        catch { return (null, null); }
    }
}
