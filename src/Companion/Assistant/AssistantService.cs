using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Companion.Core;
using Companion.Games;
using Companion.Monitoring;

namespace Companion.Assistant;

public sealed record ChatMessage(string Role, string Text, DateTimeOffset Time, string Source, List<object>? Steps = null);

/// <summary>
/// Runs a request through Gemini: builds the system prompt with live PC context, lets Gemini call
/// tools (through the ToolRegistry safety layer) for as many rounds as needed, then speaks the answer
/// and tells the dashboard which panel to expand.
/// </summary>
public sealed class AssistantService
{
    private readonly GeminiClient _gemini;
    private readonly ToolRegistry _tools;
    private readonly ConfigStore _cfg;
    private readonly Hub _hub;
    private readonly Telemetry _tel;
    private readonly GameTracker _games;
    private readonly IServiceProvider _sp;
    private readonly SemaphoreSlim _one = new(1, 1);
    private CancellationTokenSource? _current;
    private readonly List<JsonNode> _contents = new();   // Gemini conversation (kept short)
    private readonly List<ChatMessage> _chat = new();     // what the UI shows
    private readonly object _l = new();
    public string State { get; private set; } = "ready";
    public string LastReply { get; private set; } = "";
    public string LastHeard { get; private set; } = "";
    private List<object> _steps = new();

    public AssistantService(GeminiClient gemini, ToolRegistry tools, ConfigStore cfg, Hub hub, Telemetry tel, GameTracker games, IServiceProvider sp)
    { _gemini = gemini; _tools = tools; _cfg = cfg; _hub = hub; _tel = tel; _games = games; _sp = sp; Publish(); }

    public IReadOnlyList<ChatMessage> Chat { get { lock (_l) return _chat.ToList(); } }

    public void SetState(string s) { State = s; Publish(); }

    public void Publish() => _hub.Publish("assistant", new
    {
        state = State, lastReply = LastReply, lastHeard = LastHeard, steps = _steps, model = _gemini.Model,
        hasKey = _gemini.HasKey, toolCount = _tools.All.Count, name = _cfg.Current.AssistantName, error = _gemini.LastError,
    });

    public void Cancel() { _current?.Cancel(); }

    public void ResetConversation() { lock (_l) { _contents.Clear(); _chat.Clear(); } _hub.Publish("chat", Chat); }

    /// <summary>Ask with text, or with recorded speech (WAV bytes) which Gemini transcribes and answers in one call.</summary>
    public async Task<string> Ask(string? text, byte[]? wav, string source, CancellationToken outer = default)
    {
        _current?.Cancel();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(outer);
        _current = cts;
        await _one.WaitAsync(cts.Token);
        try
        {
            _steps = new();
            SetState("thinking");
            var userParts = new JsonArray();
            if (wav != null)
            {
                userParts.Add(new JsonObject { ["inlineData"] = new JsonObject { ["mimeType"] = "audio/wav", ["data"] = Convert.ToBase64String(wav) } });
                userParts.Add(new JsonObject { ["text"] = "(This is the user's spoken request, recorded from the PC microphone after the wake word. Start your reply with one line exactly in the form `HEARD: <what they said>` and then answer. If the audio is silent or unclear, reply `HEARD: (unclear)` and ask them to repeat.)" });
            }
            else userParts.Add(new JsonObject { ["text"] = text });

            if (wav == null) AddChat("user", text!, source);
            lock (_l) { _contents.Add(new JsonObject { ["role"] = "user", ["parts"] = userParts }); Trim(); }

            string reply = await Loop(cts.Token);

            if (wav != null)
            {
                var m = Regex.Match(reply, @"^\s*HEARD:\s*(.+?)\s*(\r?\n|$)", RegexOptions.IgnoreCase);
                if (m.Success)
                {
                    LastHeard = m.Groups[1].Value.Trim('`', ' ');
                    reply = reply[(m.Index + m.Length)..].Trim();
                }
                AddChat("user", LastHeard.Length > 0 ? LastHeard : "(voice)", "voice");
                // keep only a text record of the audio turn, so old audio is never re-sent
                lock (_l)
                {
                    var idx = _contents.FindLastIndex(c => c["role"]?.GetValue<string>() == "user" && c["parts"]![0]!["inlineData"] != null);
                    if (idx >= 0) _contents[idx] = new JsonObject { ["role"] = "user", ["parts"] = new JsonArray(new JsonObject { ["text"] = "[spoken] " + LastHeard }) };
                }
            }
            reply = Regex.Replace(reply, @"\*\*|__|`", "").Trim();
            if (reply.Length == 0) reply = "Done.";
            LastReply = reply;
            AddChat("assistant", reply, source, _steps);
            await Speak(reply, cts.Token);
            return reply;
        }
        catch (OperationCanceledException) { return "(cancelled)"; }
        catch (Exception ex)
        {
            var msg = ex.Message;
            LastReply = msg;
            AddChat("assistant", "⚠ " + msg, source, _steps);
            Log.Warn("Assistant: " + msg);
            Publish();
            return msg;
        }
        finally
        {
            if (State != "listening") SetState("ready");
            _one.Release();
        }
    }

    private async Task Speak(string reply, CancellationToken ct)
    {
        var voice = _sp.GetService<Voice.VoiceService>();
        if (voice == null || !_cfg.Current.Voice.SpeakReplies) { SetState("speaking"); await Task.Delay(Math.Min(4000, 600 + reply.Length * 25), ct); return; }
        SetState("speaking");
        await voice.Speak(reply, ct);
    }

    private async Task<string> Loop(CancellationToken ct)
    {
        var maxRounds = Math.Clamp(_cfg.Current.Gemini.MaxToolRounds, 1, 15);
        for (int round = 0; round < maxRounds; round++)
        {
            JsonObject body;
            lock (_l)
            {
                body = new JsonObject
                {
                    ["systemInstruction"] = new JsonObject { ["parts"] = new JsonArray(new JsonObject { ["text"] = SystemPrompt() }) },
                    ["contents"] = new JsonArray(_contents.Select(c => c.DeepClone()).ToArray()),
                    ["tools"] = new JsonArray(new JsonObject { ["functionDeclarations"] = _tools.Declarations() }),
                    ["generationConfig"] = new JsonObject { ["temperature"] = _cfg.Current.Gemini.Temperature, ["maxOutputTokens"] = 2048 },
                };
            }
            var resp = await _gemini.Generate(body, ct);
            var cand = resp["candidates"]?[0];
            var content = cand?["content"];
            if (content == null)
            {
                var block = resp["promptFeedback"]?["blockReason"]?.GetValue<string>() ?? cand?["finishReason"]?.GetValue<string>() ?? "no answer";
                throw new InvalidOperationException("Gemini returned no answer (" + block + ").");
            }
            if (content["role"] == null) content["role"] = "model";
            lock (_l) _contents.Add(content.DeepClone());
            var parts = content["parts"]?.AsArray() ?? new JsonArray();
            var calls = parts.Where(p => p?["functionCall"] != null).Select(p => p!["functionCall"]!).ToList();
            if (calls.Count == 0)
                return string.Concat(parts.Where(p => p?["text"] != null && p["thought"]?.GetValue<bool>() != true).Select(p => p!["text"]!.GetValue<string>())).Trim();

            var responses = new JsonArray();
            foreach (var call in calls)
            {
                var name = call["name"]!.GetValue<string>();
                var args = JsonDocument.Parse(call["args"]?.ToJsonString() ?? "{}").RootElement;
                var step = new Dictionary<string, object?> { ["tool"] = name, ["status"] = "running", ["args"] = call["args"]?.ToJsonString() };
                _steps.Add(step);
                Publish();
                var r = await _tools.Execute(name, args, new ToolContext { Source = "gemini", Ct = ct });
                step["status"] = r.Status;
                if (r.Error != null) step["error"] = r.Error;
                Publish();
                if (r.Ok && _tools.Get(name)?.Panel is { } panel) Expand(panel, r.Result);
                var resultNode = r.Ok ? JsonSerializer.SerializeToNode(r.Result, ConfigStore.Json) : new JsonObject { ["error"] = r.Error, ["status"] = r.Status };
                var fr = new JsonObject { ["name"] = name, ["response"] = new JsonObject { ["result"] = resultNode } };
                if (call["id"] != null) fr["id"] = call["id"]!.DeepClone();
                responses.Add(new JsonObject { ["functionResponse"] = fr });
            }
            lock (_l) _contents.Add(new JsonObject { ["role"] = "user", ["parts"] = responses });
        }
        return "I stopped after several steps without finishing. Tell me how you'd like to continue.";
    }

    /// <summary>Ask the mini display to expand a panel. It holds while speaking, then the configured tail.</summary>
    public void Expand(string panel, object? data = null, int? seconds = null) =>
        _hub.Publish("expand", new { panel, data, hold = "speech", seconds });

    private void AddChat(string role, string text, string source, List<object>? steps = null)
    {
        lock (_l) { _chat.Add(new ChatMessage(role, text, DateTimeOffset.Now, source, steps?.ToList())); if (_chat.Count > 100) _chat.RemoveAt(0); }
        _hub.Publish("chat", Chat.TakeLast(40));
    }

    /// <summary>Keep the conversation short: last ~24 entries, starting on a plain user text turn.</summary>
    private void Trim()
    {
        while (_contents.Count > 24) _contents.RemoveAt(0);
        while (_contents.Count > 1 && !(_contents[0]["role"]?.GetValue<string>() == "user" && _contents[0]["parts"]?[0]?["text"] != null))
            _contents.RemoveAt(0);
    }

    private string SystemPrompt()
    {
        var t = _tel.Latest;
        var g = _games.Current;
        var c = _cfg.Current;
        string F(double? v, string u, int d = 0) => v.HasValue ? Math.Round(v.Value, d) + u : "unavailable";
        var disks = string.Join(", ", t.Disks.Select(x => $"{x.Name} {x.FreeGb:0} GB free of {x.TotalGb:0}"));
        return $"""
        You are {c.AssistantName}, the AI assistant inside "{c.ProjectName}", running on the user's Windows 11 gaming PC.
        You are powered by Google Gemini and you control the PC only through the function tools you are given.

        PC: {t.CpuName}, {t.Gpu?.Name ?? "NVIDIA GPU"}, {t.RamTotalGb:0} GB RAM, machine name {t.Machine}.
        Now: {DateTimeOffset.Now:dddd, MMMM d yyyy, h:mm tt}. Uptime {TimeSpan.FromSeconds(t.UptimeSec):d\d\ h\h\ m\m}.
        Live: CPU {t.CpuPercent:0}% · GPU {F(t.Gpu?.UsagePercent, "%")} at {F(t.Gpu?.TempC, "°C")} · RAM {t.RamPercent:0}% · Disks: {disks}.
        Mode: {t.Mode}. Foreground app: {t.ForegroundApp}. Game running: {(g == null ? "none" : $"{g.Name} for {g.DurationSec / 60} min")}.

        How to work:
        - When a tool can do what the user asks, CALL IT. Do not tell the user how to do it themselves.
        - Plan multi-step tasks and chain tools (e.g. "get my PC ready for gaming": check status, close heavy apps only with approval, launch Steam, start a playlist).
        - Only report what tool results actually say. Never claim something happened if the tool failed or was not called. Never invent numbers; if a value is "unavailable", say so.
        - Tools marked as needing approval will pause for the user to approve on screen. If one comes back denied, accept it.
        - If no tool can do the task, say exactly what capability is missing and call report_missing_capability so it can be built later.
        - If the request is ambiguous (e.g. several games match), ask a short clarifying question.
        - Your reply is spoken aloud and shown on a small 6-inch display: answer in 1–3 short sentences, plain text, no markdown, no lists unless asked.
        - Use show_on_display when a visual panel helps (weather, notifications, pc, fps, network, media, game, storage, diagnostics).
        """;
    }
}
