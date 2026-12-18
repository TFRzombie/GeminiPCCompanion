using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Companion.Core;

namespace Companion.Assistant;

/// <summary>
/// Google Gemini REST client (generativelanguage.googleapis.com, v1beta) with function calling.
/// The key is sent in the x-goog-api-key header, never in a URL.
/// </summary>
public sealed class GeminiClient
{
    private readonly ConfigStore _cfg;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(90), BaseAddress = new Uri("https://generativelanguage.googleapis.com/v1beta/") };
    private string? _resolvedModel;
    public string? LastError { get; private set; }

    public GeminiClient(ConfigStore cfg) { _cfg = cfg; _cfg.Changed += _ => _resolvedModel = null; }

    public bool HasKey => _cfg.HasSecret("geminiKey");
    public string? Model => _resolvedModel;

    private HttpRequestMessage Req(HttpMethod m, string path, JsonNode? body = null)
    {
        var key = _cfg.GetSecret("geminiKey") ?? throw new InvalidOperationException("No Gemini API key yet. Add it in the main app under Settings → AI.");
        var r = new HttpRequestMessage(m, path);
        r.Headers.Add("x-goog-api-key", key);
        if (body != null) r.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        return r;
    }

    /// <summary>Models this key can call with generateContent.</summary>
    public async Task<List<string>> ListModels(CancellationToken ct = default)
    {
        var names = new List<string>();
        string? page = null;
        do
        {
            var resp = await _http.SendAsync(Req(HttpMethod.Get, "models?pageSize=200" + (page != null ? "&pageToken=" + page : "")), ct);
            var text = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode) throw new InvalidOperationException(ErrorText(text, (int)resp.StatusCode));
            var j = JsonNode.Parse(text)!;
            foreach (var m in j["models"]?.AsArray() ?? new JsonArray())
                if (m?["supportedGenerationMethods"]?.AsArray().Any(x => x?.GetValue<string>() == "generateContent") == true)
                    names.Add(m["name"]!.GetValue<string>().Replace("models/", ""));
            page = j["nextPageToken"]?.GetValue<string>();
        } while (!string.IsNullOrEmpty(page));
        return names;
    }

    /// <summary>"auto": newest stable Flash model (fast, tool-capable). Falls back to newest Flash preview.</summary>
    public async Task<string> ResolveModel(CancellationToken ct = default)
    {
        var configured = _cfg.Current.Gemini.Model;
        if (!string.IsNullOrWhiteSpace(configured) && configured != "auto") return configured;
        if (_resolvedModel != null) return _resolvedModel;
        var all = await ListModels(ct);
        var flash = all.Where(n => n.StartsWith("gemini-") && n.Contains("flash") && !Regex.IsMatch(n, "lite|image|tts|audio|live|embedding|thinking-exp|8b|learnlm|robotics|computer"))
            .Select(n => (n, v: Version(n), preview: n.Contains("preview") || n.Contains("exp"), latest: n.EndsWith("-latest")))
            .ToList();
        var pick = flash.Where(x => !x.preview && !x.latest).OrderByDescending(x => x.v).Select(x => x.n).FirstOrDefault()
                   ?? flash.OrderByDescending(x => x.v).Select(x => x.n).FirstOrDefault()
                   ?? all.FirstOrDefault(n => n.StartsWith("gemini-"))
                   ?? throw new InvalidOperationException("This API key has no Gemini models available.");
        _resolvedModel = pick;
        Log.Info("Gemini model: " + pick);
        return pick;
    }

    private static double Version(string n) { var m = Regex.Match(n, @"gemini-(\d+(?:\.\d+)?)"); return m.Success ? double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : 0; }

    public async Task<JsonNode> Generate(JsonObject body, CancellationToken ct)
    {
        var model = await ResolveModel(ct);
        for (int attempt = 0; ; attempt++)
        {
            var resp = await _http.SendAsync(Req(HttpMethod.Post, $"models/{model}:generateContent", body), ct);
            var text = await resp.Content.ReadAsStringAsync(ct);
            if (resp.IsSuccessStatusCode) { LastError = null; return JsonNode.Parse(text)!; }
            // 429/500/503: brief backoff and retry twice
            if (attempt < 2 && ((int)resp.StatusCode is 429 or 500 or 503))
            {
                await Task.Delay(800 * (attempt + 1), ct);
                continue;
            }
            LastError = ErrorText(text, (int)resp.StatusCode);
            throw new InvalidOperationException(LastError);
        }
    }

    private static string ErrorText(string body, int status)
    {
        try { var m = JsonNode.Parse(body)?["error"]?["message"]?.GetValue<string>(); if (m != null) return $"Gemini error {status}: {m}"; } catch { }
        return $"Gemini error {status}";
    }
}
