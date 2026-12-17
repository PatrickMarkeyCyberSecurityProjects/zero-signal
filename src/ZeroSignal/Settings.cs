using System.Text.Json;

namespace ZeroSignal;

public sealed class Settings
{
    public string Theme { get; set; } = "cyan";            // cyan | emerald | amber | crimson
    public string Design { get; set; } = "b";              // b = Monolith (selected); a = Tron Grid, c = Blade (the other prototypes)
    public bool AlwaysOnTop { get; set; }
    public int FpsLimit { get; set; } = 60;
    public bool AutoRotate { get; set; } = true;
    public int RotationSeconds { get; set; } = 45;
    public double TransitionSeconds { get; set; } = 3.0;
    public bool BeatCuts { get; set; }
    public bool FavoritesOnly { get; set; }
    public List<string> Favorites { get; set; } = new();
    public string? LastPreset { get; set; }
    public string Mode { get; set; } = "flow";
    public string Model { get; set; } = "sonnet";
    public int[]? Bounds { get; set; }
    public bool Maximized { get; set; }
    public List<string> CommandHistory { get; set; } = new();

    /// <summary>Optional profile name (--profile). A profile has its own settings, history, tool pipe and instance lock.</summary>
    public static string Profile { get; set; } = "";
    public static string Suffix => Profile.Length > 0 ? "-" + Profile : "";
    public static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ZeroSignal" + Suffix);
    private static string FilePath => Path.Combine(Dir, "settings.json");
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private System.Threading.Timer? _saveTimer;

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
        }
        catch { /* corrupt settings fall back to defaults */ }
        return new Settings();
    }

    /// <summary>Debounced save, so rapid changes (resizing, toggles) write once.</summary>
    public void SaveSoon()
    {
        _saveTimer ??= new System.Threading.Timer(_ => SaveNow());
        _saveTimer.Change(600, Timeout.Infinite);
    }

    public void SaveNow()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            lock (this) File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
        }
        catch { }
    }
}

/// <summary>Listening modes: they steer the AI's selections and the visualizer's pacing.</summary>
public sealed record ListeningMode(string Id, string Label, string Brief, int RotationSeconds, bool BeatCuts)
{
    public static readonly ListeningMode[] All =
    {
        new("focus",    "FOCUS",    "Deep work. Instrumental or minimal vocals, steady tempo, no jarring changes. Ambient, downtempo, minimal techno, modern classical, lo-fi.", 90, false),
        new("flow",     "FLOW",     "Balanced everyday listening. Familiar favourites mixed with adjacent discoveries, medium energy, smooth transitions.", 45, false),
        new("energy",   "ENERGY",   "High energy. Driving tempo, big dynamics: electronic, synthwave, drum and bass, rock, hip-hop bangers.", 25, true),
        new("chill",    "CHILL",    "Wind down. Warm, slow, spacious: ambient, soul, jazz, acoustic, chillwave.", 75, false),
        new("discover", "DISCOVER", "Exploration. Prioritise artists and tracks the listener probably has not heard; lean on adjacent scenes, deep cuts and new releases.", 40, false),
    };

    public static ListeningMode Get(string id) => All.FirstOrDefault(m => m.Id == id) ?? All[1];
}
