using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Companion.Assistant;
using Companion.Core;
using Companion.Diagnostics;
using Companion.Games;
using Companion.Integrations;
using Companion.Monitoring;
using Companion.Voice;
using Microsoft.Win32;

namespace Companion;

/// <summary>Local REST API used by the mini display and the main app. All routes require pairing.</summary>
public static class Api
{
    private static readonly string[] AllowedSecrets = { "geminiKey" };

    public static void Map(WebApplication app)
    {
        var sp = app.Services;
        T Get<T>() where T : notnull => sp.GetRequiredService<T>();
        var cfg = Get<ConfigStore>();

        app.MapGet("/api/state", () => new
        {
            project = cfg.Current.ProjectName,
            telemetry = Get<Telemetry>().Latest,
            game = Get<GameTracker>().State(),
            fps = Get<FpsMonitor>().Stats(),
            media = Get<MediaService>().Latest,
            notifications = Get<NotificationService>().Recent(30),
            weather = Get<WeatherService>().Current,
            voice = Get<VoiceService>().Status(),
            approvals = Get<Approvals>().Open,
            diagnostics = Get<DiagnosticsService>().Last is { } r ? DiagnosticsService.Summary(r) : null,
            integrations = Integrations(sp),
            config = PublicConfig(cfg),
        });

        app.MapGet("/api/integrations", () => Integrations(sp));

        // ---- config ----
        app.MapGet("/api/config", () => PublicConfig(cfg));
        app.MapPut("/api/config", (JsonObject body) =>
        {
            var oldPort = cfg.Current.Server.Port; var oldLan = cfg.Current.Server.AllowLan;
            cfg.Replace(body);
            Get<Hub>().Publish("config", PublicConfig(cfg));
            return new { ok = true, restartNeeded = oldPort != cfg.Current.Server.Port || oldLan != cfg.Current.Server.AllowLan };
        });
        app.MapPut("/api/config/display", (JsonObject body) =>
        {
            cfg.Update(c => c.Display = body);
            Get<Hub>().Publish("config", PublicConfig(cfg));
            return new { ok = true };
        });
        app.MapPut("/api/secrets", (SecretReq r) =>
        {
            if (!AllowedSecrets.Contains(r.Key)) return Results.BadRequest(new { error = "Unknown secret" });
            cfg.SetSecret(r.Key, r.Value);
            Get<AssistantService>().Publish();
            return Results.Ok(new { ok = true, set = !string.IsNullOrWhiteSpace(r.Value) });
        });
        app.MapPost("/api/startup", (StartupReq r) =>
        {
            using var k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
            if (r.Enabled) k.SetValue("GeminiPCCompanion", $"\"{Environment.ProcessPath}\" --background");
            else k.DeleteValue("GeminiPCCompanion", false);
            cfg.Update(c => c.Startup.RunAtLogin = r.Enabled);
            return new { ok = true, enabled = r.Enabled };
        });
        app.MapPost("/api/security/rotate", (Pairing p) => { p.Rotate(); return new { ok = true, note = "All paired browsers must pair again." }; });
        app.MapGet("/api/security/code", (Pairing p) => new { code = p.CurrentCode });

        // ---- assistant ----
        app.MapPost("/api/assistant/ask", async (AskReq r) => new { reply = await Get<AssistantService>().Ask(r.Text, null, r.Source ?? "text") });
        app.MapPost("/api/assistant/listen", () => { _ = Get<VoiceService>().Listen("tap"); return new { ok = true }; });
        app.MapPost("/api/assistant/cancel", () => { Get<AssistantService>().Cancel(); Get<VoiceService>().StopSpeaking(); return new { ok = true }; });
        app.MapPost("/api/assistant/reset", () => { Get<AssistantService>().ResetConversation(); return new { ok = true }; });
        app.MapGet("/api/assistant/chat", () => Get<AssistantService>().Chat);
        app.MapGet("/api/gemini/models", async () => { try { return Results.Ok(await Get<GeminiClient>().ListModels()); } catch (Exception ex) { return Results.BadRequest(new { error = ex.Message }); } });
        app.MapPost("/api/gemini/test", async () =>
        {
            try
            {
                var g = Get<GeminiClient>();
                var model = await g.ResolveModel();
                var r = await g.Generate(new JsonObject { ["contents"] = new JsonArray(new JsonObject { ["role"] = "user", ["parts"] = new JsonArray(new JsonObject { ["text"] = "Reply with exactly: OK" }) }) }, CancellationToken.None);
                return Results.Ok(new { ok = true, model, reply = r["candidates"]?[0]?["content"]?["parts"]?[0]?["text"]?.GetValue<string>() });
            }
            catch (Exception ex) { return Results.BadRequest(new { ok = false, error = ex.Message }); }
        });
        app.MapPost("/api/approvals/{id}", (string id, ApproveReq r) => Get<Approvals>().Answer(id, r.Allow) ? Results.Ok() : Results.NotFound());

        // ---- tools ----
        app.MapGet("/api/tools", () =>
        {
            var reg = Get<ToolRegistry>();
            return reg.All.Select(t => new { t.Name, t.Category, t.Description, risk = t.Risk.ToString(), permission = reg.Permission(t), parameters = t.Parameters });
        });
        app.MapPost("/api/tools/{name}", async (string name, HttpRequest req) =>
        {
            var body = req.ContentLength > 0 ? await JsonDocument.ParseAsync(req.Body) : JsonDocument.Parse("{}");
            var r = await Get<ToolRegistry>().Execute(name, body.RootElement, new ToolContext { Source = "ui", Ct = req.HttpContext.RequestAborted });
            if (r.Ok && Get<ToolRegistry>().Get(name)?.Panel is { } panel && req.Query["expand"] == "1") Get<AssistantService>().Expand(panel);
            return r.Ok ? Results.Ok(new { ok = true, result = r.Result }) : Results.Json(new { ok = false, error = r.Error, status = r.Status }, statusCode: r.Status == "denied" ? 403 : 400);
        });
        app.MapPut("/api/tools/{name}/permission", (string name, PermReq r) =>
        {
            if (r.Permission is not ("allow" or "confirm" or "deny" or "default")) return Results.BadRequest();
            cfg.Update(c => { if (r.Permission == "default") c.ToolPermissions.Remove(name); else c.ToolPermissions[name] = r.Permission; });
            return Results.Ok();
        });
        app.MapGet("/api/history", (int? n) => Get<ExecutionHistory>().Recent(n ?? 100));
        app.MapGet("/api/logs", (int? n) => Log.Recent(n ?? 200));
        app.MapGet("/api/missing", () => { var r = Get<ToolRegistry>(); lock (r.MissingCapabilities) return r.MissingCapabilities.ToList(); });

        // ---- monitoring ----
        app.MapGet("/api/telemetry/history", (int? n) => Get<Telemetry>().History.Last(Math.Clamp(n ?? 120, 1, 600)).Select(t => new
        { t.Time, cpu = t.CpuPercent, gpu = t.Gpu?.UsagePercent, gpuTemp = t.Gpu?.TempC, ram = t.RamPercent, vram = t.Gpu?.VramPercent, down = t.Net.DownMbps, up = t.Net.UpMbps, ping = t.Net.PingMs }));

        // ---- games ----
        app.MapGet("/api/games", () => Get<GameLibrary>().All);
        app.MapPost("/api/games/rescan", () => Get<GameLibrary>().Scan().Count);
        app.MapGet("/api/games/sessions", () => Get<GameTracker>().History.AsEnumerable().Reverse().Take(200));
        app.MapPost("/api/games/launch", async (LaunchReq r, HttpContext ctx) =>
        {
            var g = Get<GameLibrary>().All.FirstOrDefault(x => x.Id == r.Id);
            if (g == null) return Results.NotFound(new { error = "Unknown game" });
            var res = await Get<ToolRegistry>().Execute("launch_game", JsonDocument.Parse(JsonSerializer.Serialize(new { name = g.Name })).RootElement, new ToolContext { Source = "ui", Ct = ctx.RequestAborted });
            return Results.Ok(res);
        });

        // ---- media ----
        app.MapPost("/api/media/{action}", async (string action) =>
        {
            try { return Results.Ok(new { ok = true, result = await Get<MediaService>().Control(action) }); }
            catch (Exception ex) { return Results.BadRequest(new { ok = false, error = ex.Message }); }
        });
        app.MapGet("/api/volume", () => { try { return Results.Ok(Get<MediaService>().VolumeState()); } catch (Exception ex) { return Results.BadRequest(new { error = ex.Message }); } });
        app.MapPost("/api/volume", (VolumeReq r) =>
        {
            try { return Results.Ok(new { ok = true, result = r.App == null ? Get<MediaService>().SetSystemVolume(r.Percent, r.Mute) : Get<MediaService>().SetAppVolume(r.App, r.Percent ?? 50) }); }
            catch (Exception ex) { return Results.BadRequest(new { ok = false, error = ex.Message }); }
        });

        app.MapGet("/api/mic", () => { try { return Results.Ok(Get<MediaService>().MicState()); } catch (Exception ex) { return Results.BadRequest(new { error = "No microphone found: " + ex.Message }); } });
        app.MapPost("/api/mic", (MicReq r) => { try { var st = Get<MediaService>().SetMicMute(r.Mute); Get<Hub>().Publish("mic", st); return Results.Ok(st); } catch (Exception ex) { return Results.BadRequest(new { error = "No microphone found: " + ex.Message }); } });
        app.MapPost("/api/quiet", (MicReq r) => { cfg.Update(c => c.Notifications.Quiet = r.Mute ?? !c.Notifications.Quiet); Get<Hub>().Publish("config", PublicConfig(cfg)); return Results.Ok(new { quiet = cfg.Current.Notifications.Quiet }); });
        app.MapGet("/api/gamemode", () => Get<GameMode>().State());
        app.MapPut("/api/gamemode/apps", (GameAppsReq r) => { static List<string> Clean(List<string>? l) => (l ?? new()).Where(a => System.Text.RegularExpressions.Regex.IsMatch(a, @"^[\w .()-]{1,80}$")).Distinct(StringComparer.OrdinalIgnoreCase).ToList(); cfg.Update(c => { c.GameMode.CloseApps = Clean(r.Apps); if (r.KeepOpen != null) c.GameMode.KeepOpen = Clean(r.KeepOpen); if (r.Auto is { } au) c.GameMode.Auto = au; }); return Results.Ok(Get<GameMode>().State()); });
        app.MapPost("/api/gamemode", (GameModeReq r) => { var st = Get<GameMode>().Set(r.Mute ?? !Get<GameMode>().On, r.Apps); Get<Hub>().Publish("config", PublicConfig(cfg)); return Results.Ok(st); });
        app.MapGet("/api/apps/windows", () => System.Diagnostics.Process.GetProcesses().Where(p => { try { return p.MainWindowHandle != IntPtr.Zero && p.SessionId != 0; } catch { return false; } })
            .GroupBy(p => p.ProcessName, StringComparer.OrdinalIgnoreCase).Select(g => new { name = g.Key, title = g.First().MainWindowTitle, memoryMb = g.Sum(p => { try { return p.WorkingSet64; } catch { return 0L; } }) / 1048576, startedAt = g.Select(p => { try { return (DateTime?)p.StartTime; } catch { return null; } }).Where(x => x != null).Min() })
            .Where(x => x.name is not ("explorer" or "GeminiPCCompanion" or "TextInputHost" or "ApplicationFrameHost")).OrderByDescending(x => x.memoryMb));

        // ---- deck background: Wallpaper Engine ----
        app.MapGet("/api/wallpapers", () => { var w = Get<Wallpapers>(); var cur = w.Current(); return new { current = cur, items = w.All().Select(i => new { i.Id, i.Title, i.Type, i.Plays, current = cur.Contains(i.Id) }) }; });
        app.MapGet("/api/wallpapers/{id}/preview", (string id) => Get<Wallpapers>().Get(id) is { } i ? Results.File(Path.Combine(i.Folder, i.Preview), MimeFor(i.Preview)) : Results.NotFound());
        app.MapGet("/api/wallpapers/{id}/file", (string id) => Get<Wallpapers>().Get(id) is { Plays: true } i ? Results.File(Path.Combine(i.Folder, i.File!), MimeFor(i.File!), enableRangeProcessing: true) : Results.NotFound());

        // ---- spotify ----
        app.MapGet("/api/spotify/login", () => { try { return Results.Redirect(Get<SpotifyApi>().AuthorizeUrl()); } catch (Exception ex) { return Results.BadRequest(ex.Message); } });
        app.MapGet("/api/spotify/callback", async (string? code, string? state, string? error) =>
        {
            if (error != null || code == null) return Results.Redirect("/app/?spotify=" + Uri.EscapeDataString(error ?? "cancelled") + "#keys");
            try { await Get<SpotifyApi>().Callback(code, state ?? ""); return Results.Redirect("/app/?spotify=connected#keys"); }
            catch (Exception ex) { return Results.Redirect("/app/?spotify=" + Uri.EscapeDataString(ex.Message) + "#keys"); }
        });
        app.MapPost("/api/spotify/disconnect", () => { Get<SpotifyApi>().Disconnect(); return new { ok = true }; });
        app.MapGet("/api/spotify/playlists", async () =>
        {
            try { return Results.Ok((await Get<SpotifyApi>().Playlists()).Select(p => new { p.name, p.uri, p.tracks })); }
            catch (Exception ex) { return Results.BadRequest(new { error = ex.Message }); }
        });

        // ---- notifications ----
        app.MapGet("/api/notifications", () => Get<NotificationService>().Recent(100));
        app.MapPost("/api/notifications/read", (long? id) => { Get<NotificationService>().MarkRead(id); return new { ok = true }; });
        app.MapPost("/api/notifications/clear", () => { Get<NotificationService>().Clear(); return new { ok = true }; });
        app.MapGet("/api/notifications/{id:long}/image/{n:int}", (long id, int n) =>
        {
            var (path, url) = Get<NotificationService>().ImageSource(id, n);
            if (url != null) return Results.Redirect(url);
            if (path == null || !File.Exists(path)) return Results.NotFound();
            var ext = Path.GetExtension(path).ToLowerInvariant();
            var mime = ext switch { ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".gif" => "image/gif", ".webp" => "image/webp", ".bmp" => "image/bmp", ".ico" => "image/x-icon", _ => null };
            return mime == null ? Results.NotFound() : Results.File(path, mime);
        });

        // ---- weather ----
        app.MapPost("/api/weather/refresh", async () => { try { return Results.Ok(await Get<WeatherService>().Refresh()); } catch (Exception ex) { return Results.BadRequest(new { error = ex.Message }); } });

        // ---- diagnostics ----
        app.MapPost("/api/diagnostics/run", (DiagReq r) =>
        {
            var d = Get<DiagnosticsService>();
            if (d.Running) return Results.Conflict(new { error = "Already running" });
            _ = Task.Run(async () => { try { await d.Run(r.Scope ?? "full", r.SpeedTest); } catch (Exception ex) { Log.Error("Diagnostics", ex); } });
            return Results.Accepted();
        });
        app.MapGet("/api/diagnostics/last", () => Get<DiagnosticsService>().Last);
        app.MapGet("/api/diagnostics/reports", () => Directory.GetFiles(AppPaths.Reports, "diag-*.json").OrderByDescending(f => f).Take(30).Select(Path.GetFileNameWithoutExtension));
        app.MapGet("/api/diagnostics/reports/{id}", (string id) =>
        {
            var f = Path.Combine(AppPaths.Reports, Path.GetFileName(id) + ".json");
            return File.Exists(f) ? Results.Text(File.ReadAllText(f), "application/json") : Results.NotFound();
        });
        app.MapGet("/api/diagnostics/fixes", () => Fixes.Catalog.Values);
        app.MapPost("/api/diagnostics/autofix/{id}", async (string id, FixReq r, HttpContext ctx) =>
        {
            if (!Fixes.Catalog.TryGetValue(id, out var f)) return Results.NotFound(new { error = "Unknown fix" });
            if (f.Kind == "confirm" && !r.Confirmed) return Results.Json(new { needsConfirm = true, f.Label, f.Explain }, statusCode: 409);
            try { return Results.Ok(await Get<Fixes>().Run(id, ctx.RequestAborted)); }
            catch (Exception ex) { return Results.BadRequest(new { ok = false, error = ex.Message }); }
        });
        app.MapPost("/api/diagnostics/autofix-all", async Task<IResult> (HttpContext ctx) => Results.Ok(await Get<Fixes>().RunAll(ctx.RequestAborted)));
        app.MapPost("/api/diagnostics/cancel-restart", async () => Results.Ok(new { result = await Fixes.CancelRestart() }));

        // ---- decks (mini displays: the PC's display window and any paired phone) ----
        app.MapGet("/api/decks", () => Get<Hub>().Decks());
        app.MapPost("/api/decks/{id}/command", (string id, DeckCmd r) =>
        {
            var allowed = new[] { "layout", "clock", "expand", "notifyTest", "reload", "dim", "identify", "theme", "rename", "sharedLayout", "awake" };
            if (!allowed.Contains(r.Action)) return Results.BadRequest(new { error = "Unknown deck action" });
            var n = Get<Hub>().SendToDecks(id, "deck", new { action = r.Action, value = r.Value });
            return n == 0 ? Results.NotFound(new { error = "That deck is not connected" }) : Results.Ok(new { ok = true, sent = n });
        });
        app.MapPost("/api/restart", () =>
        {
            // Relaunch after this process has released the port, then stop. Used after network settings change.
            var exe = Environment.ProcessPath!;
            Process.Start(new ProcessStartInfo("cmd.exe", $"/c ping -n 4 127.0.0.1 >nul & start \"\" \"{exe}\" --background") { CreateNoWindow = true, UseShellExecute = false });
            Log.Info("Restart requested from the app");
            _ = Task.Run(async () => { await Task.Delay(500); app.Lifetime.StopApplication(); });
            return new { ok = true };
        });
        app.MapGet("/api/network/lan", (Pairing p) => new
        {
            allowLan = cfg.Current.Server.AllowLan, port = cfg.Current.Server.Port, code = p.CurrentCode,
            addresses = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up && n.NetworkInterfaceType != System.Net.NetworkInformation.NetworkInterfaceType.Loopback)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses.Where(a => a.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !a.Address.ToString().StartsWith("169.254."))
                .Select(a => new { adapter = n.Name, type = n.NetworkInterfaceType.ToString(), ip = a.Address.ToString(), gateway = n.GetIPProperties().GatewayAddresses.Any(g => g.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork) }))
                .OrderByDescending(a => a.gateway).ToList(),
        });

        // ---- phone over USB: status + mobile data for the PC ----
        app.MapGet("/api/phone", async () => await Get<PhoneLink>().Refresh());
        app.MapPost("/api/phone/setup", async (PhoneSetupReq r) =>
        {
            var steps = await Get<PhoneLink>().SetupPhone(r.InstallApp);
            return Results.Ok(new { ok = steps.All(x => x.Ok || x.Name == "Deck app installed"), steps, apk = PhoneLink.ApkPath() != null });
        });
        app.MapPost("/api/phone/internet", async (PhoneNetReq r) =>
        {
            if (r.Mode is not ("off" or "backup" or "on")) return Results.BadRequest(new { error = "Mode must be off, backup or on" });
            cfg.Update(c => c.Phone.TetherMode = r.Mode);
            var msg = r.Mode == "on" ? await Get<PhoneLink>().SetTether(true, "turned on from the app")
                    : r.Mode == "off" ? await Get<PhoneLink>().SetTether(false, "turned off from the app")
                    : "Backup mode: the phone's internet turns on by itself when the PC's own internet drops, and off again when it's back.";
            var st = await Get<PhoneLink>().Refresh();
            Get<Hub>().Publish("phone", st);
            return Results.Ok(new { ok = true, message = msg, status = st });
        });

        // ---- updates from GitHub releases (Windows app + phone APK) ----
        app.MapGet("/api/updates/check", async (bool? force) => await Get<Updates>().CheckAsync(force == true));
        app.MapPost("/api/updates/desktop", async () => await Get<Updates>().InstallDesktopAsync());
        app.MapPost("/api/updates/phone", async () => await Get<Updates>().InstallPhoneApkAsync());
        app.MapPost("/api/updates/auto", (AutoReq r) => { cfg.Update(c => c.Updates.Auto = r.Enabled); Get<Hub>().Publish("config", PublicConfig(cfg)); return Results.Ok(new { ok = true, auto = cfg.Current.Updates.Auto }); });

        // ---- voice ----
        app.MapGet("/api/voice", () => Get<VoiceService>().Status());
        app.MapPost("/api/voice/test", async () => { await Get<VoiceService>().Speak($"Hi, I'm {cfg.Current.AssistantName}. Voice output is working.", CancellationToken.None); return new { ok = true }; });

        // ---- open folders ----
        app.MapPost("/api/open/{what}", (string what) =>
        {
            var path = what switch { "data" => AppPaths.Root, "scripts" => AppPaths.Scripts, "tools" => AppPaths.Tools, "reports" => AppPaths.Reports, "screenshots" => AppPaths.Screenshots, _ => null };
            if (path == null) return Results.NotFound();
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
            return Results.Ok();
        });
    }

    static string MimeFor(string f) => Path.GetExtension(f).ToLowerInvariant() switch
    { ".gif" => "image/gif", ".jpg" or ".jpeg" => "image/jpeg", ".png" => "image/png", ".webp" => "image/webp", ".mp4" => "video/mp4", ".webm" => "video/webm", _ => "application/octet-stream" };

    public static object PublicConfig(ConfigStore cfg)
    {
        var node = JsonSerializer.SerializeToNode(cfg.Current, ConfigStore.Json)!.AsObject();
        node["secrets"] = new JsonObject { ["geminiKey"] = cfg.HasSecret("geminiKey"), ["spotifyLinked"] = cfg.HasSecret("spotifyRefresh") };
        return node;
    }

    public static object Integrations(IServiceProvider sp)
    {
        var cfg = sp.GetRequiredService<ConfigStore>();
        var gpu = sp.GetRequiredService<GpuMonitor>();
        var fps = sp.GetRequiredService<FpsMonitor>();
        var notes = sp.GetRequiredService<NotificationService>();
        var weather = sp.GetRequiredService<WeatherService>();
        var media = sp.GetRequiredService<MediaService>();
        var spot = sp.GetRequiredService<SpotifyApi>();
        var voice = sp.GetRequiredService<VoiceService>();
        var g = sp.GetRequiredService<GeminiClient>();
        var lib = sp.GetRequiredService<GameLibrary>();
        var apk = PhoneLink.ApkPath();
        object I(string id, string name, string status, string detail) => new { id, name, status, detail };
        return new[]
        {
            I("gemini", "Google Gemini", g.HasKey ? (g.LastError == null ? "connected" : "error") : "needs-setup", !g.HasKey ? "Add an API key from Google AI Studio" : g.LastError ?? $"Model: {g.Model ?? "auto (resolved on first request)"}"),
            I("gpu", "NVIDIA GPU (nvidia-smi)", gpu.Latest != null ? "connected" : "error", gpu.Latest?.Name ?? gpu.Unavailable ?? "starting"),
            I("cpu-temp", "CPU temperature", sp.GetRequiredService<Telemetry>().Latest.CpuTempC != null ? "partial" : "unavailable", "Package sensor needs admin; ACPI zone used when exposed"),
            I("presentmon", "PresentMon (FPS)", fps.PresentMonExe != null ? "connected" : "needs-setup", fps.PresentMonExe ?? "Not installed: FPS, 1% lows and frame time are unavailable"),
            I("games", "Game library", "connected", $"{lib.All.Count(x => x.Installed)} installed games (Steam, Epic, Xbox, folders)"),
            I("media", "Windows media sessions", media.Latest.Available ? "connected" : "idle", media.Latest.Available ? $"Now: {media.Latest.App}" : "No media app open"),
            I("spotify", "Spotify Web API", spot.Connected ? "connected" : spot.Configured ? "needs-login" : "needs-setup", spot.Connected ? "Playlists and playlist playback enabled" : "Optional: playlist names and 'play my X playlist'"),
            I("notifications", "Windows notifications", notes.Unavailable == null ? "connected" : "error", notes.Unavailable ?? (cfg.Current.Notifications.ShowContent ? "Showing app, title and message" : "Privacy mode: app names only")),
            I("weather", "Weather (Open-Meteo)", weather.Error == null && weather.FetchedAt != null ? "connected" : weather.Error != null ? "error" : "starting", weather.Error ?? cfg.Current.Weather.Location),
            I("voice", "Voice (wake word + speech)", voice.WakeUnavailable != null ? "error" : cfg.Current.Voice.WakeWordEnabled ? "connected" : "off", voice.WakeUnavailable ?? (cfg.Current.Voice.WakeWordEnabled ? $"Listening for \"{string.Join("\" / \"", cfg.Current.Voice.WakePhrases)}\"" : "Wake word off; Tap to talk works")),
            I("android", "Gemini Deck (Android app)", apk != null ? "ok" : "needs-setup", apk != null ? "Gemini Deck APK is ready; install it from Deck control" : "No Gemini Deck APK found: run android/build-apk.ps1, or open the display in a phone browser over Wi-Fi"),
        };
    }
}

public record SecretReq(string Key, string? Value);
public record StartupReq(bool Enabled);
public record AutoReq(bool Enabled);
public record AskReq(string Text, string? Source);
public record ApproveReq(bool Allow);
public record PermReq(string Permission);
public record LaunchReq(string Id);
public record VolumeReq(int? Percent, bool? Mute, string? App);
public record DiagReq(string? Scope, bool SpeedTest);
public record PhoneNetReq(string Mode);
public record MicReq(bool? Mute);
public record FixReq(bool Confirmed = false);
public record GameAppsReq(List<string> Apps, List<string>? KeepOpen = null, bool? Auto = null);
public record GameModeReq(bool? Mute, List<string>? Apps = null);
public record PhoneSetupReq(bool InstallApp = true);
public record DeckCmd(string Action, JsonElement? Value);
