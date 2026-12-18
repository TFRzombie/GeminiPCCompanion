using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Management;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Companion.Core;
using Companion.Games;
using Companion.Integrations;
using Companion.Monitoring;
using Microsoft.Win32;

namespace Companion.Diagnostics;

public sealed record Check(string Category, string Name, string Status, string Summary, List<string> Evidence, string? Recommendation = null, string? FixId = null);

public sealed record DiagnosticReport(string Id, DateTimeOffset Started, DateTimeOffset Finished, string Scope, string Overall,
    List<Check> Checks, List<string> NotChecked, List<object> ActionsTaken)
{
    public int Critical => Checks.Count(c => c.Status == "critical");
    public int Warnings => Checks.Count(c => c.Status == "warn");
}

/// <summary>
/// Read-only health checks of the real PC. Each check gathers evidence (counters, event logs, WMI,
/// registry), rates it ok / info / warn / critical / unavailable, and explains it. Anything that could
/// not be read is listed under NotChecked, so the report never claims more than it saw.
/// Fixes are separate tools that need approval, and re-run their check afterwards to verify.
/// </summary>
public sealed class DiagnosticsService
{
    private readonly Telemetry _tel;
    private readonly GpuMonitor _gpu;
    private readonly NetworkProbe _probe;
    private readonly ProcessSnapshot _procs;
    private readonly FpsMonitor _fps;
    private readonly GameTracker _games;
    private readonly ConfigStore _cfg;
    private readonly Hub _hub;
    private readonly NotificationService _notes;
    public DiagnosticReport? Last { get; private set; }
    public bool Running { get; private set; }

    public DiagnosticsService(Telemetry tel, GpuMonitor gpu, NetworkProbe probe, ProcessSnapshot procs, FpsMonitor fps, GameTracker games, ConfigStore cfg, Hub hub, NotificationService notes)
    {
        _tel = tel; _gpu = gpu; _probe = probe; _procs = procs; _fps = fps; _games = games; _cfg = cfg; _hub = hub; _notes = notes;
        Last = LoadLast();
    }

    public static readonly string[] Scopes = { "full", "hardware", "windows", "storage", "network", "gaming", "apps" };

    public async Task<DiagnosticReport> Run(string scope = "full", bool speedTest = false, CancellationToken ct = default)
    {
        if (Running) throw new InvalidOperationException("A diagnostic run is already in progress.");
        Running = true;
        var started = DateTimeOffset.Now;
        var checks = new List<Check>();
        var notChecked = new List<string>();
        var steps = new List<(string cat, Func<Task> run)>();
        bool want(string c) => scope == "full" || scope == c;
        if (want("hardware")) steps.Add(("hardware", () => Task.Run(() => Hardware(checks, notChecked), ct)));
        if (want("windows")) steps.Add(("windows", () => Task.Run(() => Windows(checks, notChecked), ct)));
        if (want("storage")) steps.Add(("storage", () => Task.Run(() => Storage(checks, notChecked), ct)));
        if (want("network")) steps.Add(("network", () => Network(checks, notChecked, speedTest, ct)));
        if (want("gaming")) steps.Add(("gaming", () => Task.Run(() => Gaming(checks, notChecked), ct)));
        if (want("apps")) steps.Add(("apps", () => Task.Run(() => Apps(checks, notChecked), ct)));
        try
        {
            for (int i = 0; i < steps.Count; i++)
            {
                _hub.Publish("diagnostics", new { running = true, progress = (double)i / steps.Count, current = steps[i].cat });
                try { await steps[i].run(); }
                catch (Exception ex) { notChecked.Add($"{steps[i].cat}: check crashed ({ex.Message})"); }
            }
            var overall = checks.Any(c => c.Status == "critical") ? "critical" : checks.Any(c => c.Status == "warn") ? "attention" : "healthy";
            var report = new DiagnosticReport("diag-" + started.ToString("yyyyMMdd-HHmmss"), started, DateTimeOffset.Now, scope, overall,
                checks.OrderBy(c => c.Status switch { "critical" => 0, "warn" => 1, "unavailable" => 3, "info" => 4, _ => 5 }).ToList(), notChecked, new());
            Last = report;
            File.WriteAllText(Path.Combine(AppPaths.Reports, report.Id + ".json"), JsonSerializer.Serialize(report, ConfigStore.Json));
            _hub.Publish("diagnostics", new { running = false, progress = 1.0, report = Summary(report) });
            return report;
        }
        finally { Running = false; }
    }

    public static object Summary(DiagnosticReport r) => new
    {
        r.Id, r.Overall, r.Started, r.Scope, r.Critical, r.Warnings, ok = r.Checks.Count(c => c.Status == "ok"),
        issues = r.Checks.Where(c => c.Status is "critical" or "warn").Select(c => new { c.Category, c.Name, c.Status, c.Summary, c.Recommendation, c.FixId }).ToList(),
        notChecked = r.NotChecked,
    };

    // ---------------- HARDWARE ----------------
    private void Hardware(List<Check> c, List<string> nc)
    {
        var t = _tel.Latest;
        var hist = _tel.History.Last(60);
        var avgCpu = hist.Count > 0 ? hist.Average(h => h.CpuPercent) : t.CpuPercent;
        c.Add(new("Hardware", "CPU load", avgCpu > 90 ? "warn" : "ok", $"{t.CpuName}: {avgCpu:0}% average over the last minute.",
            new() { $"Now {t.CpuPercent:0}%", $"Clock {(t.CpuClockGhz?.ToString("0.00") ?? "?")} GHz" }, avgCpu > 90 ? "Something is keeping the CPU busy. Check the top processes below." : null));
        if (t.CpuTempC is { } ct)
            c.Add(new("Hardware", "CPU temperature (ACPI zone)", ct > 90 ? "critical" : ct > 80 ? "warn" : "ok", $"{ct:0}°C from the motherboard ACPI thermal zone.",
                new() { "Source: Windows 'Thermal Zone Information' counter (not the CPU's internal package sensor)" }));
        else
        {
            c.Add(new("Hardware", "CPU temperature", "unavailable", "The CPU package temperature can't be read without admin rights and a sensor driver.",
                new() { "No ACPI thermal zone exposed", "Companion runs as a normal user" }, "Run the companion as administrator so Windows can expose the ACPI thermal zone, or check the temperature in your BIOS or motherboard tool."));
            nc.Add("CPU package temperature (needs administrator sensor access)");
        }
        nc.Add("Fan speeds for CPU/case fans (needs administrator sensor access)");

        var g = _gpu.Latest;
        if (g == null) { c.Add(new("Hardware", "GPU", "unavailable", _gpu.Unavailable ?? "nvidia-smi not responding", new())); nc.Add("GPU sensors"); }
        else
        {
            var temp = g.TempC ?? 0;
            c.Add(new("Hardware", "GPU temperature", temp >= 87 ? "critical" : temp >= 80 ? "warn" : "ok", $"{g.Name} at {temp:0}°C, {g.UsagePercent:0}% load, fan {g.FanPercent?.ToString("0") ?? "?"}%.",
                new() { $"Driver {g.Driver}", $"Power {g.PowerW?.ToString("0") ?? "?"} W", $"Core {g.ClockMhz:0} MHz, memory {g.MemClockMhz:0} MHz" },
                temp >= 80 ? "Clean dust from the GPU and front intake, check case airflow, or set a more aggressive fan curve in MSI Afterburner." : null));
            c.Add(new("Hardware", "VRAM", g.VramPercent > 92 ? "warn" : "ok", $"{g.VramUsedMb / 1024:0.0} of {g.VramTotalMb / 1024:0.0} GB VRAM in use ({g.VramPercent:0}%).", new(),
                g.VramPercent > 92 ? $"VRAM is {g.VramPercent:0}% full ({g.VramUsedMb / 1024:0.#} of {g.VramTotalMb / 1024:0.#} GB): lower texture quality in games or close GPU-heavy apps (browsers, Wallpaper Engine, OBS)." : null));
        }
        var ramPct = t.RamPercent;
        c.Add(new("Hardware", "Memory", ramPct > 90 ? "critical" : ramPct > 80 ? "warn" : "ok", $"{t.RamUsedGb:0.0} of {t.RamTotalGb:0} GB in use ({ramPct:0}%), {t.RamAvailableGb:0.0} GB available.",
            TopMem(5), ramPct > 80 ? "Close the biggest memory users listed in the evidence." : null));
    }

    private List<string> TopMem(int n) => _procs.All.GroupBy(p => p.Name).Select(g => (g.Key, mb: g.Sum(x => x.WorkingSetMb)))
        .OrderByDescending(x => x.mb).Take(n).Select(x => $"{x.Key}: {x.mb:N0} MB").ToList();

    // ---------------- WINDOWS ----------------
    private void Windows(List<Check> c, List<string> nc)
    {
        using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        var build = k?.GetValue("CurrentBuild") as string ?? "?";
        var ubr = k?.GetValue("UBR")?.ToString() ?? "";
        var product = (k?.GetValue("ProductName") as string ?? "Windows").Replace("Windows 10", int.TryParse(build, out var b) && b >= 22000 ? "Windows 11" : "Windows 10");
        var display = k?.GetValue("DisplayVersion") as string ?? "";
        c.Add(new("Windows", "Version", "info", $"{product} {display} (build {build}.{ubr}).", new()));

        var up = TimeSpan.FromSeconds(_tel.Latest.UptimeSec);
        c.Add(new("Windows", "Uptime", up.TotalDays > 7 ? "warn" : "ok", $"Up for {up.Days}d {up.Hours}h.", new(),
            up.TotalDays > 7 ? "Restart soon: long uptimes let memory leaks and pending updates pile up." : null));

        var pending = new List<string>();
        if (Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending") != null) pending.Add("Component servicing");
        if (Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired") != null) pending.Add("Windows Update");
        if (Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager")?.GetValue("PendingFileRenameOperations") != null) pending.Add("Pending file renames");
        c.Add(new("Windows", "Pending restart", pending.Count > 0 ? "warn" : "ok", pending.Count > 0 ? "Windows is waiting for a restart to finish installing something." : "No restart pending.", pending,
            pending.Count > 0 ? "Restart the PC when convenient." : null, pending.Count > 0 ? "restart_pc" : null));

        try
        {
            using var s = new ManagementObjectSearcher("SELECT HotFixID, InstalledOn FROM Win32_QuickFixEngineering");
            var dates = s.Get().Cast<ManagementObject>().Select(m => DateTime.TryParse(m["InstalledOn"]?.ToString(), out var d) ? d : (DateTime?)null).Where(d => d.HasValue).Select(d => d!.Value).ToList();
            if (dates.Count > 0)
            {
                var last = dates.Max();
                var age = (DateTime.Now - last).TotalDays;
                c.Add(new("Windows", "Updates", age > 60 ? "warn" : "ok", $"Last update installed {last:MMM d, yyyy} ({age:0} days ago).", new() { $"{dates.Count} updates on record" },
                    age > 60 ? "Open Settings → Windows Update and check for updates." : null));
            }
        }
        catch { nc.Add("Windows Update history"); }

        // Event logs: errors, unexpected shutdowns, app crashes, GPU driver resets
        EventSummary(c, nc);

        var startup = StartupPrograms();
        c.Add(new("Windows", "Startup programs", startup.Count > 15 ? "warn" : "info", $"{startup.Count} programs start with Windows.", startup.Take(20).ToList(),
            startup.Count > 15 ? "Disable ones you don't need in Task Manager → Startup apps to speed up boot." : null));
    }

    public static List<string> StartupPrograms()
    {
        var list = new List<string>();
        foreach (var (hive, path) in new[] { (Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Run"), (Registry.LocalMachine, @"Software\Microsoft\Windows\CurrentVersion\Run"), (Registry.LocalMachine, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run") })
            using (var k = hive.OpenSubKey(path)) if (k != null) list.AddRange(k.GetValueNames().Where(n => n.Length > 0));
        foreach (var dir in new[] { Environment.GetFolderPath(Environment.SpecialFolder.Startup), Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup) })
            if (Directory.Exists(dir)) list.AddRange(Directory.GetFiles(dir).Where(f => !f.EndsWith(".ini")).Select(Path.GetFileNameWithoutExtension)!);
        return list.Distinct().ToList();
    }

    private static void EventSummary(List<Check> c, List<string> nc)
    {
        List<EventRecord> Query(string log, string xpath, int max = 300)
        {
            var list = new List<EventRecord>();
            using var r = new EventLogReader(new EventLogQuery(log, PathType.LogName, xpath) { ReverseDirection = true });
            for (int i = 0; i < max && r.ReadEvent() is { } e; i++) list.Add(e);
            return list;
        }
        long ms(int days) => (long)TimeSpan.FromDays(days).TotalMilliseconds;
        try
        {
            var sys = Query("System", $"*[System[(Level=1 or Level=2) and TimeCreated[timediff(@SystemTime) <= {ms(1)}]]]");
            var top = sys.GroupBy(e => e.ProviderName).OrderByDescending(g => g.Count()).Take(5).Select(g => $"{g.Key}: {g.Count()}×").ToList();
            c.Add(new("Windows", "System errors (24 h)", sys.Count > 50 ? "warn" : sys.Count > 0 ? "info" : "ok", $"{sys.Count} critical/error events in the System log in the last 24 hours.", top, sys.Count > 50 ? "Many of these are routine driver/service messages; Reliability Monitor shows which ones matter." : null, sys.Count > 50 ? "open_reliability" : null));

            var power = Query("System", $"*[System[Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID=41 and TimeCreated[timediff(@SystemTime) <= {ms(14)}]]]");
            c.Add(new("Windows", "Unexpected shutdowns (14 days)", power.Count > 0 ? "warn" : "ok", power.Count > 0 ? $"The PC lost power or hard-reset {power.Count} time(s) without shutting down cleanly." : "No unexpected shutdowns.",
                power.Take(5).Select(e => e.TimeCreated?.ToString("MMM d h:mm tt") ?? "").ToList(),
                power.Count > 0 ? "If these weren't you holding the power button, check PSU, overclocks/XMP, and GPU driver stability." : null));

            var tdr = Query("System", $"*[System[(Provider[@Name='nvlddmkm'] or Provider[@Name='Display']) and (EventID=13 or EventID=14 or EventID=4101 or EventID=153) and TimeCreated[timediff(@SystemTime) <= {ms(14)}]]]");
            c.Add(new("Windows", "GPU driver resets (14 days)", tdr.Count > 2 ? "warn" : tdr.Count > 0 ? "info" : "ok", tdr.Count > 0 ? $"The display driver stopped responding and recovered {tdr.Count} time(s)." : "No GPU driver resets.",
                tdr.Take(5).Select(e => $"{e.TimeCreated:MMM d h:mm tt} {e.ProviderName} {e.Id}").ToList(),
                tdr.Count > 2 ? "Do a clean NVIDIA driver install and remove any GPU overclock." : null));
        }
        catch (Exception ex) { nc.Add("System event log (" + ex.Message + ")"); }
        try
        {
            var crashes = Query("Application", $"*[System[Provider[@Name='Application Error' or @Name='Application Hang'] and (EventID=1000 or EventID=1002) and TimeCreated[timediff(@SystemTime) <= {ms(7)}]]]");
            var apps = crashes.Select(e => { try { return e.Properties.Count > 0 ? e.Properties[0].Value?.ToString() ?? "?" : "?"; } catch { return "?"; } })
                .GroupBy(a => a).OrderByDescending(g => g.Count()).Take(8).Select(g => $"{g.Key}: {g.Count()}×").ToList();
            c.Add(new("Applications", "App crashes / hangs (7 days)", crashes.Count > 10 ? "warn" : crashes.Count > 0 ? "info" : "ok", $"{crashes.Count} application crash or hang events in the last week.", apps,
                crashes.Count > 10 ? "Update or reinstall the apps that crash most often; check for corrupt files in their Steam/Epic verify option." : null, crashes.Count > 10 ? "open_reliability" : null));
        }
        catch (Exception ex) { nc.Add("Application event log (" + ex.Message + ")"); }
    }

    // ---------------- STORAGE ----------------
    private void Storage(List<Check> c, List<string> nc)
    {
        foreach (var d in DriveInfo.GetDrives().Where(x => x.DriveType == DriveType.Fixed && x.IsReady && x.TotalSize > 4L * 1073741824))
        {
            var freePct = 100.0 * d.AvailableFreeSpace / d.TotalSize;
            var freeGb = d.AvailableFreeSpace / 1073741824.0;
            var status = freePct < 5 || freeGb < 15 ? "critical" : freePct < 12 ? "warn" : "ok";
            c.Add(new("Storage", $"Drive {d.Name.TrimEnd('\\')} free space", status, $"{freeGb:0} GB free of {d.TotalSize / 1073741824.0:0} GB ({freePct:0.0}%).",
                new() { $"{d.DriveFormat}, label '{d.VolumeLabel}'" },
                status == "ok" ? null : d.Name.StartsWith("C") ? "C: is nearly full. Windows and games slow down and updates fail below ~10%. Move games to another drive with room (Steam → Storage → Move), clear temp files, and empty the Recycle Bin." : "Free up space or move data to a drive with room.", status != "ok" && d.Name.StartsWith("C") ? "free_space" : null));
        }
        try
        {
            var scope = new ManagementScope(@"\\.\root\Microsoft\Windows\Storage");
            using var s = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT FriendlyName, MediaType, HealthStatus, OperationalStatus, Size, BusType FROM MSFT_PhysicalDisk"));
            foreach (ManagementObject m in s.Get())
            {
                var health = Convert.ToInt32(m["HealthStatus"]); // 0 healthy, 1 warning, 2 unhealthy
                var media = Convert.ToInt32(m["MediaType"]) switch { 3 => "HDD", 4 => "SSD", 5 => "SCM", _ => "disk" };
                var bus = Convert.ToInt32(m["BusType"]) switch { 17 => "NVMe", 11 => "SATA", 7 => "USB", _ => "" };
                var name = m["FriendlyName"]?.ToString() ?? "Disk";
                c.Add(new("Storage", $"Disk health: {name}", health == 0 ? "ok" : health == 1 ? "warn" : "critical",
                    $"{name} ({bus} {media}, {Convert.ToDouble(m["Size"]) / 1e12:0.00} TB) reports {(health == 0 ? "Healthy" : health == 1 ? "Warning" : "Unhealthy")}.",
                    new() { "Source: Windows Storage health (MSFT_PhysicalDisk)" },
                    health == 0 ? null : "Back up this drive now and check it with the manufacturer's tool."));
            }
        }
        catch (Exception ex) { nc.Add("Physical disk health (" + ex.Message + ")"); }
        nc.Add("Raw SMART attributes (needs administrator access)");

        var temp = Path.GetTempPath();
        var (tempGb, tempFiles) = FolderSize(temp, 20000);
        c.Add(new("Storage", "Temp files", tempGb > 5 ? "warn" : "info", $"Your temp folder holds {tempGb:0.0} GB in {tempFiles:N0}+ files.", new() { temp },
            tempGb > 1 ? "Clearing temp files older than 2 days is safe." : null, tempGb > 0.5 ? "clear_temp_files" : null));

        var dl = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        if (Directory.Exists(dl))
        {
            var big = SafeFiles(dl, 3000).Select(f => new FileInfo(f)).Where(f => f.Length > 1L << 30).OrderByDescending(f => f.Length).Take(6).ToList();
            var (dlGb, _) = FolderSize(dl, 50000);
            c.Add(new("Storage", "Downloads folder", dlGb > 30 ? "warn" : "info", $"Downloads uses {dlGb:0.0} GB.", big.Select(f => $"{f.Name}: {f.Length / 1073741824.0:0.0} GB").ToList(),
                dlGb > 30 ? "Old installers and archives in Downloads are a quick place to reclaim space." : null));
        }
    }

    private static IEnumerable<string> SafeFiles(string dir, int max)
    {
        try { return Directory.EnumerateFiles(dir, "*", new System.IO.EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint }).Take(max); }
        catch { return Array.Empty<string>(); }
    }

    private static (double gb, int files) FolderSize(string dir, int max)
    {
        long total = 0; int n = 0;
        foreach (var f in SafeFiles(dir, max)) { try { total += new FileInfo(f).Length; n++; } catch { } }
        return (total / 1073741824.0, n);
    }

    // ---------------- NETWORK ----------------
    private async Task Network(List<Check> c, List<string> nc, bool speedTest, CancellationToken ct)
    {
        var n = _tel.Latest.Net;
        c.Add(new("Network", "Connection", n.Connected ? "ok" : "critical", n.Connected ? $"Connected via {n.Type} ({n.Adapter})." : "No network adapter with a gateway is up.", new()));
        var p = _probe.Latest;
        c.Add(new("Network", "Internet latency", p.PingMs == null ? "critical" : p.PingMs > 80 ? "warn" : "ok",
            p.PingMs == null ? "Internet hosts (1.1.1.1 / 8.8.8.8) are not answering pings." : $"{p.PingMs:0} ms to the internet, {p.GatewayMs?.ToString("0") ?? "?"} ms to your router.",
            new() { $"Jitter {p.JitterMs?.ToString("0.0") ?? "?"} ms", $"Loss {p.LossPercent?.ToString("0.#") ?? "?"}% over the last minute", $"Stability: {p.Stability}" },
            p.GatewayMs > 20 ? "Your router itself is slow to answer: that points at Wi-Fi signal or interference, not your ISP." : p.PingMs > 80 ? "High latency beyond the router points at the ISP or a busy connection." : null));
        if (p.LossPercent > 2)
            c.Add(new("Network", "Packet loss", p.LossPercent > 5 ? "critical" : "warn", $"{p.LossPercent:0.#}% of pings lost in the last minute.", new(),
                "Packet loss causes rubber-banding in games. Try a wired connection or move closer to the router; if loss continues on Ethernet, contact your ISP."));

        try
        {
            var sw = Stopwatch.StartNew();
            var addrs = await Dns.GetHostAddressesAsync("www.google.com", ct);
            sw.Stop();
            c.Add(new("Network", "DNS", sw.ElapsedMilliseconds > 300 ? "warn" : "ok", $"Name lookup took {sw.ElapsedMilliseconds} ms.", new() { $"www.google.com → {addrs.FirstOrDefault()}" },
                sw.ElapsedMilliseconds > 300 ? "Slow DNS: try flushing the DNS cache, or switch DNS to 1.1.1.1 / 8.8.8.8." : null, sw.ElapsedMilliseconds > 300 ? "flush_dns" : null));
        }
        catch (Exception ex) { c.Add(new("Network", "DNS", "critical", "Name lookups are failing: " + ex.Message, new(), "Flush DNS, then restart the router.", "flush_dns")); }

        if (n.Type == "Wi-Fi")
        {
            var w = Wifi();
            if (w.TryGetValue("Signal", out var sig) && int.TryParse(sig.TrimEnd('%'), out var s))
                c.Add(new("Network", "Wi-Fi signal", s < 50 ? "warn" : "ok", $"Signal {s}% on '{w.GetValueOrDefault("SSID")}', {w.GetValueOrDefault("Radio type")}, link {w.GetValueOrDefault("Receive rate (Mbps)")} Mbps.",
                    new() { $"Band {w.GetValueOrDefault("Band", "?")}, channel {w.GetValueOrDefault("Channel", "?")}" },
                    s < 50 ? "Weak Wi-Fi: move the router or PC, use 5/6 GHz, or run Ethernet/a mesh node near the PC." : null));
            else nc.Add("Wi-Fi signal (netsh gave no data)");
        }

        if (speedTest)
        {
            try
            {
                var (down, up) = await SpeedTest(ct);
                c.Add(new("Network", "Speed test", down < 25 ? "warn" : "ok", $"Download {down:0} Mbps, upload {up:0} Mbps (Cloudflare).", new()));
            }
            catch (Exception ex) { nc.Add("Speed test (" + ex.Message + ")"); }
        }
        else nc.Add("Bandwidth speed test (ask for it to run one)");
    }

    public static Dictionary<string, string> Wifi()
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var psi = new ProcessStartInfo("netsh", "wlan show interfaces") { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
            using var p = Process.Start(psi)!;
            foreach (var line in p.StandardOutput.ReadToEnd().Split('\n'))
            {
                var m = Regex.Match(line, @"^\s*([^:]+?)\s*:\s*(.+?)\s*$");
                if (m.Success) d.TryAdd(m.Groups[1].Value, m.Groups[2].Value);
            }
        }
        catch { }
        return d;
    }

    public static async Task<(double down, double up)> SpeedTest(CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        var sw = Stopwatch.StartNew();
        var bytes = await http.GetByteArrayAsync("https://speed.cloudflare.com/__down?bytes=25000000", ct);
        var down = bytes.Length * 8 / sw.Elapsed.TotalSeconds / 1e6;
        var payload = new byte[8_000_000];
        sw.Restart();
        using var r = await http.PostAsync("https://speed.cloudflare.com/__up", new ByteArrayContent(payload), ct);
        var up = payload.Length * 8 / sw.Elapsed.TotalSeconds / 1e6;
        return (Math.Round(down, 1), Math.Round(up, 1));
    }

    // ---------------- GAMING ----------------
    private void Gaming(List<Check> c, List<string> nc)
    {
        var hist = _tel.History.Last(120);
        var g = _games.Current;
        if (g == null)
        {
            c.Add(new("Gaming", "Bottleneck analysis", "info", "No game is running, so CPU/GPU bottlenecks can't be measured right now. Run diagnostics while playing for this part.", new()));
            nc.Add("In-game bottleneck analysis (no game running)");
        }
        else
        {
            var gpu = hist.Where(h => h.Gpu?.UsagePercent != null).Select(h => h.Gpu!.UsagePercent!.Value).DefaultIfEmpty(0).Average();
            var cpu = hist.Average(h => h.CpuPercent);
            string verdict = gpu > 95 ? "GPU-bound: the graphics card is the limit (normal for high settings)." :
                             gpu < 70 && cpu > 75 ? "CPU-bound: the processor can't feed the GPU fast enough." :
                             gpu < 60 ? "Neither CPU nor GPU is maxed: likely an FPS cap, V-Sync, or a single CPU thread limit." : "Balanced load.";
            c.Add(new("Gaming", $"Bottleneck in {g.Name}", "info", verdict, new() { $"GPU avg {gpu:0}%", $"CPU avg {cpu:0}% (all cores)", "Last 2 minutes" }));
        }
        var fps = _fps.PresentMonExe;
        c.Add(new("Gaming", "FPS monitoring", fps == null ? "warn" : "ok", fps == null ? "PresentMon isn't installed, so FPS, frame time and 1% lows can't be measured." : "PresentMon is available for frame-rate measurement.",
            new(), fps == null ? "Install Intel PresentMon (free, open source) to enable FPS stats." : null, fps == null ? "install_presentmon" : null));
        var vramHigh = hist.Count(h => h.Gpu?.VramPercent > 95);
        if (vramHigh > 10) c.Add(new("Gaming", "VRAM pressure", "warn", "VRAM was over 95% full for a while: expect stutter.", new() { $"{vramHigh} samples above 95%" }, "Lower texture quality."));
        var ramHigh = hist.Count(h => h.RamPercent > 90);
        if (ramHigh > 10) c.Add(new("Gaming", "Memory pressure", "warn", "System RAM was over 90% for a while.", new(), "Close background apps before playing."));
    }

    // ---------------- APPS / INTEGRATIONS ----------------
    private void Apps(List<Check> c, List<string> nc)
    {
        var hung = new List<string>();
        foreach (var p in Process.GetProcesses())
            using (p) { try { if (p.MainWindowHandle != IntPtr.Zero && !p.Responding) hung.Add(p.ProcessName); } catch { } }
        c.Add(new("Applications", "Not responding", hung.Count > 0 ? "warn" : "ok", hung.Count > 0 ? $"{hung.Count} app window(s) are not responding." : "All app windows are responding.", hung,
            hung.Count > 0 ? "Wait a moment, or close the frozen app." : null, hung.Count > 0 ? "close_hung_apps" : null));
        c.Add(new("Applications", "Top memory users", "info", "Biggest processes right now.", TopMem(8)));

        var notes = _notes.Unavailable;
        c.Add(new("Applications", "Notification integration", notes == null ? "ok" : "warn", notes == null ? "Reading Windows notifications." : "Can't read Windows notifications: " + notes, new()));
        c.Add(new("Applications", "Gemini", _cfg.HasSecret("geminiKey") ? "ok" : "warn", _cfg.HasSecret("geminiKey") ? "Gemini API key is set." : "No Gemini API key: the assistant can't answer.", new(), null, _cfg.HasSecret("geminiKey") ? null : "open_keys"));
        c.Add(new("Applications", "Spotify Web API", _cfg.HasSecret("spotifyRefresh") ? "ok" : "info", _cfg.HasSecret("spotifyRefresh") ? "Spotify account linked." : "Spotify account not linked (now-playing still works through Windows).", new(), null, _cfg.HasSecret("spotifyRefresh") ? null : "open_keys"));
    }

    // ---------------- FIXES (called by approved tools) ----------------
    public async Task<object> Fix(string id, CancellationToken ct)
    {
        string result;
        switch (id)
        {
            case "flush_dns":
                result = Run("ipconfig", "/flushdns");
                var sw = Stopwatch.StartNew();
                await Dns.GetHostAddressesAsync("www.google.com", ct);
                return new { fix = id, output = result.Trim(), verify = $"DNS lookup after flush: {sw.ElapsedMilliseconds} ms" };
            case "clear_temp_files":
                var before = FolderSize(Path.GetTempPath(), 200000).gb;
                int deleted = 0, skipped = 0;
                foreach (var f in SafeFiles(Path.GetTempPath(), 200000))
                {
                    try
                    {
                        var fi = new FileInfo(f);
                        if (fi.LastWriteTime > DateTime.Now.AddDays(-2)) { skipped++; continue; }
                        fi.Delete(); deleted++;
                    }
                    catch { skipped++; }
                }
                var after = FolderSize(Path.GetTempPath(), 200000).gb;
                return new { fix = id, deletedFiles = deleted, skippedInUseOrRecent = skipped, freedGb = Math.Round(before - after, 2), verify = $"Temp folder now {after:0.00} GB" };
            default: throw new ArgumentException("Unknown fix " + id);
        }
    }

    private static string Run(string exe, string args)
    {
        var psi = new ProcessStartInfo(exe, args) { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
        using var p = Process.Start(psi)!;
        var o = p.StandardOutput.ReadToEnd();
        p.WaitForExit(15000);
        return o;
    }

    private static DiagnosticReport? LoadLast()
    {
        try
        {
            var f = Directory.GetFiles(AppPaths.Reports, "diag-*.json").OrderByDescending(x => x).FirstOrDefault();
            return f == null ? null : JsonSerializer.Deserialize<DiagnosticReport>(File.ReadAllText(f), ConfigStore.Json);
        }
        catch { return null; }
    }
}


