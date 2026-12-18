using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Companion.Core;

/// <summary>
/// Pushes live events to every connected dashboard over WebSocket.
/// Message shape: {"type":"telemetry","data":{...}}. The last message of each "sticky" type is kept
/// so a dashboard that connects later gets the current state at once.
/// </summary>
public sealed class Hub
{
    private readonly ConcurrentDictionary<Guid, Client> _clients = new();
    private readonly ConcurrentDictionary<string, string> _sticky = new();
    private static readonly HashSet<string> StickyTypes = new() { "telemetry", "game", "media", "weather", "assistant", "notifications", "fps", "network", "config", "voice", "approvals", "integrations" };
    private static readonly JsonSerializerOptions Opts = new(JsonSerializerDefaults.Web);

    private sealed class Client(WebSocket ws)
    {
        public WebSocket Ws { get; } = ws;
        public SemaphoreSlim Send { get; } = new(1, 1);
        public string Ip { get; init; } = "";
        public string UserAgent { get; init; } = "";
        public DateTimeOffset Connected { get; } = DateTimeOffset.Now;
        public string Role { get; set; } = "unknown";      // display | app
        public JsonElement? State { get; set; }            // what a display last reported about itself
        public DateTimeOffset LastSeen { get; set; } = DateTimeOffset.Now;
    }

    /// <summary>Connected mini displays ("decks"): the PC's own display window and any paired phone.</summary>
    public object Decks() => _clients.Where(kv => kv.Value.Role == "display").Select(kv => new
    {
        id = kv.Key.ToString("N")[..8], ip = kv.Value.Ip, userAgent = kv.Value.UserAgent, connected = kv.Value.Connected,
        lastSeen = kv.Value.LastSeen, local = kv.Value.Ip is "127.0.0.1" or "::1" && !System.Text.RegularExpressions.Regex.IsMatch(kv.Value.UserAgent ?? "", "Android|iPhone|iPad|Mobile|GeminiDeck"), usb = kv.Value.Ip is "127.0.0.1" or "::1", state = kv.Value.State,
    }).OrderBy(d => d.connected).ToList();

    /// <summary>Sends a message to one deck (by its short id) or to every deck ("all"). Returns how many got it.</summary>
    public int SendToDecks(string deckId, string type, object data)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { type, data }, Opts));
        var n = 0;
        foreach (var (id, c) in _clients)
            if (c.Role == "display" && (deckId == "all" || id.ToString("N")[..8] == deckId)) { _ = SendAsync(id, c, bytes); n++; }
        return n;
    }
    private void DecksChanged() => Publish("decks", Decks());
    public event Action<string, JsonElement>? Received;

    public void Publish(string type, object data)
    {
        var json = JsonSerializer.Serialize(new { type, data }, Opts);
        if (StickyTypes.Contains(type)) _sticky[type] = json;
        var bytes = Encoding.UTF8.GetBytes(json);
        foreach (var (id, c) in _clients) _ = SendAsync(id, c, bytes);
    }

    private async Task SendAsync(Guid id, Client c, byte[] bytes)
    {
        if (!await c.Send.WaitAsync(2000)) return; // slow client: drop this frame rather than queue forever
        try
        {
            if (c.Ws.State == WebSocketState.Open)
                await c.Ws.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None);
        }
        catch { _clients.TryRemove(id, out _); }
        finally { c.Send.Release(); }
    }

    public async Task Run(WebSocket ws, string ip, string userAgent, CancellationToken ct)
    {
        var id = Guid.NewGuid();
        var c = new Client(ws) { Ip = ip, UserAgent = userAgent };
        _clients[id] = c;
        foreach (var s in _sticky.Values) await SendAsync(id, c, Encoding.UTF8.GetBytes(s));
        var buf = new byte[64 * 1024];
        try
        {
            while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                using var ms = new MemoryStream();
                WebSocketReceiveResult r;
                do
                {
                    r = await ws.ReceiveAsync(buf, ct);
                    if (r.MessageType == WebSocketMessageType.Close) return;
                    ms.Write(buf, 0, r.Count);
                    if (ms.Length > 4_000_000) return;
                } while (!r.EndOfMessage);
                try
                {
                    using var doc = JsonDocument.Parse(ms.ToArray());
                    var type = doc.RootElement.GetProperty("type").GetString() ?? "";
                    var data = doc.RootElement.TryGetProperty("data", out var d) ? d.Clone() : default;
                    c.LastSeen = DateTimeOffset.Now;
                    if (type == "hello") { c.Role = data.TryGetProperty("role", out var role) ? role.GetString() ?? "unknown" : "unknown"; if (c.Role == "display") { c.State = data; DecksChanged(); } continue; }
                    if (type == "deckState" && c.Role == "display") { c.State = data; DecksChanged(); continue; }
                    Received?.Invoke(type, data);
                }
                catch (Exception ex) { Log.Warn("Bad WebSocket message: " + ex.Message); }
            }
        }
        catch (OperationCanceledException) { }
        catch (WebSocketException) { }
        finally { if (_clients.TryRemove(id, out var gone) && gone.Role == "display") DecksChanged(); }
    }
}

/// <summary>
/// Local pairing. The API token is random, stored encrypted, and handed to a browser only after it
/// presents a one-time pairing code (shown in the console and written to launch.code for the launcher).
/// </summary>
public sealed class Pairing
{
    private readonly ConfigStore _cfg;
    private readonly object _lock = new();
    private string _code = "";
    private DateTimeOffset _codeExpires;
    public const string Cookie = "gpc_token";

    public Pairing(ConfigStore cfg)
    {
        _cfg = cfg;
        if (!cfg.HasSecret("apiToken")) cfg.SetSecret("apiToken", Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));
        NewCode();
    }

    public string Token => _cfg.GetSecret("apiToken")!;
    public string CurrentCode { get { lock (_lock) { if (DateTimeOffset.Now > _codeExpires) NewCode(); return _code; } } }

    public string NewCode()
    {
        lock (_lock)
        {
            _code = RandomNumberGenerator.GetInt32(100000, 999999).ToString();
            _codeExpires = DateTimeOffset.Now.AddMinutes(15);
            File.WriteAllText(AppPaths.LaunchCodeFile, _code);
            return _code;
        }
    }

    public bool Redeem(string code)
    {
        lock (_lock)
        {
            if (DateTimeOffset.Now > _codeExpires || !CryptographicOperations.FixedTimeEquals(
                    Encoding.UTF8.GetBytes(code ?? ""), Encoding.UTF8.GetBytes(_code))) return false;
            NewCode(); // one-time
            return true;
        }
    }

    public bool IsAuthorized(HttpContext ctx)
    {
        var t = ctx.Request.Cookies[Cookie] ?? ctx.Request.Headers["X-GPC-Token"].FirstOrDefault();
        return t != null && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(t), Encoding.UTF8.GetBytes(Token));
    }

    /// <summary>Invalidate every paired browser.</summary>
    public void Rotate() => _cfg.SetSecret("apiToken", Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));
}
