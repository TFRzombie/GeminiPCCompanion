using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Companion.Core;
using Microsoft.Win32;

namespace Companion.Games;

public sealed record Game
{
    public string Id { get; init; } = "";          // "steam:1172470", "epic:Fortnite", "dir:F:\Games\X"
    public string Name { get; init; } = "";
    public string Source { get; init; } = "";      // Steam | Epic | Xbox | Folder | Shortcut
    public string? InstallDir { get; init; }
    public bool Installed { get; init; }
    public string? LaunchUri { get; init; }        // steam://..., com.epicgames.launcher://..., shell:AppsFolder\...
    public string? Exe { get; init; }
    public double? SizeGb { get; init; }
    public DateTimeOffset? LastPlayed { get; init; }
    public DateTimeOffset? InstalledAt { get; init; }
    public string? Art { get; init; }              // Steam library header URL when known
}

/// <summary>
/// Finds installed games from the launchers' own data: Steam library folders + app manifests,
/// Epic manifests, Xbox app folders, desktop shortcuts, and any extra folders set in config.
/// </summary>
public sealed class GameLibrary
{
    private readonly ConfigStore _cfg;
    private List<Game> _games = new();
    private DateTime _scannedAt;
    public string? SteamPath { get; }

    private static readonly HashSet<string> NotGames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Steamworks Common Redistributables", "Steam Linux Runtime", "Proton Experimental", "SteamVR Performance Test", "Steamworks Shared",
    };

    public GameLibrary(ConfigStore cfg)
    {
        _cfg = cfg;
        SteamPath = (Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam")?.GetValue("SteamPath") as string)?.Replace('/', '\\');
    }

    public IReadOnlyList<Game> All
    {
        get { if ((DateTime.UtcNow - _scannedAt).TotalMinutes > 10) lock (_scanLock) if ((DateTime.UtcNow - _scannedAt).TotalMinutes > 10) ScanInner(); return _games; }
    }

    private readonly object _scanLock = new();
    public IReadOnlyList<Game> Scan() { lock (_scanLock) return ScanInner(); }
    private IReadOnlyList<Game> ScanInner()
    {
        var list = new List<Game>();
        void Try(string what, Action a) { try { a(); } catch (Exception ex) { Log.Warn($"Game scan ({what}) failed: {ex.Message}"); } }
        Try("Steam", () => list.AddRange(ScanSteam()));
        Try("Epic", () => list.AddRange(ScanEpic()));
        Try("Xbox", () => list.AddRange(ScanXbox()));
        Try("Folders", () => list.AddRange(ScanFolders()));
        Try("Shortcuts", () => list.AddRange(ScanDesktopShortcuts(list)));
        _games = list.GroupBy(g => g.Id).Select(g => g.First()).OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase).ToList();
        _scannedAt = DateTime.UtcNow;
        Log.Info($"Game library: {_games.Count} games ({string.Join(", ", _games.GroupBy(g => g.Source).Select(g => $"{g.Key} {g.Count()}"))})");
        return _games;
    }

    // ---------- Steam ----------
    private IEnumerable<Game> ScanSteam()
    {
        if (SteamPath == null) yield break;
        var vdf = Path.Combine(SteamPath, "steamapps", "libraryfolders.vdf");
        var libs = new List<string> { SteamPath };
        if (File.Exists(vdf))
            libs.AddRange(Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\"").Select(m => m.Groups[1].Value.Replace(@"\\", @"\")));
        var lastPlayed = SteamLastPlayed();
        foreach (var lib in libs.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var apps = Path.Combine(lib, "steamapps");
            if (!Directory.Exists(apps)) continue;
            foreach (var acf in Directory.EnumerateFiles(apps, "appmanifest_*.acf"))
            {
                var kv = Vdf(File.ReadAllText(acf));
                if (!kv.TryGetValue("appid", out var id) || !kv.TryGetValue("name", out var name) || NotGames.Contains(name)) continue;
                var dir = kv.TryGetValue("installdir", out var d) ? Path.Combine(apps, "common", d) : null;
                var flags = kv.TryGetValue("StateFlags", out var f) && int.TryParse(f, out var fi) ? fi : 0;
                double? size = kv.TryGetValue("SizeOnDisk", out var s) && long.TryParse(s, out var sl) ? Math.Round(sl / 1073741824.0, 1) : null;
                yield return new Game
                {
                    Id = "steam:" + id, Name = name, Source = "Steam", InstallDir = dir,
                    Installed = (flags & 4) != 0 && dir != null && Directory.Exists(dir),
                    LaunchUri = "steam://rungameid/" + id, SizeGb = size,
                    LastPlayed = lastPlayed.TryGetValue(id, out var lp) ? lp : null,
                    InstalledAt = File.GetCreationTime(acf),
                    Art = $"https://cdn.cloudflare.steamstatic.com/steam/apps/{id}/header.jpg",
                };
            }
        }
    }

    /// <summary>LastPlayed per app from the most recently used Steam account's localconfig.vdf.</summary>
    private Dictionary<string, DateTimeOffset> SteamLastPlayed()
    {
        var result = new Dictionary<string, DateTimeOffset>();
        var ud = SteamPath == null ? null : Path.Combine(SteamPath, "userdata");
        if (ud == null || !Directory.Exists(ud)) return result;
        var cfg = Directory.EnumerateDirectories(ud).Select(u => Path.Combine(u, "config", "localconfig.vdf"))
            .Where(File.Exists).OrderByDescending(File.GetLastWriteTime).FirstOrDefault();
        if (cfg == null) return result;
        var text = File.ReadAllText(cfg);
        var apps = text.IndexOf("\"apps\"", text.IndexOf("\"Steam\"", StringComparison.OrdinalIgnoreCase) is var i and >= 0 ? i : 0, StringComparison.OrdinalIgnoreCase);
        if (apps < 0) return result;
        foreach (Match m in Regex.Matches(text[apps..], "\"(\\d+)\"\\s*\\{[^{}]*?\"LastPlayed\"\\s+\"(\\d+)\""))
            if (long.TryParse(m.Groups[2].Value, out var ts) && ts > 0)
                result.TryAdd(m.Groups[1].Value, DateTimeOffset.FromUnixTimeSeconds(ts).ToLocalTime());
        return result;
    }

    private static Dictionary<string, string> Vdf(string text)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in Regex.Matches(text, "^\\s*\"([^\"]+)\"\\s+\"([^\"]*)\"", RegexOptions.Multiline)) d.TryAdd(m.Groups[1].Value, m.Groups[2].Value);
        return d;
    }

    /// <summary>Steam's own registry flag for the game it is running right now (0 = none).</summary>
    public static string? SteamRunningAppId()
    {
        var v = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam")?.GetValue("RunningAppID");
        return v is int i && i > 0 ? i.ToString() : null;
    }

    // ---------- Epic ----------
    private static IEnumerable<Game> ScanEpic()
    {
        var dir = @"C:\ProgramData\Epic\EpicGamesLauncher\Data\Manifests";
        if (!Directory.Exists(dir)) yield break;
        foreach (var f in Directory.EnumerateFiles(dir, "*.item"))
        {
            JsonElement j;
            try { j = JsonDocument.Parse(File.ReadAllText(f)).RootElement; } catch { continue; }
            string S(string k) => j.TryGetProperty(k, out var v) ? v.GetString() ?? "" : "";
            if (j.TryGetProperty("bIsApplication", out var isApp) && !isApp.GetBoolean()) continue;
            var app = S("AppName"); var loc = S("InstallLocation");
            yield return new Game
            {
                Id = "epic:" + app, Name = S("DisplayName"), Source = "Epic", InstallDir = loc, Installed = Directory.Exists(loc),
                LaunchUri = $"com.epicgames.launcher://apps/{Uri.EscapeDataString(S("CatalogNamespace"))}%3A{Uri.EscapeDataString(S("CatalogItemId"))}%3A{Uri.EscapeDataString(app)}?action=launch&silent=true",
                Exe = string.IsNullOrEmpty(S("LaunchExecutable")) ? null : Path.Combine(loc, S("LaunchExecutable")),
                SizeGb = j.TryGetProperty("InstallSize", out var sz) && sz.TryGetInt64(out var b) ? Math.Round(b / 1073741824.0, 1) : null,
                InstalledAt = File.GetCreationTime(f),
            };
        }
    }

    // ---------- Xbox app (PC Game Pass / Microsoft Store games in XboxGames folders) ----------
    private static IEnumerable<Game> ScanXbox()
    {
        foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
        {
            var root = Path.Combine(drive.Name, "XboxGames");
            if (!Directory.Exists(root)) continue;
            foreach (var g in Directory.EnumerateDirectories(root))
            {
                var cfgFile = Path.Combine(g, "Content", "MicrosoftGame.config");
                string name = Path.GetFileName(g);
                if (File.Exists(cfgFile))
                {
                    var m = Regex.Match(File.ReadAllText(cfgFile), "DefaultDisplayName=\"([^\"]+)\"");
                    if (m.Success && !m.Groups[1].Value.StartsWith("ms-resource")) name = m.Groups[1].Value;
                }
                yield return new Game { Id = "xbox:" + Path.GetFileName(g), Name = name, Source = "Xbox", InstallDir = g, Installed = true, InstalledAt = Directory.GetCreationTime(g) };
            }
        }
    }

    // ---------- Extra folders from config: each subfolder is a game, its biggest .exe is the launcher ----------
    private IEnumerable<Game> ScanFolders()
    {
        foreach (var root in _cfg.Current.Games.ExtraGameFolders.Where(Directory.Exists))
            foreach (var g in Directory.EnumerateDirectories(root))
            {
                var exe = SafeExes(g).OrderByDescending(f => new FileInfo(f).Length).FirstOrDefault();
                if (exe == null) continue;
                yield return new Game { Id = "dir:" + g, Name = Path.GetFileName(g), Source = "Folder", InstallDir = g, Exe = exe, Installed = true, InstalledAt = Directory.GetCreationTime(g) };
            }
    }

    private static IEnumerable<string> SafeExes(string dir)
    {
        try
        {
            return Directory.EnumerateFiles(dir, "*.exe", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2, IgnoreInaccessible = true })
                .Where(f => !Regex.IsMatch(Path.GetFileName(f), "crash|unins|setup|redist|vc_|dxsetup|launcherhelper|report", RegexOptions.IgnoreCase));
        }
        catch { return Array.Empty<string>(); }
    }

    // ---------- Desktop .url shortcuts that point at games not found above ----------
    private static IEnumerable<Game> ScanDesktopShortcuts(List<Game> known)
    {
        var desktops = new[] { Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory) };
        foreach (var f in desktops.Where(Directory.Exists).SelectMany(d => Directory.EnumerateFiles(d, "*.url")))
        {
            var url = File.ReadLines(f).FirstOrDefault(l => l.StartsWith("URL=", StringComparison.OrdinalIgnoreCase))?[4..];
            if (url == null) continue;
            var steam = Regex.Match(url, @"steam://rungameid/(\d+)");
            if (steam.Success && known.Any(k => k.Id == "steam:" + steam.Groups[1].Value)) continue;
            if (!steam.Success && !url.StartsWith("com.epicgames", StringComparison.OrdinalIgnoreCase)) continue;
            if (url.StartsWith("com.epicgames") && known.Any(k => k.Source == "Epic" && k.Name.Equals(Path.GetFileNameWithoutExtension(f), StringComparison.OrdinalIgnoreCase))) continue;
            yield return new Game
            {
                Id = steam.Success ? "steam:" + steam.Groups[1].Value : "url:" + Path.GetFileNameWithoutExtension(f),
                Name = Path.GetFileNameWithoutExtension(f), Source = steam.Success ? "Steam" : "Epic", Installed = false,
                LaunchUri = url,
            };
        }
    }

    // ---------- search ----------
    public static string Norm(string s) => Regex.Replace(s.ToLowerInvariant().Replace("&", "and"), "[^a-z0-9]+", " ").Trim();

    public List<(Game game, double score)> Search(string query, int max = 8)
    {
        var q = Norm(query);
        if (q.Length == 0) return new();
        var qt = q.Split(' ');
        return All.Select(g =>
        {
            var n = Norm(g.Name);
            double s = n == q ? 100 : n.StartsWith(q) ? 90 : n.Contains(q) ? 80 : 0;
            if (s == 0)
            {
                var hits = qt.Count(t => n.Contains(t));
                s = hits == qt.Length ? 70 : 50.0 * hits / qt.Length;
                var acronym = string.Concat(n.Split(' ').Where(w => w.Length > 0).Select(w => w[0]));
                if (acronym == q.Replace(" ", "")) s = Math.Max(s, 75);
                if (s < 40) s = Math.Max(s, 60 - 8 * Lev(q, n.Length > q.Length + 3 ? n[..Math.Min(n.Length, q.Length + 2)] : n));
            }
            if (g.Installed) s += 2;
            return (g, s);
        }).Where(x => x.s >= 35).OrderByDescending(x => x.s).Take(max).ToList();
    }

    private static int Lev(string a, string b)
    {
        var d = new int[a.Length + 1, b.Length + 1];
        for (int i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (int j = 0; j <= b.Length; j++) d[0, j] = j;
        for (int i = 1; i <= a.Length; i++)
            for (int j = 1; j <= b.Length; j++)
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
        return d[a.Length, b.Length];
    }

    /// <summary>Start a game through its own launcher. Returns what was done; detection confirms the start.</summary>
    public string Launch(Game g)
    {
        if (g.Source == "Xbox")
        {
            var aumid = XboxAumid(g);
            if (aumid == null) throw new InvalidOperationException("Could not find the Xbox app entry for this game, so it can't be launched from here yet.");
            Process.Start(new ProcessStartInfo("explorer.exe", "shell:AppsFolder\\" + aumid) { UseShellExecute = true });
            return "Xbox app: " + aumid;
        }
        if (g.LaunchUri != null) { Process.Start(new ProcessStartInfo(g.LaunchUri) { UseShellExecute = true }); return g.LaunchUri; }
        if (g.Exe != null && File.Exists(g.Exe)) { Process.Start(new ProcessStartInfo(g.Exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(g.Exe)! }); return g.Exe; }
        throw new InvalidOperationException("No launch method is known for this game.");
    }

    private static string? XboxAumid(Game g)
    {
        // Ask Windows which installed package lives in that folder.
        var dir = g.InstallDir!.Replace("'", "''");
        var ps = $"$p = Get-AppxPackage | Where-Object {{ $_.InstallLocation -like '{dir}*' }} | Select-Object -First 1; if($p){{ $id=(Get-AppxPackageManifest $p).Package.Applications.Application | Select-Object -First 1 -ExpandProperty Id; \"$($p.PackageFamilyName)!$id\" }}";
        var psi = new ProcessStartInfo("powershell", $"-NoProfile -Command \"{ps.Replace("\"", "\\\"")}\"") { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
        using var p = Process.Start(psi)!;
        var o = p.StandardOutput.ReadToEnd().Trim();
        p.WaitForExit(15000);
        return o.Contains('!') ? o : null;
    }
}

