using System.Text;
using System.Xml.Linq;
using Companion.Core;
using Microsoft.Data.Sqlite;

namespace Companion.Integrations;

public sealed record AppNotification
{
    public long Id { get; init; }
    public string App { get; init; } = "";
    public string AppId { get; init; } = "";
    public string Title { get; init; } = "";
    public string Body { get; init; } = "";
    public DateTimeOffset Time { get; init; }
    public List<string> Images { get; init; } = new();   // served through /api/notifications/{id}/image/{n}
    public string Priority { get; init; } = "normal";    // normal | high (alarms, calls, reminders, system warnings)
    public bool Unread { get; set; } = true;
    public bool Hidden { get; init; }                    // content hidden by privacy setting
    public string Source { get; init; } = "windows";      // windows | companion
}

/// <summary>
/// Reads real Windows toast notifications from the user's own notification store
/// (%LOCALAPPDATA%\Microsoft\Windows\Notifications\wpndatabase.db), read-only. This is the data
/// Action Center shows, from Discord, Steam, Windows and every other app. The companion also adds
/// its own alerts (temperature, storage) to the same feed.
/// </summary>
public sealed class NotificationService : BackgroundService
{
    private readonly ConfigStore _cfg;
    private readonly Hub _hub;
    private readonly StartApps _apps;
    private readonly List<AppNotification> _items = new();
    private readonly Dictionary<long, List<string>> _imagePaths = new();
    private readonly object _l = new();
    private long _lastOrder = -1;
    private long _ownId = -1;
    public string? Unavailable { get; private set; }
    private static readonly string Db = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\Windows\Notifications\wpndatabase.db");
    public event Action<AppNotification>? Arrived;

    public NotificationService(ConfigStore cfg, Hub hub, StartApps apps) { _cfg = cfg; _hub = hub; _apps = apps; }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var first = true;
        while (!ct.IsCancellationRequested)
        {
            if (_cfg.Current.Notifications.Enabled)
            {
                try { Poll(first); Unavailable = null; first = false; }
                catch (Exception ex) { if (Unavailable == null) Log.Warn("Notification store: " + ex.Message); Unavailable = ex.Message; }
            }
            await Task.Delay(1500, ct);
        }
    }

    private void Poll(bool initial)
    {
        if (!File.Exists(Db)) throw new FileNotFoundException("Windows notification store not found");
        using var c = new SqliteConnection($"Data Source={Db};Mode=ReadOnly;Cache=Shared");
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT n.[Order], n.Id, h.PrimaryId, n.Payload, n.ArrivalTime FROM Notification n JOIN NotificationHandler h ON h.RecordId = n.HandlerId WHERE n.Type = 'toast' AND n.[Order] > $o ORDER BY n.[Order]";
        cmd.Parameters.AddWithValue("$o", _lastOrder);
        using var r = cmd.ExecuteReader();
        var fresh = new List<AppNotification>();
        while (r.Read())
        {
            _lastOrder = Math.Max(_lastOrder, r.GetInt64(0));
            var payload = r.IsDBNull(3) ? "" : Encoding.UTF8.GetString((byte[])r[3]);
            var n = Parse(r.GetInt64(1), r.GetString(2), payload, r.IsDBNull(4) ? 0 : r.GetInt64(4));
            if (n == null) continue;
            if (_cfg.Current.Notifications.MutedApps.Any(m => n.App.Contains(m, StringComparison.OrdinalIgnoreCase))) continue;
            fresh.Add(initial ? n with { } : n);
        }
        if (fresh.Count == 0) return;
        lock (_l)
        {
            foreach (var n in fresh) { if (initial) n.Unread = false; _items.Insert(0, n); }
            if (_items.Count > 200) _items.RemoveRange(200, _items.Count - 200);
        }
        if (!initial) foreach (var n in fresh) Arrived?.Invoke(n);
        Publish();
    }

    private AppNotification? Parse(long id, string aumid, string xml, long filetime)
    {
        try
        {
            var doc = XDocument.Parse(xml);
            var texts = doc.Descendants("text").Select(t => t.Value.Trim()).Where(t => t.Length > 0).ToList();
            var images = doc.Descendants("image").Select(i => (string?)i.Attribute("src")).Where(s => !string.IsNullOrEmpty(s)).Cast<string>().ToList();
            var scenario = (string?)doc.Root?.Attribute("scenario") ?? "";
            var show = _cfg.Current.Notifications.ShowContent;
            lock (_l) _imagePaths[id] = images;
            return new AppNotification
            {
                Id = id, AppId = aumid, App = _apps.FriendlyName(aumid),
                Title = show ? texts.ElementAtOrDefault(0) ?? "" : "New notification",
                Body = show ? string.Join("\n", texts.Skip(1)) : "",
                Hidden = !show,
                Time = filetime > 0 ? DateTimeOffset.FromFileTime(filetime) : DateTimeOffset.Now,
                Images = show && _cfg.Current.Notifications.ShowImages ? images.Select((_, i) => $"/api/notifications/{id}/image/{i}").ToList() : new(),
                Priority = scenario is "alarm" or "reminder" or "incomingCall" or "urgent" ? "high" : "normal",
            };
        }
        catch { return null; }
    }

    /// <summary>Only files a notification itself referenced are ever served.</summary>
    public (string? path, string? url) ImageSource(long id, int index)
    {
        lock (_l)
        {
            if (!_imagePaths.TryGetValue(id, out var list) || index >= list.Count) return (null, null);
            var src = list[index];
            if (src.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return (null, src);
            if (Uri.TryCreate(src, UriKind.Absolute, out var u) && u.IsFile) return (u.LocalPath, null);
            if (src.StartsWith("ms-appdata:///local/")) return (null, null);
            return (File.Exists(src) ? src : null, null);
        }
    }

    public void AddCompanionAlert(string title, string body, string priority = "high")
    {
        var n = new AppNotification { Id = Interlocked.Decrement(ref _ownId), App = _cfg.Current.ProjectName, AppId = "companion", Title = title, Body = body, Time = DateTimeOffset.Now, Priority = priority, Source = "companion" };
        lock (_l) _items.Insert(0, n);
        Arrived?.Invoke(n);
        Publish();
    }

    public List<AppNotification> Recent(int n = 50) { lock (_l) return _items.Take(n).ToList(); }
    public void MarkRead(long? id) { lock (_l) foreach (var n in _items.Where(x => id == null || x.Id == id)) n.Unread = false; Publish(); }
    public void Clear() { lock (_l) _items.Clear(); Publish(); }

    public void Publish()
    {
        lock (_l)
        {
            var groups = _items.GroupBy(n => n.App).Select(g => new { app = g.Key, count = g.Count(), unread = g.Count(x => x.Unread) }).ToList();
            _hub.Publish("notifications", new { unread = _items.Count(n => n.Unread), items = _items.Take(30), groups, unavailable = Unavailable });
        }
    }
}
