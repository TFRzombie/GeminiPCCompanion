using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Companion.Core;

namespace Companion.Assistant;

/// <summary>Safe = runs at once. Confirm = asks the user on the display/app first. Dangerous = always asks, can't be set to allow.</summary>
public enum Risk { Safe, Confirm, Dangerous }

public sealed class ToolContext
{
    public required string Source { get; init; }        // gemini | ui | voice | text
    public CancellationToken Ct { get; init; }
}

/// <summary>A capability the assistant can use. Description and parameter schema are what Gemini sees.</summary>
public sealed class ToolDef
{
    public required string Name { get; init; }
    public required string Category { get; init; }
    public required string Description { get; init; }
    public Risk Risk { get; init; } = Risk.Safe;
    public JsonObject Parameters { get; init; } = Schema.Obj();
    public required Func<JsonElement, ToolContext, Task<object>> Run { get; init; }
    /// <summary>Optional: decide risk from the actual arguments (e.g. opening an .exe needs approval, a .txt doesn't).</summary>
    public Func<JsonElement, Risk>? RiskFor { get; init; }
    /// <summary>Text shown in the approval prompt.</summary>
    public Func<JsonElement, string>? Describe { get; init; }
    /// <summary>Panel to expand on the mini display after this tool succeeds.</summary>
    public string? Panel { get; init; }
}

/// <summary>Tiny helper for writing Gemini/OpenAPI parameter schemas.</summary>
public static class Schema
{
    public static JsonObject Obj(params (string name, JsonObject schema, bool required)[] props)
    {
        var p = new JsonObject();
        var req = new JsonArray();
        foreach (var (n, s, r) in props) { p[n] = s; if (r) req.Add(n); }
        var o = new JsonObject { ["type"] = "object", ["properties"] = p };
        if (req.Count > 0) o["required"] = req;
        return o;
    }
    public static JsonObject Str(string d, params string[] options)
    {
        var o = new JsonObject { ["type"] = "string", ["description"] = d };
        if (options.Length > 0) o["enum"] = new JsonArray(options.Select(x => (JsonNode)x).ToArray());
        return o;
    }
    public static JsonObject Int(string d) => new() { ["type"] = "integer", ["description"] = d };
    public static JsonObject Bool(string d) => new() { ["type"] = "boolean", ["description"] = d };
}

public static class Args
{
    public static string? S(this JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind != JsonValueKind.Null ? (v.ValueKind == JsonValueKind.String ? v.GetString() : v.ToString()) : null;
    public static string Req(this JsonElement e, string k) => S(e, k) is { Length: > 0 } s ? s : throw new ArgumentException($"Missing required argument '{k}'.");
    public static int? I(this JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) ? v.ValueKind == JsonValueKind.Number ? (int)v.GetDouble() : int.TryParse(v.ToString(), out var i) ? i : null : null;
    public static bool? B(this JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) ? v.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => bool.TryParse(v.ToString(), out var b) ? b : null } : null;
}

public sealed record ToolResult(bool Ok, object? Result, string? Error, string Status);

/// <summary>
/// The controlled execution layer. Every action, whether Gemini or a button in the app or on the display
/// asked for it, goes through Execute: permission check → approval if needed → run → history log.
/// Gemini never gets a shell; it can only call these named tools with validated arguments.
/// </summary>
public sealed class ToolRegistry
{
    private readonly ConcurrentDictionary<string, ToolDef> _tools = new();
    private readonly ConfigStore _cfg;
    private readonly Approvals _approvals;
    private readonly ExecutionHistory _history;
    private readonly Hub _hub;
    public readonly List<object> MissingCapabilities = new();

    public ToolRegistry(ConfigStore cfg, Approvals approvals, ExecutionHistory history, Hub hub)
    { _cfg = cfg; _approvals = approvals; _history = history; _hub = hub; }

    public void Add(ToolDef t) => _tools[t.Name] = t;
    public IReadOnlyCollection<ToolDef> All => _tools.Values.OrderBy(t => t.Category).ThenBy(t => t.Name).ToList();
    public ToolDef? Get(string name) => _tools.GetValueOrDefault(name);

    public string Permission(ToolDef t)
    {
        _cfg.Current.ToolPermissions.TryGetValue(t.Name, out var p);
        if (p == "deny") return "deny";
        if (t.Risk == Risk.Dangerous) return "confirm";
        return p ?? (t.Risk == Risk.Safe ? "allow" : "confirm");
    }

    public JsonArray Declarations() => new(All.Where(t => Permission(t) != "deny").Select(t => (JsonNode)new JsonObject
    {
        ["name"] = t.Name,
        ["description"] = t.Description + (t.Risk != Risk.Safe ? " (Requires the user's approval on screen before it runs.)" : ""),
        ["parameters"] = t.Parameters.DeepClone(),
    }).ToArray());

    public async Task<ToolResult> Execute(string name, JsonElement args, ToolContext ctx)
    {
        var argText = args.ValueKind == JsonValueKind.Undefined ? "{}" : args.GetRawText();
        if (!_tools.TryGetValue(name, out var t))
        {
            _history.Add(name, ctx.Source, argText, "unknown", "No such tool");
            return new(false, null, $"There is no tool named '{name}'. Call list_tools to see what exists.", "unknown");
        }
        var perm = Permission(t);
        if (perm == "deny")
        {
            _history.Add(name, ctx.Source, argText, "blocked", "Disabled in Security settings");
            return new(false, null, "This tool is disabled in the companion's Security settings.", "blocked");
        }
        var risk = t.RiskFor?.Invoke(args) ?? t.Risk;
        var explicitAllow = _cfg.Current.ToolPermissions.TryGetValue(t.Name, out var ov) && ov == "allow";
        var needsApproval = risk == Risk.Dangerous || (risk == Risk.Confirm && !explicitAllow) || perm == "confirm";
        // A button the user pressed on the dashboard is their consent, except for Dangerous actions (restart, shutdown...).
        if (ctx.Source == "ui" && risk != Risk.Dangerous) needsApproval = false;

        if (needsApproval)
        {
            var desc = t.Describe?.Invoke(args) ?? $"{t.Name} {argText}";
            var ok = await _approvals.Ask(t.Name, desc, risk, ctx.Ct);
            if (!ok)
            {
                _history.Add(name, ctx.Source, argText, "denied", "User did not approve");
                return new(false, null, "The user did not approve this action (denied or timed out). Do not retry unless they ask.", "denied");
            }
        }

        try
        {
            var result = await t.Run(args, ctx);
            _history.Add(name, ctx.Source, argText, "ok", JsonSerializer.Serialize(result, ConfigStore.Json));
            _hub.Publish("history", new { tool = name, status = "ok", source = ctx.Source, time = DateTimeOffset.Now });
            return new(true, result, null, "ok");
        }
        catch (Exception ex)
        {
            var msg = ex is ArgumentException or InvalidOperationException or FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException ? ex.Message : $"{ex.GetType().Name}: {ex.Message}";
            _history.Add(name, ctx.Source, argText, "error", msg);
            _hub.Publish("history", new { tool = name, status = "error", source = ctx.Source, time = DateTimeOffset.Now });
            return new(false, null, msg, "error");
        }
    }
}

/// <summary>Pending approvals, answered from the mini display or main app.</summary>
public sealed class Approvals
{
    public sealed record Pending(string Id, string Tool, string Description, string Risk, DateTimeOffset Asked, DateTimeOffset Expires);
    private readonly ConcurrentDictionary<string, (Pending p, TaskCompletionSource<bool> tcs)> _open = new();
    private readonly Hub _hub;
    public Approvals(Hub hub) => _hub = hub;
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    public async Task<bool> Ask(string tool, string description, Risk risk, CancellationToken ct)
    {
        var p = new Pending(Guid.NewGuid().ToString("N")[..10], tool, description, risk.ToString(), DateTimeOffset.Now, DateTimeOffset.Now + Timeout);
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _open[p.Id] = (p, tcs);
        Publish();
        try
        {
            var done = await Task.WhenAny(tcs.Task, Task.Delay(Timeout, ct));
            return done == tcs.Task && tcs.Task.Result;
        }
        catch (OperationCanceledException) { return false; }
        finally { _open.TryRemove(p.Id, out _); Publish(); }
    }

    public bool Answer(string id, bool allow)
    {
        if (!_open.TryGetValue(id, out var x)) return false;
        x.tcs.TrySetResult(allow);
        return true;
    }

    public IEnumerable<Pending> Open => _open.Values.Select(v => v.p);
    private void Publish() => _hub.Publish("approvals", Open.ToList());
}
