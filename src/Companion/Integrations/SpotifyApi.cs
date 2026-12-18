using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Companion.Core;

namespace Companion.Integrations;

/// <summary>
/// Optional Spotify Web API link (official OAuth with PKCE, no client secret stored).
/// Adds what Windows media sessions can't: the current playlist name, your playlists, and
/// "play playlist X". Needs a Spotify developer app Client ID; Spotify only allows playback
/// control through the Web API for Premium accounts.
/// </summary>
public sealed class SpotifyApi
{
    private readonly ConfigStore _cfg;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private string? _verifier, _state;
    private string? _accessToken;
    private DateTimeOffset _expires;
    private string? _playlistUri;
    public string? CurrentPlaylistName { get; private set; }
    public const string Scopes = "user-read-playback-state user-modify-playback-state user-read-currently-playing playlist-read-private playlist-read-collaborative";

    public SpotifyApi(ConfigStore cfg) { _cfg = cfg; _ = PollLoop(); }

    public bool Configured => !string.IsNullOrWhiteSpace(_cfg.Current.Spotify.ClientId);
    public bool Connected => _cfg.HasSecret("spotifyRefresh");
    public string RedirectUri => $"http://127.0.0.1:{_cfg.Current.Server.Port}/api/spotify/callback";

    public string AuthorizeUrl()
    {
        if (!Configured) throw new InvalidOperationException("Add your Spotify Client ID in Settings first.");
        _verifier = B64(RandomNumberGenerator.GetBytes(48));
        _state = B64(RandomNumberGenerator.GetBytes(16));
        var challenge = B64(SHA256.HashData(Encoding.ASCII.GetBytes(_verifier)));
        return "https://accounts.spotify.com/authorize?response_type=code" +
               $"&client_id={Uri.EscapeDataString(_cfg.Current.Spotify.ClientId)}&scope={Uri.EscapeDataString(Scopes)}" +
               $"&redirect_uri={Uri.EscapeDataString(RedirectUri)}&code_challenge_method=S256&code_challenge={challenge}&state={_state}";
    }

    public async Task Callback(string code, string state)
    {
        if (_state == null || state != _state) throw new InvalidOperationException("Spotify sign-in state did not match. Start again from Settings.");
        var body = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = RedirectUri,
            ["client_id"] = _cfg.Current.Spotify.ClientId, ["code_verifier"] = _verifier!,
        });
        await TokenRequest(body);
        _state = null;
    }

    private async Task TokenRequest(HttpContent body)
    {
        var r = await _http.PostAsync("https://accounts.spotify.com/api/token", body);
        var json = JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement;
        if (!r.IsSuccessStatusCode) throw new InvalidOperationException("Spotify token error: " + json.GetRawText());
        _accessToken = json.GetProperty("access_token").GetString();
        _expires = DateTimeOffset.Now.AddSeconds(json.GetProperty("expires_in").GetInt32() - 60);
        if (json.TryGetProperty("refresh_token", out var rt)) _cfg.SetSecret("spotifyRefresh", rt.GetString());
    }

    private async Task<string> Token()
    {
        if (_accessToken != null && DateTimeOffset.Now < _expires) return _accessToken;
        var refresh = _cfg.GetSecret("spotifyRefresh") ?? throw new InvalidOperationException("Spotify account is not connected. Connect it in Settings → Integrations.");
        await TokenRequest(new FormUrlEncodedContent(new Dictionary<string, string>
        { ["grant_type"] = "refresh_token", ["refresh_token"] = refresh, ["client_id"] = _cfg.Current.Spotify.ClientId }));
        return _accessToken!;
    }

    private async Task<JsonElement?> Call(HttpMethod m, string path, object? body = null)
    {
        var req = new HttpRequestMessage(m, "https://api.spotify.com/v1/" + path);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await Token());
        if (body != null) req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        var r = await _http.SendAsync(req);
        var text = await r.Content.ReadAsStringAsync();
        if (r.StatusCode == System.Net.HttpStatusCode.Forbidden && text.Contains("PREMIUM", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Spotify only allows remote playback control for Premium accounts.");
        if (r.StatusCode == System.Net.HttpStatusCode.NotFound && path.StartsWith("me/player"))
            throw new InvalidOperationException("No active Spotify device. Open Spotify on this PC or your phone first.");
        if (!r.IsSuccessStatusCode) throw new InvalidOperationException($"Spotify API {(int)r.StatusCode}: {text}");
        return string.IsNullOrWhiteSpace(text) ? null : JsonDocument.Parse(text).RootElement;
    }

    public async Task<List<(string name, string uri, int tracks)>> Playlists()
    {
        var list = new List<(string, string, int)>();
        string? next = "me/playlists?limit=50";
        while (next != null && list.Count < 300)
        {
            var j = (await Call(HttpMethod.Get, next))!.Value;
            foreach (var p in j.GetProperty("items").EnumerateArray())
            {
                if (p.ValueKind != JsonValueKind.Object) continue;
                int tracks = 0;
                if (p.TryGetProperty("tracks", out var t) && t.ValueKind == JsonValueKind.Object && t.TryGetProperty("total", out var tt)) tracks = tt.GetInt32();
                else if (p.TryGetProperty("items", out var it) && it.ValueKind == JsonValueKind.Object && it.TryGetProperty("total", out var it2)) tracks = it2.GetInt32();
                list.Add((p.GetProperty("name").GetString() ?? "", p.GetProperty("uri").GetString() ?? "", tracks));
            }
            next = j.TryGetProperty("next", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString()!.Replace("https://api.spotify.com/v1/", "") : null;
        }
        return list;
    }

    public async Task<string> PlayPlaylist(string query)
    {
        var lists = await Playlists();
        var q = query.ToLowerInvariant();
        var best = lists.FirstOrDefault(p => p.name.Equals(query, StringComparison.OrdinalIgnoreCase));
        if (best.uri == null) best = lists.FirstOrDefault(p => p.name.ToLowerInvariant().Contains(q));
        if (best.uri == null) best = lists.FirstOrDefault(p => q.Split(' ').All(w => p.name.ToLowerInvariant().Contains(w)));
        if (best.uri == null)
            throw new InvalidOperationException($"No playlist matching '{query}'. Your playlists: {string.Join(", ", lists.Take(20).Select(p => p.name))}");
        await Call(HttpMethod.Put, "me/player/play", new { context_uri = best.uri });
        return $"Playing playlist '{best.name}' ({best.tracks} tracks)";
    }

    public async Task<string> Search(string query, string type = "track")
    {
        var j = (await Call(HttpMethod.Get, $"search?type={type}&limit=1&q={Uri.EscapeDataString(query)}"))!.Value;
        var item = j.GetProperty(type + "s").GetProperty("items").EnumerateArray().FirstOrDefault();
        if (item.ValueKind != JsonValueKind.Object) throw new InvalidOperationException($"Spotify found no {type} for '{query}'.");
        var uri = item.GetProperty("uri").GetString()!;
        if (type == "track") await Call(HttpMethod.Put, "me/player/play", new { uris = new[] { uri } });
        else await Call(HttpMethod.Put, "me/player/play", new { context_uri = uri });
        return $"Playing {type} '{item.GetProperty("name").GetString()}'";
    }

    /// <summary>Every 20 s, look up which playlist is playing (only when connected).</summary>
    private async Task PollLoop()
    {
        while (true)
        {
            await Task.Delay(20_000);
            if (!Configured || !Connected) { CurrentPlaylistName = null; continue; }
            try
            {
                var j = await Call(HttpMethod.Get, "me/player");
                var ctx = j?.TryGetProperty("context", out var c) == true && c.ValueKind == JsonValueKind.Object ? c.GetProperty("uri").GetString() : null;
                if (ctx == null || !ctx.StartsWith("spotify:playlist:")) { CurrentPlaylistName = null; _playlistUri = null; continue; }
                if (ctx == _playlistUri) continue;
                _playlistUri = ctx;
                var p = await Call(HttpMethod.Get, "playlists/" + ctx.Split(':')[2] + "?fields=name");
                CurrentPlaylistName = p?.GetProperty("name").GetString();
            }
            catch (Exception ex) { Log.Warn("Spotify poll: " + ex.Message); }
        }
    }

    public void Disconnect() { _cfg.SetSecret("spotifyRefresh", null); _accessToken = null; CurrentPlaylistName = null; }
    private static string B64(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
