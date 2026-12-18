using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Companion.Core;
using Companion.Monitoring;

namespace Companion.Games;

public sealed record GameSession(string GameId, string Name, DateTimeOffset Start, DateTimeOffset? End, int Pid, string Exe)
{
    public long DurationSec => (long)((End ?? DateTimeOffset.Now) - Start).TotalSeconds;
}

/// <summary>
/// Watches running processes. A game is "running" when a process lives inside a known game's install
/// folder (or Steam reports its RunningAppID). Starts and ends sessions and keeps a history on disk.
/// </summary>
public sealed class GameTracker
{
    private readonly GameLibrary _lib;
    private readonly ProcessSnapshot _procs;
    private readonly Hub _hub;
    private readonly object _l = new();
    private readonly List<GameSession> _history;
    private DateTime _missingSince = DateTime.MinValue;
    public GameSession? Current { get; private set; }
    public List<GameSession> Others { get; private set; } = new(); // more than one game at once
    public event Action<GameSession>? Started;

    private static readonly string[] Ignore = { "steam", "steamwebhelper", "EpicGamesLauncher", "EpicWebHelper", "UnityCrashHandler64", "UnityCrashHandler32", "CrashReportClient", "EasyAntiCheat", "EasyAntiCheat_EOS", "BEService", "vrmonitor", "vrserver", "vrcompositor", "vrdashboard", "vrwebhelper" };

    private readonly ConfigStore _cfg;

    public GameTracker(GameLibrary lib, ProcessSnapshot procs, Hub hub, ConfigStore cfg)
    {
        _lib = lib; _procs = procs; _hub = hub; _cfg = cfg;
        _history = Load();
        _procs.Refreshed += Detect;
    }

    public IReadOnlyList<GameSession> History { get { lock (_l) return _history.ToList(); } }

    private void Detect()
    {
        try
        {
            var notGames = _cfg.Current.Games.NotGames;
            var games = _lib.All.Where(g => g.InstallDir != null && g.Installed && !notGames.Contains(g.Name, StringComparer.OrdinalIgnoreCase)).ToList();
            var found = new List<(Game g, ProcessSnapshot.Proc p)>();
            foreach (var p in _procs.All)
            {
                if (p.Path == null || Ignore.Contains(p.Name, StringComparer.OrdinalIgnoreCase)) continue;
                var g = games.FirstOrDefault(x => p.Path.StartsWith(x.InstallDir!.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase));
                if (g != null) found.Add((g, p));
            }
            // Steam's registry flag catches games launched from odd folders.
            var steamId = GameLibrary.SteamRunningAppId();
            if (steamId != null && found.All(f => f.g.Id != "steam:" + steamId))
            {
                var g = _lib.All.FirstOrDefault(x => x.Id == "steam:" + steamId);
                if (g != null && !notGames.Contains(g.Name, StringComparer.OrdinalIgnoreCase)) found.Add((g, new ProcessSnapshot.Proc(0, g.Name, null, 0, DateTime.Now)));
            }

            var byGame = found.GroupBy(f => f.g.Id).Select(x => x.OrderByDescending(f => f.p.WorkingSetMb).First()).OrderByDescending(f => f.p.WorkingSetMb).ToList();
            lock (_l)
            {
                if (Current != null && byGame.All(f => f.g.Id != Current.GameId))
                {
                    // small grace period so a game that restarts its process isn't counted as two sessions
                    if (_missingSince == DateTime.MinValue) _missingSince = DateTime.UtcNow;
                    else if ((DateTime.UtcNow - _missingSince).TotalSeconds > 10) EndCurrent();
                }
                else _missingSince = DateTime.MinValue;

                if (Current == null && byGame.Count > 0)
                {
                    var (g, p) = byGame[0];
                    var start = p.Started.HasValue ? new DateTimeOffset(p.Started.Value) : DateTimeOffset.Now;
                    Current = new GameSession(g.Id, g.Name, start, null, p.Id, p.Name);
                    Log.Info($"Game started: {g.Name} (pid {p.Id})");
                    Started?.Invoke(Current);
                }
                Others = byGame.Where(f => f.g.Id != Current?.GameId).Select(f => new GameSession(f.g.Id, f.g.Name, DateTimeOffset.Now, null, f.p.Id, f.p.Name)).ToList();
            }
            Publish();
        }
        catch (Exception ex) { Log.Error("Game detection failed", ex); }
    }

    private void EndCurrent()
    {
        var ended = Current! with { End = DateTimeOffset.Now };
        Current = null;
        _missingSince = DateTime.MinValue;
        _history.Add(ended);
        if (_history.Count > 2000) _history.RemoveRange(0, _history.Count - 2000);
        Save();
        Log.Info($"Game ended: {ended.Name} after {ended.DurationSec / 60} min");
    }

    public object State() => new
    {
        current = Current == null ? null : new { Current.GameId, Current.Name, Current.Start, Current.DurationSec, Current.Pid, Current.Exe, art = _lib.All.FirstOrDefault(g => g.Id == Current.GameId)?.Art },
        others = Others.Select(o => new { o.GameId, o.Name }),
        recent = Recent(6),
        todaySec = TodaySeconds(),
    };

    public void Publish() => _hub.Publish("game", State());

    public List<object> Recent(int n)
    {
        lock (_l)
        {
            return _history.AsEnumerable().Reverse().GroupBy(s => s.GameId).Take(n)
                .Select(g => (object)new { gameId = g.Key, name = g.First().Name, lastPlayed = g.First().End, lastSessionSec = g.First().DurationSec, art = _lib.All.FirstOrDefault(x => x.Id == g.Key)?.Art }).ToList();
        }
    }

    public long TodaySeconds()
    {
        var today = DateTimeOffset.Now.Date;
        lock (_l)
            return _history.Where(s => s.Start.LocalDateTime.Date == today).Sum(s => s.DurationSec) + (Current?.DurationSec ?? 0);
    }

    private static List<GameSession> Load()
    {
        try { return File.Exists(AppPaths.SessionsFile) ? JsonSerializer.Deserialize<List<GameSession>>(File.ReadAllText(AppPaths.SessionsFile), ConfigStore.Json) ?? new() : new(); }
        catch { return new(); }
    }

    private void Save() => File.WriteAllText(AppPaths.SessionsFile, JsonSerializer.Serialize(_history, ConfigStore.Json));
}

/// <summary>
/// Frame-rate statistics from Intel PresentMon (the same ETW frame data the NVIDIA overlay and
/// CapFrameX use). Needs PresentMon's console exe and either admin rights or membership of the
/// "Performance Log Users" group. When missing, FPS is reported as unavailable with the reason.
/// </summary>
public sealed class FpsMonitor : BackgroundService
{
    private readonly ConfigStore _cfg;
    private readonly GameTracker _games;
    private readonly Hub _hub;
    private readonly object _l = new();
    private readonly Queue<(DateTime t, double ms)> _frames = new();
    private readonly List<double> _session = new();
    private Process? _pm;
    private int _pmPid;
    public string? Unavailable { get; private set; } = "No game running";

    public FpsMonitor(ConfigStore cfg, GameTracker games, Hub hub) { _cfg = cfg; _games = games; _hub = hub; }

    public string? PresentMonExe
    {
        get
        {
            var p = _cfg.Current.Games.PresentMonPath;
            if (!string.IsNullOrWhiteSpace(p) && File.Exists(p)) return p;
            var local = Path.Combine(AppContext.BaseDirectory, "tools");
            if (Directory.Exists(local)) { var f = Directory.GetFiles(local, "PresentMon*.exe").FirstOrDefault(); if (f != null) return f; }
            var appTools = Directory.GetFiles(AppPaths.Tools, "PresentMon*.exe").FirstOrDefault();
            if (appTools != null) return appTools;
            // winget installs it per user under WinGet\Packages\Intel.PresentMon.Console_*
            try
            {
                var pk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet", "Packages");
                if (Directory.Exists(pk))
                    foreach (var d in Directory.GetDirectories(pk, "Intel.PresentMon*"))
                        if (Directory.GetFiles(d, "presentmon*.exe", SearchOption.AllDirectories).FirstOrDefault() is { } f) return f;
            }
            catch { }
            return null;
        }
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(ct))
        {
            var g = _games.Current;
            if (g == null || g.Pid == 0) { Stop(); Unavailable = g == null ? "No game running" : "Game process not identified"; Publish(); continue; }
            if (_pm == null || _pm.HasExited || _pmPid != g.Pid)
            {
                Stop();
                lock (_l) { _session.Clear(); _frames.Clear(); }
                var exe = PresentMonExe;
                if (exe == null) { Unavailable = "PresentMon not installed"; Publish(); continue; }
                StartPresentMon(exe, g.Pid);
            }
            Publish();
        }
    }

    private void StartPresentMon(string exe, int pid)
    {
        try
        {
            var psi = new ProcessStartInfo(exe, $"--process_id {pid} --output_stdout --stop_existing_session --session_name GeminiPCCompanion --no_console_stats --v1_metrics")
            { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
            _pm = Process.Start(psi)!;
            _pmPid = pid;
            Unavailable = null;
            int col = -1;
            _pm.OutputDataReceived += (_, e) =>
            {
                if (e.Data == null) return;
                var f = e.Data.Split(',');
                if (col < 0)
                {
                    col = Array.FindIndex(f, h => h is "MsBetweenPresents" or "FrameTime" or "msBetweenPresents");
                    return;
                }
                if (col < f.Length && double.TryParse(f[col], NumberStyles.Float, CultureInfo.InvariantCulture, out var ms) && ms > 0 && ms < 1000)
                    lock (_l)
                    {
                        _frames.Enqueue((DateTime.UtcNow, ms));
                        while (_frames.Count > 0 && (DateTime.UtcNow - _frames.Peek().t).TotalSeconds > 10) _frames.Dequeue();
                        _session.Add(ms);
                        if (_session.Count > 200_000) _session.RemoveRange(0, 50_000);
                    }
            };
            _pm.ErrorDataReceived += (_, e) =>
            {
                if (e.Data == null) return;
                if (e.Data.Contains("access", StringComparison.OrdinalIgnoreCase) || e.Data.Contains("elevat", StringComparison.OrdinalIgnoreCase))
                    Unavailable = "PresentMon needs admin rights or the 'Performance Log Users' group";
            };
            _pm.BeginOutputReadLine();
            _pm.BeginErrorReadLine();
        }
        catch (Exception ex) { Unavailable = "PresentMon failed to start: " + ex.Message; _pm = null; }
    }

    private void Stop()
    {
        try { if (_pm is { HasExited: false }) _pm.Kill(); } catch { }
        _pm?.Dispose(); _pm = null; _pmPid = 0;
    }

    public object Stats()
    {
        lock (_l)
        {
            if (Unavailable != null || _session.Count < 10) return new { available = false, reason = Unavailable ?? "Collecting frames…" };
            var last1 = _frames.Where(f => (DateTime.UtcNow - f.t).TotalSeconds <= 1).Select(f => f.ms).ToList();
            var cur = last1.Count > 0 ? 1000 / last1.Average() : (double?)null;
            var sorted = _session.OrderByDescending(x => x).ToList();
            var worst1 = sorted.Take(Math.Max(1, sorted.Count / 100)).Average();
            return new
            {
                available = true,
                fps = cur.HasValue ? Math.Round(cur.Value) : (double?)null,
                frameTimeMs = last1.Count > 0 ? Math.Round(last1.Average(), 2) : (double?)null,
                avg = Math.Round(1000 / _session.Average(), 1),
                min = Math.Round(1000 / sorted[0], 1),
                max = Math.Round(1000 / sorted[^1], 1),
                low1 = Math.Round(1000 / worst1, 1),
                frames = _session.Count,
                history = _frames.GroupBy(f => f.t.ToString("HH:mm:ss")).Select(g => Math.Round(1000 / g.Average(x => x.ms))).ToList(),
            };
        }
    }

    private void Publish() => _hub.Publish("fps", Stats());
    public override Task StopAsync(CancellationToken ct) { Stop(); return base.StopAsync(ct); }
}

