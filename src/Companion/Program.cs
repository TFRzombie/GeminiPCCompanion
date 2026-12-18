using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Companion;
using Companion.Assistant;
using Companion.Core;
using Companion.Diagnostics;
using Companion.Games;
using Companion.Integrations;
using Companion.Monitoring;
using Companion.Voice;
using Microsoft.AspNetCore.Http.Json;

// ------------------------------------------------------------------
//  Gemini PC Companion: Windows background companion + local API.
//  Listens on 127.0.0.1 only unless LAN access is turned on in config.
// ------------------------------------------------------------------
var cfgStore = new ConfigStore();
var port = cfgStore.Current.Server.Port;
var background = args.Contains("--background");

var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, ContentRootPath = AppContext.BaseDirectory, WebRootPath = Path.Combine(AppContext.BaseDirectory, "wwwroot") });
builder.Logging.ClearProviders();
builder.Logging.AddFilter("Microsoft", LogLevel.Warning);
builder.WebHost.ConfigureKestrel(k =>
{
    if (cfgStore.Current.Server.AllowLan) k.Listen(IPAddress.Any, port);
    else k.Listen(IPAddress.Loopback, port);
});
builder.Services.Configure<JsonOptions>(o =>
{
    o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    o.SerializerOptions.DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.Never;
});

var s = builder.Services;
s.AddSingleton(cfgStore);
s.AddSingleton<Hub>();
s.AddSingleton<Pairing>();
s.AddSingleton<ExecutionHistory>();
s.AddSingleton<ProcessSnapshot>(); s.AddHostedService(sp => sp.GetRequiredService<ProcessSnapshot>());
s.AddSingleton<GpuMonitor>(); s.AddHostedService(sp => sp.GetRequiredService<GpuMonitor>());
s.AddSingleton<NetworkProbe>(); s.AddHostedService(sp => sp.GetRequiredService<NetworkProbe>());
s.AddSingleton<GameLibrary>();
s.AddSingleton<GameTracker>();
s.AddSingleton<Telemetry>(); s.AddHostedService(sp => sp.GetRequiredService<Telemetry>());
s.AddSingleton<FpsMonitor>(); s.AddHostedService(sp => sp.GetRequiredService<FpsMonitor>());
s.AddSingleton<SpotifyApi>();
s.AddSingleton<MediaService>(); s.AddHostedService(sp => sp.GetRequiredService<MediaService>());
s.AddSingleton<StartApps>();
s.AddSingleton<NotificationService>(); s.AddHostedService(sp => sp.GetRequiredService<NotificationService>());
s.AddSingleton<WeatherService>(); s.AddHostedService(sp => sp.GetRequiredService<WeatherService>());
s.AddSingleton<GameMode>();
s.AddSingleton<Wallpapers>();
s.AddSingleton<PhoneLink>(); s.AddHostedService(sp => sp.GetRequiredService<PhoneLink>());
s.AddSingleton<Updates>(); s.AddHostedService(sp => sp.GetRequiredService<Updates>());
s.AddSingleton<DiagnosticsService>();
s.AddSingleton<Companion.Diagnostics.Fixes>();
s.AddSingleton<Approvals>();
s.AddSingleton<ToolRegistry>();
s.AddSingleton<GeminiClient>();
s.AddSingleton<AssistantService>();
s.AddSingleton<VoiceService>(); s.AddHostedService(sp => sp.GetRequiredService<VoiceService>());
s.AddHostedService<Alerts>();

var app = builder.Build();
var sp = app.Services;
var pairing = sp.GetRequiredService<Pairing>();
var hub = sp.GetRequiredService<Hub>();

BuiltInTools.Register(sp);
sp.GetRequiredService<AssistantService>().Publish();
_ = Task.Run(() => { sp.GetRequiredService<StartApps>().Refresh(); sp.GetRequiredService<GameLibrary>().Scan(); });

// ---------------- security middleware ----------------
app.Use(async (ctx, next) =>
{
    // DNS-rebinding guard: only answer to our own host names.
    var host = ctx.Request.Host.Host;
    var lan = cfgStore.Current.Server.AllowLan;
    if (host is not ("127.0.0.1" or "localhost") && !(lan && IPAddress.TryParse(host, out var ip) && IsPrivate(ip)))
    { ctx.Response.StatusCode = 421; return; }
    // Cross-site request guard for anything that changes state.
    var origin = ctx.Request.Headers.Origin.FirstOrDefault();
    if (origin != null && !HttpMethods.IsGet(ctx.Request.Method) && Uri.TryCreate(origin, UriKind.Absolute, out var o) && o.Authority != ctx.Request.Host.Value)
    { ctx.Response.StatusCode = 403; return; }
    var path = ctx.Request.Path.Value ?? "";
    if ((path.StartsWith("/api/") && path != "/api/pair" && path != "/api/spotify/callback") || path == "/ws")
    {
        if (!pairing.IsAuthorized(ctx)) { ctx.Response.StatusCode = 401; await ctx.Response.WriteAsJsonAsync(new { error = "not paired" }); return; }
    }
    ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
    ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
    await next();
});

static bool IsPrivate(IPAddress ip)
{
    var b = ip.GetAddressBytes();
    return b.Length == 4 && (b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168));
}

app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(20) });
app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions { OnPrepareResponse = c => c.Context.Response.Headers.CacheControl = "no-cache" });

void SetCookie(HttpContext ctx) => ctx.Response.Cookies.Append(Pairing.Cookie, pairing.Token, new CookieOptions
{ HttpOnly = true, SameSite = SameSiteMode.Strict, Expires = DateTimeOffset.Now.AddYears(1), Path = "/" });

app.MapGet("/", () => Results.Redirect("/app/"));
app.MapGet("/pair", (HttpContext ctx, string? code, string? next) =>
{
    var dest = next is "/display/" or "/app/" ? next : "/app/";
    if (code != null && pairing.Redeem(code)) { SetCookie(ctx); return Results.Redirect(dest); }
    return Results.Redirect(dest + "?pair=failed");
});
app.MapPost("/api/pair", (HttpContext ctx, PairReq r) =>
{
    if (!pairing.Redeem(r.Code)) return Results.Json(new { ok = false, error = "Wrong or expired code" }, statusCode: 403);
    SetCookie(ctx);
    return Results.Ok(new { ok = true });
});
app.Map("/ws", async ctx =>
{
    if (!ctx.WebSockets.IsWebSocketRequest) { ctx.Response.StatusCode = 400; return; }
    using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
    var ra = ctx.Connection.RemoteIpAddress;
    await hub.Run(ws, ra is { IsIPv4MappedToIPv6: true } ? ra.MapToIPv4().ToString() : ra?.ToString() ?? "", ctx.Request.Headers.UserAgent.ToString(), ctx.RequestAborted);
});

Api.Map(app);

// ---------------- websocket commands from dashboards ----------------
hub.Received += (type, data) =>
{
    try
    {
        switch (type)
        {
            case "approve": sp.GetRequiredService<Approvals>().Answer(data.GetProperty("id").GetString()!, data.GetProperty("allow").GetBoolean()); break;
            case "listen": _ = sp.GetRequiredService<VoiceService>().Listen("tap"); break;
            case "stopSpeaking": sp.GetRequiredService<VoiceService>().StopSpeaking(); sp.GetRequiredService<AssistantService>().Cancel(); break;
            case "ask": _ = sp.GetRequiredService<AssistantService>().Ask(data.GetProperty("text").GetString(), null, "text"); break;
        }
    }
    catch (Exception ex) { Log.Warn($"WS command {type} failed: {ex.Message}"); }
};

// Notifications → slide-in on the display
sp.GetRequiredService<NotificationService>().Arrived += n => hub.Publish("notify", n);
sp.GetRequiredService<GameTracker>().Started += g => hub.Publish("expand", new { panel = "game", hold = "time", seconds = 6, reason = "started" });

app.Lifetime.ApplicationStarted.Register(() =>
{
    var url = $"http://127.0.0.1:{port}";
    Log.Info($"{cfgStore.Current.ProjectName} running at {url}  (pairing code {pairing.CurrentCode}, valid 15 min)");
    Tray.Start(cfgStore, pairing, port, () => app.StopAsync().GetAwaiter().GetResult());
    if (!background && cfgStore.Current.Startup.OpenDisplayOnStart)
        Launcher.OpenPaired(port, pairing, "/app/");
});

app.Run();
Tray.Hide();

public record PairReq(string Code);

