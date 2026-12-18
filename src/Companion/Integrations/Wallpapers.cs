using System.Text.Json;
using System.Text.RegularExpressions;
using Companion.Core;
using Microsoft.Win32;

namespace Companion.Integrations;

/// <summary>
/// Wallpaper Engine wallpapers from the user's Steam Workshop folders, for the deck background.
/// Video wallpapers play as video; scene and web wallpapers can't be rendered outside Wallpaper Engine, so
/// their (often animated) preview image is used instead, and the list says so. Read-only: nothing is changed.
/// </summary>
public sealed class Wallpapers
{
    public sealed record Item(string Id, string Title, string Type, string? File, string Preview, bool Plays, string Folder);
    private List<Item>? _items; private DateTime _at;

    public static IEnumerable<string> SteamLibraries()
    {
        var steam = (Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam")?.GetValue("SteamPath") as string)?.Replace('/', '\\'); if (steam == null) yield break;
        yield return steam;
        var vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
        if (File.Exists(vdf))
            foreach (Match m in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\"")) yield return m.Groups[1].Value.Replace(@"\\", @"\");
    }

    public List<Item> All()
    {
        if (_items != null && (DateTime.UtcNow - _at).TotalMinutes < 5) return _items;
        var list = new List<Item>();
        foreach (var lib in SteamLibraries().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var root = Path.Combine(lib, "steamapps", "workshop", "content", "431960");
            if (!Directory.Exists(root)) continue;
            foreach (var dir in Directory.EnumerateDirectories(root))
                try
                {
                    var pj = Path.Combine(dir, "project.json"); if (!File.Exists(pj)) continue;
                    using var doc = JsonDocument.Parse(File.ReadAllText(pj));
                    var r = doc.RootElement;
                    string? S(string k) => r.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                    var type = (S("type") ?? "").ToLowerInvariant();
                    var file = S("file"); var preview = S("preview");
                    if (preview == null || !File.Exists(Path.Combine(dir, preview))) continue;
                    var plays = type == "video" && file != null && File.Exists(Path.Combine(dir, file));
                    list.Add(new(Path.GetFileName(dir), S("title") ?? Path.GetFileName(dir), type, plays ? file : null, preview, plays, dir));
                }
                catch { }
        }
        _at = DateTime.UtcNow;
        return _items = list.OrderBy(i => i.Title, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public Item? Get(string id) => All().FirstOrDefault(i => i.Id == id);

    /// <summary>The wallpapers Wallpaper Engine currently has on each monitor (from its config.json).</summary>
    public List<string> Current()
    {
        var ids = new List<string>();
        foreach (var lib in SteamLibraries())
        {
            var cfg = Path.Combine(lib, "steamapps", "common", "wallpaper_engine", "config.json");
            if (!File.Exists(cfg)) continue;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(cfg));
                foreach (var user in doc.RootElement.EnumerateObject())
                    if (user.Value.ValueKind == JsonValueKind.Object && user.Value.TryGetProperty("general", out var g) && g.TryGetProperty("wallpaperconfig", out var wc) && wc.TryGetProperty("selectedwallpapers", out var sel))
                        foreach (var mon in sel.EnumerateObject())
                            if (mon.Value.TryGetProperty("file", out var f) && Regex.Match(f.GetString() ?? "", @"431960[\\/](\d+)") is { Success: true } m) ids.Add(m.Groups[1].Value);
            }
            catch { }
        }
        return ids.Distinct().ToList();
    }
}
