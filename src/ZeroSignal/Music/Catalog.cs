using System.Net.Http;
using System.Text.Json;

namespace ZeroSignal.Music;

public sealed record CatalogItem(string Kind, string Name, string Artist, string Album, string Genre, int Year, int DurationSec, string Url);

/// <summary>
/// Catalog lookup through Apple's public iTunes Search API. It needs no account or key, so
/// "play X" works even before the Apple Music API (MCP) sign-in is completed. Only the search
/// term is sent.
/// </summary>
public static class Catalog
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    public static async Task<List<CatalogItem>> SearchAsync(string term, string kind, int limit, string country = "us")
    {
        string entity = kind switch { "album" => "album", "artist" => "musicArtist", _ => "song" };
        string url = $"https://itunes.apple.com/search?media=music&entity={entity}&limit={Math.Clamp(limit, 1, 25)}&country={country}&term={Uri.EscapeDataString(term)}";
        using var resp = await Http.GetAsync(url);
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        var items = new List<CatalogItem>();
        foreach (var r in doc.RootElement.GetProperty("results").EnumerateArray())
        {
            string S(string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
            int year = DateTime.TryParse(S("releaseDate"), out var d) ? d.Year : 0;
            int dur = r.TryGetProperty("trackTimeMillis", out var ms) && ms.ValueKind == JsonValueKind.Number ? ms.GetInt32() / 1000 : 0;
            string link = entity switch { "album" => S("collectionViewUrl"), "musicArtist" => S("artistLinkUrl"), _ => S("trackViewUrl") };
            if (link.Length == 0) continue;
            int uo = link.IndexOf("&uo=", StringComparison.Ordinal);
            if (uo < 0) uo = link.IndexOf("?uo=", StringComparison.Ordinal);
            if (uo > 0) link = link[..uo];
            items.Add(new CatalogItem(kind is "album" or "artist" ? kind : "song",
                entity == "song" ? S("trackName") : entity == "album" ? S("collectionName") : S("artistName"),
                S("artistName"), entity == "musicArtist" ? "" : S("collectionName"), S("primaryGenreName"), year, dur, link));
        }
        return items;
    }
}
