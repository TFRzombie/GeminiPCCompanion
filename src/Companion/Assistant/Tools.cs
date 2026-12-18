using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Text.Json;
using Companion.Core;
using Companion.Diagnostics;
using Companion.Games;
using Companion.Integrations;
using Companion.Monitoring;
using Companion.Win;
using static Companion.Assistant.Schema;

namespace Companion.Assistant;

/// <summary>
/// The built-in tool catalog. Each tool is a small, typed, validated action. To add a capability,
/// add a ToolDef here (or in a new file with the same pattern) and it shows up for Gemini, in the
/// Tools page, and in Security permissions automatically.
/// </summary>
public static class BuiltInTools
{
    public static void Register(IServiceProvider sp)
    {
        var reg = sp.GetRequiredService<ToolRegistry>();
        var tel = sp.GetRequiredService<Telemetry>();
        var procs = sp.GetRequiredService<ProcessSnapshot>();
        var lib = sp.GetRequiredService<GameLibrary>();
        var games = sp.GetRequiredService<GameTracker>();
        var fps = sp.GetRequiredService<FpsMonitor>();
        var media = sp.GetRequiredService<MediaService>();
        var spotify = sp.GetRequiredService<SpotifyApi>();
        var notes = sp.GetRequiredService<NotificationService>();
        var weather = sp.GetRequiredService<WeatherService>();
        var apps = sp.GetRequiredService<StartApps>();
        var diag = sp.GetRequiredService<DiagnosticsService>();
        var hub = sp.GetRequiredService<Hub>();
        var cfg = sp.GetRequiredService<ConfigStore>();
        var history = sp.GetRequiredService<ExecutionHistory>();
        var phone = sp.GetRequiredService<PhoneLink>();
        AssistantService Asst() => sp.GetRequiredService<AssistantService>();

        string Home() => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        bool InHome(string p) => Path.GetFullPath(p).StartsWith(Home() + "\\", StringComparison.OrdinalIgnoreCase);
        string Expand(string p) => Environment.ExpandEnvironmentVariables(p.Replace("~", Home()))
            .Replace("%DESKTOP%", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        string KnownFolder(string? p) => (p ?? "").Trim().ToLowerInvariant() switch
        {
            "" or "home" => Home(),
            "desktop" => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            "documents" => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "downloads" => Path.Combine(Home(), "Downloads"),
            "pictures" => Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            "videos" => Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            "music" => Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
            "screenshots" => AppPaths.Screenshots,
            _ => Expand(p!),
        };

        // ============ SYSTEM INFO ============
        reg.Add(new ToolDef
        {
            Name = "get_pc_status", Category = "System", Panel = "pc",
            Description = "Live PC readings: CPU load/clock/temperature, GPU load/temp/clock/VRAM, RAM, every drive's space, network, uptime, foreground app, current mode (gaming/idle/desktop). Values that can't be measured are null.",
            Run = (a, c) => Task.FromResult<object>(tel.Latest),
        });
        reg.Add(new ToolDef
        {
            Name = "list_processes", Category = "System",
            Description = "Running processes grouped by name with memory use. Use to find what's using resources or whether an app is running.",
            Parameters = Obj(("filter", Str("Optional name filter, e.g. 'chrome'"), false), ("top", Int("How many to return, default 15"), false)),
            Run = (a, c) =>
            {
                var f = a.S("filter");
                var list = procs.All.Where(p => f == null || p.Name.Contains(f, StringComparison.OrdinalIgnoreCase))
                    .GroupBy(p => p.Name).Select(g => new { name = g.Key, count = g.Count(), memoryMb = g.Sum(x => x.WorkingSetMb), path = g.First().Path })
                    .OrderByDescending(x => x.memoryMb).Take(a.I("top") ?? 15).ToList();
                return Task.FromResult<object>(new { total = procs.All.Count, processes = list });
            },
        });
        reg.Add(new ToolDef
        {
            Name = "list_tools", Category = "System",
            Description = "List every tool/capability this assistant has, with its risk level and whether it's enabled.",
            Run = (a, c) => Task.FromResult<object>(reg.All.Select(t => new { t.Name, t.Category, t.Description, risk = t.Risk.ToString(), permission = reg.Permission(t) })),
        });
        reg.Add(new ToolDef
        {
            Name = "report_missing_capability", Category = "System",
            Description = "Record that the user asked for something no tool can do yet, so a developer can build it. Describe the needed tool precisely.",
            Parameters = Obj(("request", Str("What the user asked for"), true), ("proposed_tool", Str("Name and behaviour of the tool that would do it"), true)),
            Run = (a, c) =>
            {
                lock (reg.MissingCapabilities) reg.MissingCapabilities.Insert(0, new { time = DateTimeOffset.Now, request = a.Req("request"), proposal = a.Req("proposed_tool") });
                File.AppendAllText(Path.Combine(AppPaths.Root, "capability-requests.jsonl"), JsonSerializer.Serialize(new { time = DateTimeOffset.Now, request = a.S("request"), proposal = a.S("proposed_tool") }) + "\n");
                return Task.FromResult<object>(new { recorded = true });
            },
        });
        reg.Add(new ToolDef
        {
            Name = "list_startup_programs", Category = "System",
            Description = "Programs that start automatically with Windows (registry Run keys and Startup folders).",
            Run = (a, c) => Task.FromResult<object>(DiagnosticsService.StartupPrograms()),
        });
        reg.Add(new ToolDef
        {
            Name = "get_execution_history", Category = "System",
            Description = "Recent actions this assistant and the dashboard performed, with results.",
            Parameters = Obj(("count", Int("Default 15"), false)),
            Run = (a, c) => Task.FromResult<object>(history.Recent(a.I("count") ?? 15)),
        });

        // ============ APPS ============
        reg.Add(new ToolDef
        {
            Name = "open_app", Category = "Apps",
            Description = "Open any installed Windows app by name (anything in the Start menu: Discord, Spotify, Steam, Chrome, OBS, Notepad, Calculator, Settings…). If it's already running it is brought to the front.",
            Parameters = Obj(("name", Str("App name as the user said it"), true)),
            Run = (a, c) =>
            {
                var name = a.Req("name");
                var running = procs.All.Where(p => p.Name.Equals(name.Replace(" ", ""), StringComparison.OrdinalIgnoreCase)).ToList();
                foreach (var r in running)
                {
                    try { using var p = Process.GetProcessById(r.Id); if (p.MainWindowHandle != IntPtr.Zero && Native.Focus(p)) return Task.FromResult<object>(new { opened = r.Name, alreadyRunning = true }); } catch { }
                }
                var hits = apps.Find(name);
                if (hits.Count == 0) throw new InvalidOperationException($"No installed app called '{name}' in the Start menu.");
                StartApps.Launch(hits[0]);
                return Task.FromResult<object>(new { opened = hits[0].Name, otherMatches = hits.Skip(1).Select(h => h.Name) });
            },
        });
        reg.Add(new ToolDef
        {
            Name = "close_app", Category = "Apps", Risk = Risk.Confirm,
            Description = "Close a running app by process name. Asks it to close normally; force kills only if force=true. Unsaved work may be lost.",
            Parameters = Obj(("name", Str("Process or app name, e.g. 'chrome', 'Discord'"), true), ("force", Bool("Kill immediately instead of asking the app to close"), false)),
            Describe = a => $"Close {a.S("name")}{(a.B("force") == true ? " (force kill)" : "")}",
            Run = async (a, c) =>
            {
                var name = a.Req("name").Replace(".exe", "", StringComparison.OrdinalIgnoreCase);
                var protectedNames = new[] { "explorer", "csrss", "winlogon", "lsass", "svchost", "System", "dwm", "services", "smss", "wininit", "GeminiPCCompanion" };
                if (protectedNames.Contains(name, StringComparer.OrdinalIgnoreCase)) throw new InvalidOperationException($"'{name}' is a protected system process and won't be closed.");
                var list = Process.GetProcessesByName(name);
                if (list.Length == 0) list = Process.GetProcesses().Where(p => p.ProcessName.Contains(name, StringComparison.OrdinalIgnoreCase) && !protectedNames.Contains(p.ProcessName, StringComparer.OrdinalIgnoreCase)).ToArray();
                if (list.Length == 0) throw new InvalidOperationException($"'{name}' isn't running.");
                int closed = 0;
                foreach (var p in list)
                    using (p)
                    {
                        try
                        {
                            if (a.B("force") == true) { p.Kill(true); closed++; continue; }
                            if (p.MainWindowHandle != IntPtr.Zero) { p.CloseMainWindow(); if (await Task.Run(() => p.WaitForExit(5000))) closed++; }
                        }
                        catch { }
                    }
                await Task.Delay(300);
                var still = Process.GetProcessesByName(list[0].ProcessName).Length;
                return new { process = list[0].ProcessName, closedProcesses = closed, stillRunning = still, note = still > 0 && a.B("force") != true ? "Some processes are background helpers or didn't close; use force to end them." : null };
            },
        });

        // ============ GAMES ============
        reg.Add(new ToolDef
        {
            Name = "search_games", Category = "Games",
            Description = "Search installed games across Steam (all library folders on every drive), Epic, Xbox app and configured folders. Fuzzy matches names.",
            Parameters = Obj(("query", Str("Game name or part of it"), true)),
            Run = (a, c) => Task.FromResult<object>(lib.Search(a.Req("query")).Select(x => new { x.game.Id, x.game.Name, x.game.Source, x.game.Installed, x.game.InstallDir, x.game.SizeGb, x.game.LastPlayed, match = Math.Round(x.score) })),
        });
        reg.Add(new ToolDef
        {
            Name = "list_games", Category = "Games",
            Description = "List installed games. sort: 'recently_installed' (find a game downloaded recently), 'recently_played', 'name' or 'size'.",
            Parameters = Obj(("sort", Str("Sort order", "recently_installed", "recently_played", "name", "size"), false), ("source", Str("Optional: Steam, Epic, Xbox, Folder"), false), ("limit", Int("Default 15"), false)),
            Run = (a, c) =>
            {
                IEnumerable<Game> q = lib.All.Where(g => g.Installed);
                if (a.S("source") is { } s) q = q.Where(g => g.Source.Equals(s, StringComparison.OrdinalIgnoreCase));
                q = a.S("sort") switch
                {
                    "recently_played" => q.OrderByDescending(g => g.LastPlayed ?? DateTimeOffset.MinValue),
                    "name" => q.OrderBy(g => g.Name),
                    "size" => q.OrderByDescending(g => g.SizeGb ?? 0),
                    _ => q.OrderByDescending(g => g.InstalledAt ?? DateTimeOffset.MinValue),
                };
                var all = lib.All;
                return Task.FromResult<object>(new { total = all.Count(g => g.Installed), games = q.Take(a.I("limit") ?? 15).Select(g => new { g.Name, g.Source, g.SizeGb, g.InstalledAt, g.LastPlayed, g.InstallDir }) });
            },
        });
        reg.Add(new ToolDef
        {
            Name = "launch_game", Category = "Games", Panel = "game",
            Description = "Find a game by name and launch it through its own launcher (Steam/Epic/Xbox). Waits up to 60 s to confirm the game process actually started. If several games match, returns them so you can ask which one.",
            Parameters = Obj(("name", Str("Game name"), true)),
            Run = async (a, c) =>
            {
                var hits = lib.Search(a.Req("name"));
                if (hits.Count == 0) return new { launched = false, reason = $"No game matching '{a.S("name")}' was found in Steam, Epic, Xbox or configured folders." };
                var top = hits[0];
                if (hits.Count > 1 && hits[1].score >= top.score - 3 && top.score < 95)
                    return new { launched = false, reason = "Several games match; ask the user which one.", matches = hits.Take(5).Select(h => h.game.Name) };
                var g = top.game;
                if (!g.Installed) return new { launched = false, game = g.Name, reason = $"{g.Name} is in your {g.Source} library but not installed." };
                if (games.Current?.GameId == g.Id) return new { launched = true, game = g.Name, alreadyRunning = true };
                var how = lib.Launch(g);
                hub.Publish("toast", new { text = $"Launching {g.Name}…" });
                var until = DateTime.UtcNow.AddSeconds(60);
                while (DateTime.UtcNow < until && !c.Ct.IsCancellationRequested)
                {
                    await Task.Delay(1500, c.Ct);
                    if (games.Current?.GameId == g.Id) return new { launched = true, game = g.Name, via = g.Source, confirmed = "Game process detected; session tracking started." };
                }
                return new { launched = false, game = g.Name, via = how, reason = "Launch was requested from the launcher, but the game process hasn't appeared in 60 seconds (the launcher may be updating or showing a prompt)." };
            },
        });
        reg.Add(new ToolDef
        {
            Name = "get_game_session", Category = "Games", Panel = "game",
            Description = "The current game and how long it has been running, other running games, recent sessions, and total play time today.",
            Run = (a, c) => Task.FromResult(games.State()),
        });
        reg.Add(new ToolDef
        {
            Name = "get_fps_stats", Category = "Games", Panel = "fps",
            Description = "Frame-rate stats for the running game: current FPS, average, min, max, 1% low, frame time. Reports unavailable (with reason) if it can't be measured.",
            Run = (a, c) => Task.FromResult(fps.Stats()),
        });

        // ============ WINDOWS ============
        reg.Add(new ToolDef
        {
            Name = "take_screenshot", Category = "Windows",
            Description = "Take a screenshot of all monitors (or just the primary) and save it as PNG in Pictures\\Screenshots\\GeminiPCCompanion.",
            Parameters = Obj(("monitor", Str("all or primary", "all", "primary"), false)),
            Run = (a, c) =>
            {
                Directory.CreateDirectory(AppPaths.Screenshots);
                var screens = System.Windows.Forms.Screen.AllScreens;
                var rect = a.S("monitor") == "primary" ? System.Windows.Forms.Screen.PrimaryScreen!.Bounds
                    : screens.Select(s => s.Bounds).Aggregate(Rectangle.Union);
                using var bmp = new Bitmap(rect.Width, rect.Height);
                using (var gfx = Graphics.FromImage(bmp)) gfx.CopyFromScreen(rect.Location, Point.Empty, rect.Size);
                var file = Path.Combine(AppPaths.Screenshots, $"Screenshot {DateTime.Now:yyyy-MM-dd HH-mm-ss}.png");
                bmp.Save(file, ImageFormat.Png);
                hub.Publish("toast", new { text = "Screenshot saved" });
                return Task.FromResult<object>(new { saved = file, width = rect.Width, height = rect.Height, monitors = a.S("monitor") == "primary" ? 1 : screens.Length });
            },
        });
        ToolDef Simple(string name, string desc, string exe) => new()
        {
            Name = name, Category = "Windows", Description = desc,
            Run = (a, c) => { Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true }); return Task.FromResult<object>(new { done = name }); },
        };
        reg.Add(Simple("open_task_manager", "Open Windows Task Manager.", "taskmgr.exe"));
        reg.Add(new ToolDef
        {
            Name = "open_file_explorer", Category = "Windows",
            Description = "Open File Explorer, optionally at a folder (path, or one of: desktop, documents, downloads, pictures, videos, music, screenshots, or a drive like F:).",
            Parameters = Obj(("path", Str("Folder to open"), false)),
            Run = (a, c) =>
            {
                var p = a.S("path");
                var target = string.IsNullOrWhiteSpace(p) ? null : KnownFolder(p.Length == 2 && p[1] == ':' ? p + "\\" : p);
                if (target != null && !Directory.Exists(target) && !File.Exists(target)) throw new DirectoryNotFoundException($"'{target}' doesn't exist.");
                Process.Start(new ProcessStartInfo("explorer.exe", target == null ? "" : (File.Exists(target) ? $"/select,\"{target}\"" : $"\"{target}\"")) { UseShellExecute = true });
                return Task.FromResult<object>(new { opened = target ?? "File Explorer" });
            },
        });
        reg.Add(new ToolDef
        {
            Name = "open_windows_settings", Category = "Windows",
            Description = "Open a Windows Settings page: display, sound, bluetooth, network, wifi, windowsupdate, storage, apps, startup, gaming, privacy, power, notifications, nightlight, or 'home'.",
            Parameters = Obj(("page", Str("Settings page"), false)),
            Run = (a, c) =>
            {
                var map = new Dictionary<string, string> { ["display"] = "display", ["sound"] = "sound", ["bluetooth"] = "bluetooth", ["network"] = "network-status", ["wifi"] = "network-wifi", ["windowsupdate"] = "windowsupdate", ["storage"] = "storagesense", ["apps"] = "appsfeatures", ["startup"] = "startupapps", ["gaming"] = "gaming-gamemode", ["privacy"] = "privacy", ["power"] = "powersleep", ["notifications"] = "notifications", ["nightlight"] = "nightlight", ["home"] = "" };
                var key = (a.S("page") ?? "home").ToLowerInvariant().Replace(" ", "");
                var uri = "ms-settings:" + (map.TryGetValue(key, out var v) ? v : key);
                Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
                return Task.FromResult<object>(new { opened = uri });
            },
        });
        reg.Add(new ToolDef
        {
            Name = "lock_pc", Category = "Windows", Description = "Lock Windows (shows the lock screen; nothing is closed).",
            Run = (a, c) => Task.FromResult<object>(new { locked = Native.LockWorkStation() }),
        });
        reg.Add(new ToolDef
        {
            Name = "sleep_pc", Category = "Windows", Risk = Risk.Confirm, Description = "Put the PC to sleep.",
            Describe = _ => "Put the PC to sleep",
            Run = async (a, c) => { await Task.Delay(1500); return new { sleeping = Native.SetSuspendState(false, false, false) }; },
        });
        reg.Add(new ToolDef
        {
            Name = "restart_pc", Category = "Windows", Risk = Risk.Dangerous,
            Description = "Restart the PC after a 60 second countdown (cancel_shutdown stops it). Unsaved work in open apps may be lost.",
            Describe = _ => "RESTART the PC in 60 seconds",
            Run = (a, c) => { Process.Start(new ProcessStartInfo("shutdown", "/r /t 60 /c \"Restart requested from Gemini PC Companion\"") { CreateNoWindow = true, UseShellExecute = false }); return Task.FromResult<object>(new { restartingInSeconds = 60, cancelWith = "cancel_shutdown" }); },
        });
        reg.Add(new ToolDef
        {
            Name = "shutdown_pc", Category = "Windows", Risk = Risk.Dangerous,
            Description = "Shut down the PC after a 60 second countdown (cancel_shutdown stops it). Unsaved work in open apps may be lost.",
            Describe = _ => "SHUT DOWN the PC in 60 seconds",
            Run = (a, c) => { Process.Start(new ProcessStartInfo("shutdown", "/s /t 60 /c \"Shutdown requested from Gemini PC Companion\"") { CreateNoWindow = true, UseShellExecute = false }); return Task.FromResult<object>(new { shuttingDownInSeconds = 60, cancelWith = "cancel_shutdown" }); },
        });
        reg.Add(new ToolDef
        {
            Name = "cancel_shutdown", Category = "Windows", Description = "Cancel a pending restart or shutdown countdown.",
            Run = (a, c) => { var p = Process.Start(new ProcessStartInfo("shutdown", "/a") { CreateNoWindow = true, UseShellExecute = false })!; p.WaitForExit(5000); return Task.FromResult<object>(new { cancelled = p.ExitCode == 0, note = p.ExitCode == 0 ? null : "No shutdown was pending." }); },
        });
        reg.Add(new ToolDef
        {
            Name = "open_url", Category = "Windows", Description = "Open a website in the default browser (http/https only). For searches, pass a search URL.",
            Parameters = Obj(("url", Str("Full http(s) URL"), true)),
            Run = (a, c) =>
            {
                var u = a.Req("url");
                if (!u.StartsWith("http")) u = "https://" + u;
                if (!Uri.TryCreate(u, UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https")) throw new ArgumentException("Only http/https links can be opened.");
                Process.Start(new ProcessStartInfo(uri.ToString()) { UseShellExecute = true });
                return Task.FromResult<object>(new { opened = uri.ToString() });
            },
        });

        // ============ FILES ============
        reg.Add(new ToolDef
        {
            Name = "search_files", Category = "Files",
            Description = "Search for files by name in a folder (default: your user folder) and/or by recent modification. E.g. find what you downloaded yesterday: folder='downloads', modified_within_hours=48.",
            Parameters = Obj(("name_contains", Str("Text in the file name (optional)"), false), ("folder", Str("Folder or known name: home, desktop, documents, downloads, pictures, videos, or a path like F:\\"), false),
                ("extension", Str("e.g. .zip, .mp4"), false), ("modified_within_hours", Int("Only files changed in the last N hours"), false), ("limit", Int("Default 20"), false)),
            Run = (a, c) => Task.Run<object>(() =>
            {
                var root = KnownFolder(a.S("folder"));
                if (!Directory.Exists(root)) throw new DirectoryNotFoundException($"Folder '{root}' doesn't exist.");
                var name = a.S("name_contains"); var ext = a.S("extension"); var hrs = a.I("modified_within_hours");
                var since = hrs.HasValue ? DateTime.Now.AddHours(-hrs.Value) : DateTime.MinValue;
                var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System | FileAttributes.ReparsePoint, MaxRecursionDepth = 8 };
                var sw = Stopwatch.StartNew(); int scanned = 0;
                var found = new List<FileInfo>();
                foreach (var f in Directory.EnumerateFiles(root, string.IsNullOrEmpty(name) ? "*" : $"*{name}*", opts))
                {
                    if (++scanned > 300_000 || sw.Elapsed.TotalSeconds > 20 || c.Ct.IsCancellationRequested) break;
                    if (f.Contains("\\AppData\\") || f.Contains("\\node_modules\\") || f.Contains("\\.git\\")) continue;
                    if (ext != null && !f.EndsWith(ext.StartsWith('.') ? ext : "." + ext, StringComparison.OrdinalIgnoreCase)) continue;
                    var fi = new FileInfo(f);
                    if (fi.LastWriteTime < since && fi.CreationTime < since) continue;
                    found.Add(fi);
                }
                var limit = a.I("limit") ?? 20;
                return new
                {
                    folder = root, scanned, truncated = scanned > 300_000 || sw.Elapsed.TotalSeconds > 20,
                    results = found.OrderByDescending(f => f.LastWriteTime).Take(limit).Select(f => new { path = f.FullName, sizeMb = Math.Round(f.Length / 1048576.0, 1), modified = f.LastWriteTime }),
                };
            }, c.Ct),
        });
        reg.Add(new ToolDef
        {
            Name = "open_file", Category = "Files",
            Description = "Open a file with its default app. Opening programs or scripts (.exe, .bat, .ps1…) requires approval.",
            Parameters = Obj(("path", Str("Full file path"), true)),
            RiskFor = a => IsExecutable(a.S("path") ?? "") ? Risk.Confirm : Risk.Safe,
            Describe = a => $"Run the program/script {a.S("path")}",
            Run = (a, c) =>
            {
                var p = Expand(a.Req("path"));
                if (!File.Exists(p)) throw new FileNotFoundException($"'{p}' doesn't exist.");
                Process.Start(new ProcessStartInfo(p) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(p)! });
                return Task.FromResult<object>(new { opened = p });
            },
        });
        reg.Add(new ToolDef
        {
            Name = "create_folder", Category = "Files",
            Description = "Create a folder. Inside your user folder it runs directly; anywhere else needs approval.",
            Parameters = Obj(("path", Str("Folder path, e.g. ~/Desktop/Clips or F:\\Recordings"), true)),
            RiskFor = a => InHome(Expand(a.S("path") ?? "")) ? Risk.Safe : Risk.Confirm,
            Describe = a => $"Create folder {a.S("path")}",
            Run = (a, c) =>
            {
                var p = Path.GetFullPath(Expand(a.Req("path")));
                if (Directory.Exists(p)) return Task.FromResult<object>(new { path = p, existed = true });
                Directory.CreateDirectory(p);
                return Task.FromResult<object>(new { created = p });
            },
        });
        reg.Add(new ToolDef
        {
            Name = "move_file", Category = "Files", Risk = Risk.Confirm,
            Description = "Move or rename a file or folder. Never overwrites an existing destination.",
            Parameters = Obj(("source", Str("Current path"), true), ("destination", Str("New path or destination folder"), true)),
            Describe = a => $"Move {a.S("source")} → {a.S("destination")}",
            Run = (a, c) => Task.Run<object>(() =>
            {
                var src = Path.GetFullPath(Expand(a.Req("source")));
                var dst = Path.GetFullPath(Expand(a.Req("destination")));
                var sys = new[] { Environment.GetFolderPath(Environment.SpecialFolder.Windows), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) };
                if (sys.Any(s => src.StartsWith(s, StringComparison.OrdinalIgnoreCase) || dst.StartsWith(s, StringComparison.OrdinalIgnoreCase))) throw new UnauthorizedAccessException("Moving files in Windows or Program Files is blocked.");
                if (Directory.Exists(dst)) dst = Path.Combine(dst, Path.GetFileName(src));
                if (File.Exists(dst) || Directory.Exists(dst)) throw new IOException($"'{dst}' already exists; not overwriting.");
                if (File.Exists(src)) File.Move(src, dst);
                else if (Directory.Exists(src))
                {
                    if (Path.GetPathRoot(src)!.Equals(Path.GetPathRoot(dst), StringComparison.OrdinalIgnoreCase)) Directory.Move(src, dst);
                    else throw new InvalidOperationException("Moving folders between drives isn't supported yet; move files individually.");
                }
                else throw new FileNotFoundException($"'{src}' doesn't exist.");
                return new { moved = src, to = dst };
            }),
        });

        // ============ MEDIA ============
        reg.Add(new ToolDef
        {
            Name = "get_now_playing", Category = "Media", Panel = "media",
            Description = "What's playing on the PC right now (Spotify or any media app): title, artist, album, play state, position, volume, Spotify playlist if the account is linked.",
            Run = (a, c) => Task.FromResult<object>(media.Latest with { ArtDataUrl = media.Latest.ArtDataUrl != null ? "(album art available)" : null }),
        });
        reg.Add(new ToolDef
        {
            Name = "media_control", Category = "Media", Panel = "media",
            Description = "Control the playing media app (Spotify, browser, etc.): play, pause, toggle, next, previous, stop.",
            Parameters = Obj(("action", Str("Action", "play", "pause", "toggle", "next", "previous", "stop"), true)),
            Run = async (a, c) => new { result = await media.Control(a.Req("action")), nowPlaying = new { media.Latest.Title, media.Latest.Artist, media.Latest.Status } },
        });
        reg.Add(new ToolDef
        {
            Name = "set_volume", Category = "Media",
            Description = "Set the PC's master volume (0-100) and/or mute/unmute the default speakers.",
            Parameters = Obj(("percent", Int("0-100"), false), ("mute", Bool("true to mute, false to unmute"), false)),
            Run = (a, c) => Task.FromResult<object>(new { result = media.SetSystemVolume(a.I("percent"), a.B("mute")) }),
        });
        reg.Add(new ToolDef
        {
            Name = "set_app_volume", Category = "Media",
            Description = "Set one app's volume in the Windows mixer (e.g. Spotify, Discord, a game) 0-100.",
            Parameters = Obj(("app", Str("Process name, e.g. Spotify, Discord"), true), ("percent", Int("0-100"), true)),
            Run = (a, c) => Task.FromResult<object>(new { result = media.SetAppVolume(a.Req("app"), a.I("percent") ?? 50) }),
        });
        reg.Add(new ToolDef
        {
            Name = "list_audio_devices", Category = "Media", Description = "Audio output devices and which one is the default.",
            Run = (a, c) => Task.FromResult<object>(media.AudioDevices()),
        });
        reg.Add(new ToolDef
        {
            Name = "spotify_play_playlist", Category = "Media", Panel = "media",
            Description = "Play one of the user's Spotify playlists by (partial) name, e.g. 'gaming'. Needs the Spotify account linked in Settings and Spotify Premium.",
            Parameters = Obj(("name", Str("Playlist name or part of it"), true)),
            Run = async (a, c) => new { result = await spotify.PlayPlaylist(a.Req("name")) },
        });
        reg.Add(new ToolDef
        {
            Name = "spotify_play", Category = "Media", Panel = "media",
            Description = "Search Spotify and play a track, album or artist. Needs the Spotify account linked and Premium.",
            Parameters = Obj(("query", Str("What to play"), true), ("type", Str("track, album or artist", "track", "album", "artist"), false)),
            Run = async (a, c) => new { result = await spotify.Search(a.Req("query"), a.S("type") ?? "track") },
        });
        reg.Add(new ToolDef
        {
            Name = "list_spotify_playlists", Category = "Media", Description = "The user's Spotify playlists (needs the account linked).",
            Run = async (a, c) => (await spotify.Playlists()).Select(p => new { p.name, p.tracks }).ToList(),
        });

        // ============ NOTIFICATIONS ============
        reg.Add(new ToolDef
        {
            Name = "get_notifications", Category = "Notifications", Panel = "notification",
            Description = "Recent Windows notifications (Discord, Steam, Windows, any app) with app, title, message, time, unread state. Use count=1 for 'show my last notification'.",
            Parameters = Obj(("count", Int("Default 5"), false), ("app", Str("Only from this app, e.g. Discord"), false)),
            Run = (a, c) =>
            {
                var list = notes.Recent(100).Where(n => a.S("app") is not { } app || n.App.Contains(app, StringComparison.OrdinalIgnoreCase)).Take(a.I("count") ?? 5).ToList();
                if (notes.Unavailable != null && list.Count == 0) throw new InvalidOperationException("Can't read Windows notifications: " + notes.Unavailable);
                return Task.FromResult<object>(new { count = list.Count, unreadTotal = notes.Recent(200).Count(n => n.Unread), notifications = list.Select(n => new { n.App, n.Title, n.Body, n.Time, n.Unread, hasImage = n.Images.Count > 0, n.Hidden }) });
            },
        });
        reg.Add(new ToolDef
        {
            Name = "mark_notifications_read", Category = "Notifications", Description = "Mark all notifications as read on the dashboard.",
            Run = (a, c) => { notes.MarkRead(null); return Task.FromResult<object>(new { done = true }); },
        });

        // ============ WEATHER ============
        reg.Add(new ToolDef
        {
            Name = "get_weather", Category = "Weather", Panel = "weather",
            Description = "Current weather and forecast (next hours and 6 days) for the configured location, from Open-Meteo.",
            Run = async (a, c) =>
            {
                if (weather.FetchedAt == null || (DateTimeOffset.Now - weather.FetchedAt.Value).TotalMinutes > 10) await weather.Refresh();
                return weather.Current ?? throw new InvalidOperationException(weather.Error ?? "Weather not loaded yet.");
            },
        });

        // ============ DIAGNOSTICS ============
        reg.Add(new ToolDef
        {
            Name = "run_diagnostics", Category = "Diagnostics", Panel = "diagnostics",
            Description = "Run real read-only health checks and get a report with issues, severity, evidence and recommended fixes. scope: full, hardware, windows, storage, network, gaming, apps. speed_test adds a bandwidth test.",
            Parameters = Obj(("scope", Str("What to check", DiagnosticsService.Scopes), false), ("speed_test", Bool("Include a download/upload test (~30 MB)"), false)),
            Run = async (a, c) => DiagnosticsService.Summary(await diag.Run(a.S("scope") ?? "full", a.B("speed_test") == true, c.Ct)),
        });
        reg.Add(new ToolDef
        {
            Name = "get_phone_status", Category = "Phone", Panel = "network",
            Description = "The Android phone plugged into the PC by USB: model, battery, carrier and mobile network, and whether it is sharing its mobile data with the PC (phone internet mode off/backup/on).",
            Run = async (a, c) => await phone.Refresh(),
        });
        reg.Add(new ToolDef
        {
            Name = "set_phone_internet", Category = "Phone", Panel = "network", Risk = Risk.Confirm,
            Description = "Use the phone's mobile data as the PC's internet over USB tethering. mode: 'on' (use phone data now), 'off', or 'backup' (only when the PC's own internet drops). Uses the user's mobile data plan.",
            Parameters = Obj(("mode", Str("on, off or backup"), true)),
            Run = async (a, c) =>
            {
                var mode = a.Req("mode").ToLowerInvariant();
                if (mode is not ("on" or "off" or "backup")) throw new ArgumentException("mode must be on, off or backup");
                cfg.Update(x => x.Phone.TetherMode = mode);
                return new { result = mode == "backup" ? "Backup mode on: the phone's data is used only if the PC's internet drops." : await phone.SetTether(mode == "on", "assistant") };
            },
        });
        reg.Add(new ToolDef
        {
            Name = "check_network", Category = "Diagnostics", Panel = "network",
            Description = "Quick network check: connection, latency to internet and router, jitter, packet loss, Wi-Fi signal, current traffic. Use for 'why is my internet slow'. Set speed_test=true to measure bandwidth.",
            Parameters = Obj(("speed_test", Bool("Also run a ~30 MB speed test"), false)),
            Run = async (a, c) =>
            {
                var r = await diag.Run("network", a.B("speed_test") == true, c.Ct);
                return new { live = tel.Latest.Net, wifi = DiagnosticsService.Wifi().Where(k => k.Key is "SSID" or "Signal" or "Radio type" or "Band" or "Channel" or "Receive rate (Mbps)" or "Transmit rate (Mbps)").ToDictionary(k => k.Key, k => k.Value), checks = r.Checks };
            },
        });
        reg.Add(new ToolDef
        {
            Name = "flush_dns", Category = "Diagnostics", Risk = Risk.Confirm, Description = "Clear Windows' DNS cache (safe fix for sites not loading / slow lookups), then verify lookups work.",
            Describe = _ => "Flush the DNS cache", Run = async (a, c) => await diag.Fix("flush_dns", c.Ct),
        });
        reg.Add(new ToolDef
        {
            Name = "clear_temp_files", Category = "Diagnostics", Risk = Risk.Confirm, Description = "Delete files in your temp folder older than 2 days (skips anything in use), and report space freed.",
            Describe = _ => "Delete temp files older than 2 days", Run = async (a, c) => await diag.Fix("clear_temp_files", c.Ct),
        });

        // ============ SCRIPTS ============
        reg.Add(new ToolDef
        {
            Name = "list_approved_scripts", Category = "Scripts",
            Description = "Scripts the user has placed in the approved-scripts folder; only these can be run.",
            Run = (a, c) => Task.FromResult<object>(new { folder = AppPaths.Scripts, scripts = Directory.GetFiles(AppPaths.Scripts).Where(IsScript).Select(Path.GetFileName) }),
        });
        reg.Add(new ToolDef
        {
            Name = "run_approved_script", Category = "Scripts", Risk = Risk.Confirm,
            Description = "Run one script from the user's approved-scripts folder (.ps1, .bat, .cmd, .py, .ahk) and return its output (60 s limit). Cannot run anything outside that folder.",
            Parameters = Obj(("name", Str("Script file name"), true), ("arguments", Str("Optional arguments"), false)),
            Describe = a => $"Run approved script {a.S("name")} {a.S("arguments")}",
            Run = async (a, c) =>
            {
                var file = Path.GetFullPath(Path.Combine(AppPaths.Scripts, Path.GetFileName(a.Req("name"))));
                if (!file.StartsWith(AppPaths.Scripts) || !File.Exists(file) || !IsScript(file)) throw new FileNotFoundException("No such approved script. Use list_approved_scripts.");
                var args = a.S("arguments") ?? "";
                var psi = Path.GetExtension(file).ToLowerInvariant() switch
                {
                    ".ps1" => new ProcessStartInfo("powershell", $"-NoProfile -ExecutionPolicy Bypass -File \"{file}\" {args}"),
                    ".py" => new ProcessStartInfo("python", $"\"{file}\" {args}"),
                    ".ahk" => new ProcessStartInfo(file, args) { UseShellExecute = true },
                    _ => new ProcessStartInfo("cmd.exe", $"/c \"\"{file}\" {args}\""),
                };
                if (psi.UseShellExecute) { Process.Start(psi); return new { started = file }; }
                psi.RedirectStandardOutput = psi.RedirectStandardError = true; psi.UseShellExecute = false; psi.CreateNoWindow = true; psi.WorkingDirectory = AppPaths.Scripts;
                using var p = Process.Start(psi)!;
                var outTask = p.StandardOutput.ReadToEndAsync(); var errTask = p.StandardError.ReadToEndAsync();
                var exited = await Task.Run(() => p.WaitForExit(60_000));
                if (!exited) { try { p.Kill(true); } catch { } }
                var o = await outTask; var e = await errTask;
                return new { script = Path.GetFileName(file), exitCode = exited ? p.ExitCode : (int?)null, timedOut = !exited, output = Clip(o, 3000), errors = Clip(e, 1500) };
            },
        });

        // ============ DISPLAY ============
        reg.Add(new ToolDef
        {
            Name = "show_on_display", Category = "Display",
            Description = "Expand a panel on the mini display while you answer: weather, notification, media, pc, fps, network, game, storage, diagnostics, clock, ai.",
            Parameters = Obj(("panel", Str("Panel", "weather", "notification", "media", "pc", "fps", "network", "game", "storage", "diagnostics", "clock", "ai"), true), ("seconds", Int("Optional extra time after speaking"), false)),
            Run = (a, c) => { Asst().Expand(a.Req("panel"), null, a.I("seconds")); return Task.FromResult<object>(new { shown = a.S("panel") }); },
        });
    }

    private static bool IsExecutable(string p) => new[] { ".exe", ".bat", ".cmd", ".ps1", ".vbs", ".js", ".msi", ".com", ".scr", ".py", ".ahk", ".lnk", ".url", ".jar", ".reg" }.Contains(Path.GetExtension(p).ToLowerInvariant());
    private static bool IsScript(string p) => new[] { ".ps1", ".bat", ".cmd", ".py", ".ahk" }.Contains(Path.GetExtension(p).ToLowerInvariant());
    private static string Clip(string s, int n) => s.Length > n ? s[..n] + "…" : s;
}
