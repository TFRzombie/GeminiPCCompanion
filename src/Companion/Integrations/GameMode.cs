using System.Diagnostics;
using Companion.Core;

namespace Companion.Integrations;

/// <summary>
/// Game mode: asks the apps the user picked to close (like clicking their X, so they can save), switches
/// Windows to the High performance power plan, and quiets deck notifications. Turning it off puts the power
/// plan and quiet setting back. It never force-kills anything and never touches apps the user didn't pick.
/// </summary>
public sealed class GameMode
{
    private readonly ConfigStore _cfg; private readonly Hub _hub;
    private string? _prevPlan; private bool _prevQuiet;
    public bool On { get; private set; }
    public List<string> LastClosed { get; private set; } = new();
    private readonly Games.GameTracker _games;
    public GameMode(ConfigStore cfg, Hub hub, Games.GameTracker games) { _cfg = cfg; _hub = hub; _games = games; }

    /// <summary>Common apps that are safe to close for a game session: they reopen where they were or just sync later.</summary>
    public static readonly string[] AutoApps = {
        "chrome", "msedge", "firefox", "opera", "brave", "vivaldi",
        "ms-teams", "Teams", "slack", "Zoom", "WhatsApp", "Telegram", "Messenger", "Skype",
        "OneDrive", "Dropbox", "GoogleDriveFS", "Creative Cloud", "AdobeCollabSync", "iCloudDrive",
        "Notion", "Figma", "SystemSettings", "CalculatorApp", "Microsoft.Photos", "PhoneExperienceHost", "Widgets", "YourPhone" };
    /// <summary>Never closed: games and their launchers, voice chat, music, peripherals, recording, this app.</summary>
    public static readonly string[] Protected = {
        "Discord", "Spotify", "steam", "steamwebhelper", "EpicGamesLauncher", "EADesktop", "Battle.net", "UbisoftConnect", "upc", "GalaxyClient", "RiotClientServices",
        "lghub", "iCUE", "Razer Synapse", "RazerAppEngine", "AWCC", "AlienwareCommandCenter", "SteelSeriesGG", "obs64", "obs", "NVIDIA app", "nvcontainer",
        "explorer", "GeminiPCCompanion", "WindowsTerminal", "Code", "devenv", "wallpaper32", "wallpaper64" };

    public object State() => new { on = On, auto = _cfg.Current.GameMode.Auto, closeApps = _cfg.Current.GameMode.CloseApps, keepOpen = _cfg.Current.GameMode.KeepOpen, lastClosed = LastClosed, running = Candidates(), autoApps = AutoApps };

    private static bool HasWindow(string name) { try { return Process.GetProcessesByName(name).Any(p => p.MainWindowHandle != IntPtr.Zero); } catch { return false; } }

    /// <summary>What game mode would close right now: picked apps plus (when automatic) known background apps,
    /// minus protected apps, the user's keep-open list and the running game.</summary>
    public List<string> Candidates()
    {
        var g = _cfg.Current.GameMode;
        var keep = new HashSet<string>(Protected.Concat(g.KeepOpen), StringComparer.OrdinalIgnoreCase);
        var game = _games.Current?.Exe is { } exe ? Path.GetFileNameWithoutExtension(exe) : null;
        if (game != null) keep.Add(game);
        return (g.Auto ? AutoApps : Array.Empty<string>()).Concat(g.CloseApps)
            .Distinct(StringComparer.OrdinalIgnoreCase).Where(n => !keep.Contains(n) && HasWindow(n)).ToList();
    }

    public object Set(bool on, List<string>? only = null)
    {
        var g = _cfg.Current.GameMode;
        if (on && !On)
        {
            LastClosed = new();
            var allowed = Candidates();
            // The deck's confirm box can untick apps: close only what is both a candidate and still ticked.
            foreach (var name in only == null ? allowed : allowed.Where(a => only.Contains(a, StringComparer.OrdinalIgnoreCase)))
                foreach (var p in Process.GetProcessesByName(name))
                    try { if (p.MainWindowHandle != IntPtr.Zero && p.CloseMainWindow()) LastClosed.Add(p.ProcessName); } catch { }
            LastClosed = LastClosed.Distinct().ToList();
            if (g.HighPerformancePower) { _prevPlan = ActivePlan(); Powercfg("/setactive SCHEME_MIN"); }
            if (g.QuietNotifications) { _prevQuiet = _cfg.Current.Notifications.Quiet; _cfg.Update(c => c.Notifications.Quiet = true); }
            On = true;
        }
        else if (!on && On)
        {
            if (_prevPlan != null) { Powercfg("/setactive " + _prevPlan); _prevPlan = null; }
            if (g.QuietNotifications) _cfg.Update(c => c.Notifications.Quiet = _prevQuiet);
            On = false;
        }
        Log.Info("Game mode " + (On ? "on, closed: " + string.Join(", ", LastClosed) : "off"));
        var st = State(); _hub.Publish("gamemode", st); return st;
    }

    private static string? ActivePlan()
    {
        var o = Powercfg("/getactivescheme") ?? "";
        var m = System.Text.RegularExpressions.Regex.Match(o, "[0-9a-fA-F]{8}-[0-9a-fA-F-]{27}");
        return m.Success ? m.Value : null;
    }
    private static string? Powercfg(string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("powercfg", args) { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true })!;
            var o = p.StandardOutput.ReadToEnd(); p.WaitForExit(5000); return o;
        }
        catch { return null; }
    }
}
