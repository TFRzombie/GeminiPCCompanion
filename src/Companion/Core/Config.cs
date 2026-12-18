using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Companion.Core;

/// <summary>Where the companion keeps its files. Everything lives under %APPDATA%\GeminiPCCompanion.</summary>
public static class AppPaths
{
    public static readonly string Root = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GeminiPCCompanion");
    public static string ConfigFile => Path.Combine(Root, "config.json");
    public static string SecretsFile => Path.Combine(Root, "secrets.dat");
    public static string HistoryFile => Path.Combine(Root, "history.jsonl");
    public static string SessionsFile => Path.Combine(Root, "game-sessions.json");
    public static string LogFile => Path.Combine(Root, "companion.log");
    public static string Reports => Path.Combine(Root, "reports");
    public static string Scripts => Path.Combine(Root, "approved-scripts");
    public static string Tools => Path.Combine(Root, "tools");
    public static string Screenshots => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots", "GeminiPCCompanion");

    public static void Ensure()
    {
        foreach (var d in new[] { Root, Reports, Scripts, Tools }) Directory.CreateDirectory(d);
    }
}

public sealed class CompanionConfig
{
    public string ProjectName { get; set; } = "Gemini PC Companion";
    public string AssistantName { get; set; } = "Gemini";
    public ServerConfig Server { get; set; } = new();
    public GeminiConfig Gemini { get; set; } = new();
    public VoiceConfig Voice { get; set; } = new();
    public WeatherConfig Weather { get; set; } = new();
    public NotificationConfig Notifications { get; set; } = new();
    public GamesConfig Games { get; set; } = new();
    public StartupConfig Startup { get; set; } = new();
    public SpotifyConfig Spotify { get; set; } = new();
    public PhoneConfig Phone { get; set; } = new();
    public MediaConfig Media { get; set; } = new();
    public GameModeConfig GameMode { get; set; } = new();
    public UpdateConfig Updates { get; set; } = new();
    /// <summary>Per-tool permission override: "allow", "confirm" or "deny". Missing = the tool's default.</summary>
    public Dictionary<string, string> ToolPermissions { get; set; } = new();
    /// <summary>Owned by the dashboard UI: layouts, theme, clock, timings. Stored as-is.</summary>
    public JsonObject Display { get; set; } = new();
}

public sealed class ServerConfig
{
    public int Port { get; set; } = 8787;
    /// <summary>Off by default: the API only listens on 127.0.0.1.</summary>
    public bool AllowLan { get; set; } = false;
}

public sealed class GeminiConfig
{
    /// <summary>"auto" picks the newest Flash model your key can use (from models.list).</summary>
    public string Model { get; set; } = "auto";
    public double Temperature { get; set; } = 0.4;
    public int MaxToolRounds { get; set; } = 8;
}

public sealed class VoiceConfig
{
    public bool WakeWordEnabled { get; set; } = false;
    public List<string> WakePhrases { get; set; } = new() { "hey google", "ok google" };
    public double WakeConfidence { get; set; } = 0.72;
    public bool SpeakReplies { get; set; } = true;
    public string TtsVoice { get; set; } = "";
    public int TtsVolume { get; set; } = 100;
    public int TtsRate { get; set; } = 1;
    public int MicDevice { get; set; } = 0;
    public int MaxUtteranceSec { get; set; } = 12;
}

public sealed class WeatherConfig
{
    public string Location { get; set; } = "";
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public string Units { get; set; } = "fahrenheit";
    public int RefreshMinutes { get; set; } = 15;
}

public sealed class NotificationConfig
{
    public bool Enabled { get; set; } = true;
    /// <summary>When false, only the app name is shown, never the message text.</summary>
    public bool ShowContent { get; set; } = true;
    public bool ShowImages { get; set; } = true;
    public List<string> MutedApps { get; set; } = new();
    /// <summary>Quiet mode: the deck stops popping notifications up (they are still collected).</summary>
    public bool Quiet { get; set; }
}

public sealed class GameModeConfig
{
    /// <summary>Apps (process names, e.g. "chrome") asked to close when game mode turns on. Empty by default:
    /// nothing is closed until the user picks apps. Closing asks the app politely, like clicking its X.</summary>
    public List<string> CloseApps { get; set; } = new();
    /// <summary>Also offer to close common background apps (browsers, chat/meeting, cloud sync) found running.</summary>
    public bool Auto { get; set; } = true;
    /// <summary>Never closed, even if on a list.</summary>
    public List<string> KeepOpen { get; set; } = new();
    public bool HighPerformancePower { get; set; } = true;
    public bool QuietNotifications { get; set; } = true;
}

public sealed class GamesConfig
{
    public List<string> ExtraGameFolders { get; set; } = new();
    public string PresentMonPath { get; set; } = "";
    /// <summary>Library entries that are tools, not games: listed but never counted as "playing".</summary>
    public List<string> NotGames { get; set; } = new() { "Wallpaper Engine", "SteamVR", "Lossless Scaling", "Soundpad", "Steam Link", "OBS Studio", "Spacewar", "VTube Studio", "Virtual Desktop Streamer" };
}

public sealed class StartupConfig
{
    public bool RunAtLogin { get; set; } = false;
    public bool OpenDisplayOnStart { get; set; } = true;
}

public sealed class MediaConfig
{
    /// <summary>Only these players show on the display (matched against the Windows media app id). Browsers and
    /// study/video sites are left out unless added here, e.g. "Chrome".</summary>
    public List<string> AllowedApps { get; set; } = new() { "Spotify" };
}

public sealed class PhoneConfig
{
    /// <summary>off | backup (turn on USB tethering only while the PC's own internet is down) | on</summary>
    public string TetherMode { get; set; } = "off";
    public string AdbPath { get; set; } = "";
    public int BackupAfterSec { get; set; } = 20;
    public int RestoreAfterSec { get; set; } = 60;
    /// <summary>Keep the USB display link (adb reverse) up whenever the phone is plugged in.</summary>
    public bool UsbDisplay { get; set; }
}

public sealed class SpotifyConfig
{
    public string ClientId { get; set; } = "";
}

public sealed class UpdateConfig
{
    /// <summary>On by default: check GitHub at start and every 6 hours, and install a newer Windows app release.</summary>
    public bool Auto { get; set; } = true;
}

/// <summary>Loads and saves config.json, and keeps secrets (API keys, tokens) encrypted with Windows DPAPI.</summary>
public sealed class ConfigStore
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly object _lock = new();
    private Dictionary<string, string> _secrets = new();
    public CompanionConfig Current { get; private set; } = new();
    public event Action<CompanionConfig>? Changed;

    public ConfigStore()
    {
        AppPaths.Ensure();
        if (File.Exists(AppPaths.ConfigFile))
        {
            try { Current = JsonSerializer.Deserialize<CompanionConfig>(File.ReadAllText(AppPaths.ConfigFile), Json) ?? new(); }
            catch (Exception ex)
            {
                File.Copy(AppPaths.ConfigFile, AppPaths.ConfigFile + ".broken", true);
                Log.Warn($"config.json could not be read ({ex.Message}); kept a copy as config.json.broken and used defaults.");
            }
        }
        LoadSecrets();
        Save();
    }

    public void Save()
    {
        lock (_lock)
        {
            var tmp = AppPaths.ConfigFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Current, Json));
            File.Move(tmp, AppPaths.ConfigFile, true);
        }
    }

    public void Update(Action<CompanionConfig> mutate)
    {
        lock (_lock) { mutate(Current); }
        Save();
        Changed?.Invoke(Current);
    }

    /// <summary>Replace the whole config from JSON sent by the settings UI.</summary>
    public void Replace(JsonNode node)
    {
        var next = node.Deserialize<CompanionConfig>(Json) ?? throw new InvalidOperationException("Empty config");
        lock (_lock) { Current = next; }
        Save();
        Changed?.Invoke(Current);
    }

    // ---- secrets ----
    public string? GetSecret(string key) { lock (_lock) return _secrets.TryGetValue(key, out var v) ? v : null; }
    public bool HasSecret(string key) => !string.IsNullOrEmpty(GetSecret(key));

    public void SetSecret(string key, string? value)
    {
        lock (_lock)
        {
            if (string.IsNullOrWhiteSpace(value)) _secrets.Remove(key); else _secrets[key] = value.Trim();
            var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(_secrets));
            File.WriteAllBytes(AppPaths.SecretsFile, ProtectedData.Protect(bytes, Entropy, DataProtectionScope.CurrentUser));
        }
        Changed?.Invoke(Current);
    }

    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("GeminiPCCompanion.v1");

    private void LoadSecrets()
    {
        if (!File.Exists(AppPaths.SecretsFile)) return;
        try
        {
            var raw = ProtectedData.Unprotect(File.ReadAllBytes(AppPaths.SecretsFile), Entropy, DataProtectionScope.CurrentUser);
            _secrets = JsonSerializer.Deserialize<Dictionary<string, string>>(raw) ?? new();
        }
        catch (Exception ex) { Log.Warn("Could not decrypt secrets.dat: " + ex.Message); }
    }
}

