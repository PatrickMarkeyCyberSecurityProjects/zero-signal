namespace ZeroSignal.Viz;

public sealed record Preset(int Index, string Name, string Category, string RelPath, string FullPath);

/// <summary>Index of the MilkDrop presets on disk, with shuffle, history, favourites and search.</summary>
public sealed class PresetLibrary
{
    private readonly List<Preset> _all = new();
    private readonly HashSet<string> _favorites;
    private readonly HashSet<int> _broken = new();
    private readonly List<int> _history = new();
    private int _historyPos = -1;
    private readonly Random _rng = new();
    private static readonly System.Text.RegularExpressions.Regex Crude = new(
        @"(?<![a-z])(fuck\w*|shit\w*|semen|cum|cumshot|porn\w*|cunt\w*|bitch\w*|cock|dick|pussy|tits|rape\w*|nigg\w*|faggot\w*|whore\w*|slut\w*|jizz\w*|orgasm\w*|sex|sexy|anus|anal|penis|vagina\w*|piss\w*)(?![a-z])",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    public IReadOnlyList<Preset> All => _all;
    public Preset? Current => _historyPos >= 0 ? _all[_history[_historyPos]] : null;
    public bool FavoritesOnly { get; set; }
    public int FavoriteCount => _favorites.Count;
    public IEnumerable<string> FavoritePaths => _favorites;

    public PresetLibrary(string root, IEnumerable<string> favorites)
    {
        _favorites = new HashSet<string>(favorites, StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(root)) return;
        foreach (string file in Directory.EnumerateFiles(root, "*.milk", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            string rel = Path.GetRelativePath(root, file);
            string[] parts = rel.Split(Path.DirectorySeparatorChar);
            // parts[0] is the pack folder; "! Transition" holds blend effects, not standalone presets.
            if (parts.Any(p => p.StartsWith('!')) || parts[0].Equals("textures", StringComparison.OrdinalIgnoreCase)) continue;
            // Preset names come from the community pack and are shown on screen; skip the few with crude titles.
            if (Crude.IsMatch(Path.GetFileNameWithoutExtension(file))) continue;
            string category = parts.Length > 2 ? string.Join(" / ", parts[1..^1]) : "General";
            _all.Add(new Preset(_all.Count, Path.GetFileNameWithoutExtension(file), category, rel, file));
        }
    }

    public bool IsFavorite(Preset p) => _favorites.Contains(p.RelPath);

    public bool ToggleFavorite(Preset p)
    {
        if (_favorites.Remove(p.RelPath)) return false;
        _favorites.Add(p.RelPath);
        return true;
    }

    public List<Preset> Favorites() => _all.Where(IsFavorite).ToList();

    public void MarkBroken(Preset p) => _broken.Add(p.Index);

    public Preset? Next()
    {
        if (_historyPos < _history.Count - 1) { _historyPos++; return Current; }
        List<Preset> pool = FavoritesOnly && _favorites.Count > 0 ? Favorites() : _all;
        var candidates = pool.Where(p => !_broken.Contains(p.Index) && p.Index != Current?.Index).ToList();
        if (candidates.Count == 0) return Current;
        return Push(candidates[_rng.Next(candidates.Count)]);
    }

    public Preset? Previous()
    {
        if (_historyPos > 0) _historyPos--;
        return Current;
    }

    public Preset Select(Preset p) => Push(p);

    private Preset Push(Preset p)
    {
        if (_historyPos < _history.Count - 1) _history.RemoveRange(_historyPos + 1, _history.Count - _historyPos - 1);
        _history.Add(p.Index);
        if (_history.Count > 200) _history.RemoveAt(0);
        _historyPos = _history.Count - 1;
        return p;
    }

    public List<Preset> Search(string query, int limit = 12)
    {
        string[] tokens = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0) return new List<Preset>();
        return _all.Where(p => !_broken.Contains(p.Index) && tokens.All(t =>
                p.Name.Contains(t, StringComparison.OrdinalIgnoreCase) || p.Category.Contains(t, StringComparison.OrdinalIgnoreCase)))
            .Take(limit).ToList();
    }
}
