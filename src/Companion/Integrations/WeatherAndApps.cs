using System.Diagnostics;
using System.Text.Json;
using Companion.Core;

namespace Companion.Integrations;

/// <summary>
/// Real weather from Open-Meteo (free, no API key, national weather-service models).
/// Location is resolved once with Open-Meteo's geocoder and cached in config.
/// </summary>
public sealed class WeatherService : BackgroundService
{
    private readonly ConfigStore _cfg;
    private readonly Hub _hub;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(15) };
    public JsonElement? Latest { get; private set; }
    public DateTimeOffset? FetchedAt { get; private set; }
    public string? Error { get; private set; }

    public WeatherService(ConfigStore cfg, Hub hub) { _cfg = cfg; _hub = hub; _cfg.Changed += _ => _force = true; }
    private volatile bool _force;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await Refresh(); }
            catch (Exception ex) { Error = ex.Message; Log.Warn("Weather: " + ex.Message); _hub.Publish("weather", new { error = Error }); }
            var wait = TimeSpan.FromMinutes(Math.Max(5, _cfg.Current.Weather.RefreshMinutes));
            var until = DateTime.UtcNow + wait;
            while (DateTime.UtcNow < until && !_force && !ct.IsCancellationRequested) await Task.Delay(2000, ct);
            _force = false;
        }
    }

    public async Task<object> Refresh()
    {
        var w = _cfg.Current.Weather;
        if (w.Latitude == null || w.Longitude == null) await Geocode();
        w = _cfg.Current.Weather;
        var unit = w.Units == "celsius" ? "celsius" : "fahrenheit";
        var wind = unit == "celsius" ? "kmh" : "mph";
        var url = $"https://api.open-meteo.com/v1/forecast?latitude={w.Latitude}&longitude={w.Longitude}" +
                  "&current=temperature_2m,relative_humidity_2m,apparent_temperature,is_day,precipitation,weather_code,wind_speed_10m,wind_direction_10m,wind_gusts_10m,visibility,pressure_msl,cloud_cover" +
                  "&hourly=temperature_2m,weather_code,precipitation_probability&daily=weather_code,temperature_2m_max,temperature_2m_min,precipitation_probability_max,sunrise,sunset,uv_index_max" +
                  $"&temperature_unit={unit}&wind_speed_unit={wind}&timezone=auto&forecast_days=6&forecast_hours=24";
        var json = await _http.GetStringAsync(url);
        var root = JsonDocument.Parse(json).RootElement.Clone();
        Latest = root;
        FetchedAt = DateTimeOffset.Now;
        Error = null;
        var payload = Shape(root);
        _hub.Publish("weather", payload);
        return payload;
    }

    private async Task Geocode()
    {
        var parts = _cfg.Current.Weather.Location.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) throw new InvalidOperationException("Set a weather location in Settings.");
        var j = JsonDocument.Parse(await _http.GetStringAsync($"https://geocoding-api.open-meteo.com/v1/search?count=10&language=en&format=json&name={Uri.EscapeDataString(parts[0])}")).RootElement;
        if (!j.TryGetProperty("results", out var res) || res.GetArrayLength() == 0) throw new InvalidOperationException($"Couldn't find the place '{_cfg.Current.Weather.Location}'.");
        var hint = parts.Length > 1 ? parts[1].ToLowerInvariant() : null;
        // Open-Meteo returns full region names, so turn US state codes into names for the match below.
        var states = new Dictionary<string, string>
        {
            ["al"] = "alabama", ["ak"] = "alaska", ["az"] = "arizona", ["ar"] = "arkansas", ["ca"] = "california",
            ["co"] = "colorado", ["ct"] = "connecticut", ["de"] = "delaware", ["dc"] = "district of columbia", ["fl"] = "florida",
            ["ga"] = "georgia", ["hi"] = "hawaii", ["id"] = "idaho", ["il"] = "illinois", ["in"] = "indiana",
            ["ia"] = "iowa", ["ks"] = "kansas", ["ky"] = "kentucky", ["la"] = "louisiana", ["me"] = "maine",
            ["md"] = "maryland", ["ma"] = "massachusetts", ["mi"] = "michigan", ["mn"] = "minnesota", ["ms"] = "mississippi",
            ["mo"] = "missouri", ["mt"] = "montana", ["ne"] = "nebraska", ["nv"] = "nevada", ["nh"] = "new hampshire",
            ["nj"] = "new jersey", ["nm"] = "new mexico", ["ny"] = "new york", ["nc"] = "north carolina", ["nd"] = "north dakota",
            ["oh"] = "ohio", ["ok"] = "oklahoma", ["or"] = "oregon", ["pa"] = "pennsylvania", ["ri"] = "rhode island",
            ["sc"] = "south carolina", ["sd"] = "south dakota", ["tn"] = "tennessee", ["tx"] = "texas", ["ut"] = "utah",
            ["vt"] = "vermont", ["va"] = "virginia", ["wa"] = "washington", ["wv"] = "west virginia", ["wi"] = "wisconsin", ["wy"] = "wyoming",
        };
        if (hint != null && states.TryGetValue(hint, out var full)) hint = full;
        var pick = res.EnumerateArray().FirstOrDefault(r => hint != null &&
            ((r.TryGetProperty("admin1", out var a) && a.GetString()!.ToLowerInvariant().Contains(hint)) || (r.TryGetProperty("country", out var c) && c.GetString()!.ToLowerInvariant().Contains(hint)) || (r.TryGetProperty("country_code", out var cc) && cc.GetString()!.ToLowerInvariant() == hint)));
        if (pick.ValueKind != JsonValueKind.Object) pick = res[0];
        _cfg.Update(c => { c.Weather.Latitude = pick.GetProperty("latitude").GetDouble(); c.Weather.Longitude = pick.GetProperty("longitude").GetDouble(); });
        Log.Info($"Weather location: {pick.GetProperty("name").GetString()}, {(pick.TryGetProperty("admin1", out var a1) ? a1.GetString() : "")}");
    }

    public static string Describe(int code) => code switch
    {
        0 => "Clear", 1 => "Mostly clear", 2 => "Partly cloudy", 3 => "Overcast", 45 or 48 => "Fog",
        51 or 53 or 55 => "Drizzle", 56 or 57 => "Freezing drizzle", 61 => "Light rain", 63 => "Rain", 65 => "Heavy rain",
        66 or 67 => "Freezing rain", 71 => "Light snow", 73 => "Snow", 75 => "Heavy snow", 77 => "Snow grains",
        80 => "Rain showers", 81 => "Heavy showers", 82 => "Violent showers", 85 or 86 => "Snow showers",
        95 => "Thunderstorm", 96 or 99 => "Thunderstorm with hail", _ => "Unknown",
    };

    public static string Icon(int code, bool day = true) => code switch
    {
        0 or 1 => day ? "sun" : "moon", 2 => day ? "partly" : "cloud", 3 or 45 or 48 => "cloud",
        >= 51 and <= 67 or >= 80 and <= 82 => "rain", >= 71 and <= 77 or 85 or 86 => "snow", >= 95 => "storm", _ => "cloud",
    };

    private object Shape(JsonElement r)
    {
        var cur = r.GetProperty("current");
        var hourly = r.GetProperty("hourly");
        var daily = r.GetProperty("daily");
        var u = r.GetProperty("current_units");
        int code = cur.GetProperty("weather_code").GetInt32();
        bool day = cur.GetProperty("is_day").GetInt32() == 1;
        var hours = hourly.GetProperty("time").EnumerateArray().Select((t, i) => new
        {
            time = t.GetString(),
            temp = hourly.GetProperty("temperature_2m")[i].GetDouble(),
            code = hourly.GetProperty("weather_code")[i].GetInt32(),
            icon = Icon(hourly.GetProperty("weather_code")[i].GetInt32()),
            precip = hourly.GetProperty("precipitation_probability")[i].ValueKind == JsonValueKind.Number ? hourly.GetProperty("precipitation_probability")[i].GetInt32() : (int?)null,
        }).Take(12).ToList();
        var days = daily.GetProperty("time").EnumerateArray().Select((t, i) => new
        {
            date = t.GetString(),
            hi = daily.GetProperty("temperature_2m_max")[i].GetDouble(),
            lo = daily.GetProperty("temperature_2m_min")[i].GetDouble(),
            code = daily.GetProperty("weather_code")[i].GetInt32(),
            icon = Icon(daily.GetProperty("weather_code")[i].GetInt32()),
            text = Describe(daily.GetProperty("weather_code")[i].GetInt32()),
            precip = daily.GetProperty("precipitation_probability_max")[i].ValueKind == JsonValueKind.Number ? daily.GetProperty("precipitation_probability_max")[i].GetInt32() : (int?)null,
            sunrise = daily.GetProperty("sunrise")[i].GetString(),
            sunset = daily.GetProperty("sunset")[i].GetString(),
        }).ToList();
        return new
        {
            location = _cfg.Current.Weather.Location,
            fetchedAt = FetchedAt,
            source = "Open-Meteo",
            unit = u.GetProperty("temperature_2m").GetString(),
            windUnit = u.GetProperty("wind_speed_10m").GetString(),
            temp = cur.GetProperty("temperature_2m").GetDouble(),
            feels = cur.GetProperty("apparent_temperature").GetDouble(),
            humidity = cur.GetProperty("relative_humidity_2m").GetDouble(),
            wind = cur.GetProperty("wind_speed_10m").GetDouble(),
            gusts = cur.GetProperty("wind_gusts_10m").GetDouble(),
            windDir = Compass(cur.GetProperty("wind_direction_10m").GetDouble()),
            visibilityKm = cur.TryGetProperty("visibility", out var v) && v.ValueKind == JsonValueKind.Number ? Math.Round(v.GetDouble() / 1000, 1) : (double?)null,
            cloud = cur.GetProperty("cloud_cover").GetDouble(),
            code, day, text = Describe(code), icon = Icon(code, day),
            hi = days[0].hi, lo = days[0].lo, precipChance = days[0].precip,
            hours, days,
        };
    }

    private static string Compass(double deg) => new[] { "N", "NE", "E", "SE", "S", "SW", "W", "NW" }[(int)Math.Round(deg / 45) % 8];

    public object? Current => Latest is { } l ? Shape(l) : null;
}

/// <summary>
/// The apps Windows lists in Start (Get-StartApps): name + AppUserModelID. Used to launch any
/// installed app by name and to turn notification sender IDs into friendly names.
/// </summary>
public sealed class StartApps
{
    public sealed record App(string Name, string AppId);
    private List<App> _apps = new();
    private DateTime _at;

    public IReadOnlyList<App> All { get { if ((DateTime.UtcNow - _at).TotalMinutes > 30) Refresh(); return _apps; } }

    public void Refresh()
    {
        try
        {
            var psi = new ProcessStartInfo("powershell", "-NoProfile -Command \"[Console]::OutputEncoding=[Text.Encoding]::UTF8; Get-StartApps | Select-Object Name,AppID | ConvertTo-Json -Compress\"")
            { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true, StandardOutputEncoding = System.Text.Encoding.UTF8 };
            using var p = Process.Start(psi)!;
            var json = p.StandardOutput.ReadToEnd();
            p.WaitForExit(20000);
            var arr = JsonDocument.Parse(json).RootElement;
            _apps = arr.EnumerateArray().Select(a => new App(a.GetProperty("Name").GetString() ?? "", a.GetProperty("AppID").GetString() ?? "")).Where(a => a.Name.Length > 0).ToList();
            _at = DateTime.UtcNow;
            Log.Info($"Start menu apps: {_apps.Count}");
        }
        catch (Exception ex) { Log.Warn("Get-StartApps failed: " + ex.Message); _at = DateTime.UtcNow; }
    }

    private static readonly (string key, string name)[] Known =
    {
        ("discord", "Discord"), ("steam", "Steam"), ("spotify", "Spotify"), ("chrome", "Chrome"), ("msedge", "Edge"), ("firefox", "Firefox"),
        ("Windows.SystemToast.SecurityAndMaintenance", "Windows Security"), ("Windows.SystemToast", "Windows"), ("WindowsUpdate", "Windows Update"),
        ("Microsoft.Windows.Explorer", "File Explorer"), ("Teams", "Teams"), ("Outlook", "Outlook"), ("WhatsApp", "WhatsApp"), ("Epic", "Epic Games"),
        ("JDownloader", "JDownloader"), ("Medal", "Medal"), ("obs", "OBS Studio"), ("Xbox", "Xbox"), ("Phone", "Phone Link"),
    };

    public string FriendlyName(string aumid)
    {
        var hit = All.FirstOrDefault(a => a.AppId.Equals(aumid, StringComparison.OrdinalIgnoreCase));
        if (hit != null) return hit.Name;
        foreach (var (k, n) in Known) if (aumid.Contains(k, StringComparison.OrdinalIgnoreCase)) return n;
        var tail = aumid.Split('!').Last().Split('.', '\\').LastOrDefault(x => x.Length > 1) ?? aumid;
        return tail.Length > 40 ? tail[..40] : tail;
    }

    public List<App> Find(string name)
    {
        var q = name.Trim().ToLowerInvariant();
        return All.Select(a => (a, s: a.Name.Equals(name, StringComparison.OrdinalIgnoreCase) ? 3 : a.Name.ToLowerInvariant().StartsWith(q) ? 2 : a.Name.ToLowerInvariant().Contains(q) ? 1 : 0))
            .Where(x => x.s > 0).OrderByDescending(x => x.s).ThenBy(x => x.a.Name.Length).Select(x => x.a).Take(6).ToList();
    }

    public static void Launch(App a) => Process.Start(new ProcessStartInfo("explorer.exe", "shell:AppsFolder\\" + a.AppId) { UseShellExecute = true });
}
