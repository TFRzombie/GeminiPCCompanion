using System.Collections.Concurrent;
using System.Text.Json;

namespace Companion.Core;

/// <summary>Small file + memory logger. The main app's "System logs" page reads the ring buffer.</summary>
public static class Log
{
    private static readonly ConcurrentQueue<LogEntry> Ring = new();
    private static readonly object FileLock = new();
    public record LogEntry(DateTimeOffset Time, string Level, string Message);

    public static void Info(string m) => Write("info", m);
    public static void Warn(string m) => Write("warn", m);
    public static void Error(string m, Exception? ex = null) => Write("error", ex == null ? m : $"{m}: {ex.GetType().Name}: {ex.Message}");

    private static void Write(string level, string message)
    {
        var e = new LogEntry(DateTimeOffset.Now, level, message);
        Ring.Enqueue(e);
        while (Ring.Count > 500) Ring.TryDequeue(out _);
        Console.WriteLine($"{e.Time:HH:mm:ss} [{level}] {message}");
        try
        {
            lock (FileLock)
            {
                var fi = new FileInfo(AppPaths.LogFile);
                if (fi.Exists && fi.Length > 5_000_000) File.Move(AppPaths.LogFile, AppPaths.LogFile + ".old", true);
                File.AppendAllText(AppPaths.LogFile, $"{e.Time:O} [{level}] {message}{Environment.NewLine}");
            }
        }
        catch { /* logging must never crash the app */ }
    }

    public static IEnumerable<LogEntry> Recent(int n = 200) => Ring.Reverse().Take(n);
}

/// <summary>Every tool execution, approval and refusal, appended to history.jsonl.</summary>
public sealed class ExecutionHistory
{
    public record Entry(DateTimeOffset Time, string Tool, string Source, string Args, string Status, string Result);
    private readonly ConcurrentQueue<Entry> _recent = new();
    private readonly object _lock = new();

    public ExecutionHistory()
    {
        if (!File.Exists(AppPaths.HistoryFile)) return;
        foreach (var line in File.ReadLines(AppPaths.HistoryFile).TakeLast(300))
        {
            try { var e = JsonSerializer.Deserialize<Entry>(line, ConfigStore.Json); if (e != null) _recent.Enqueue(e); } catch { }
        }
    }

    public void Add(string tool, string source, string args, string status, string result)
    {
        var e = new Entry(DateTimeOffset.Now, tool, source, Trim(args, 600), status, Trim(result, 1500));
        _recent.Enqueue(e);
        while (_recent.Count > 300) _recent.TryDequeue(out _);
        lock (_lock) File.AppendAllText(AppPaths.HistoryFile, JsonSerializer.Serialize(e, new JsonSerializerOptions(JsonSerializerDefaults.Web)) + "\n");
    }

    public IEnumerable<Entry> Recent(int n = 100) => _recent.Reverse().Take(n);
    private static string Trim(string s, int n) => s.Length <= n ? s : s[..n] + "…";
}
