using System.Diagnostics;
using System.Globalization;
using System.Net.NetworkInformation;
using Companion.Core;
using Companion.Games;
using Companion.Win;
using Microsoft.Win32;

namespace Companion.Monitoring;

/// <summary>One reading of the PC. Null means "not measurable on this PC right now", never a guess.</summary>
public sealed record TelemetrySnapshot
{
    public DateTimeOffset Time { get; init; }
    public string Machine { get; init; } = Environment.MachineName;
    public double CpuPercent { get; init; }
    public double? CpuClockGhz { get; init; }
    public double? CpuTempC { get; init; }
    public string? CpuTempSource { get; init; }
    public string CpuName { get; init; } = "";
    public GpuReading? Gpu { get; init; }
    public double RamPercent { get; init; }
    public double RamUsedGb { get; init; }
    public double RamTotalGb { get; init; }
    public double RamAvailableGb { get; init; }
    public List<DiskReading> Disks { get; init; } = new();
    public NetReading Net { get; init; } = new();
    public long UptimeSec { get; init; }
    public string ForegroundApp { get; init; } = "";
    public string ForegroundTitle { get; init; } = "";
    public long UserIdleSec { get; init; }
    public string Mode { get; init; } = "desktop"; // gaming | recording | idle | desktop
    public List<string> Recording { get; init; } = new();
}

public sealed record DiskReading(string Name, string Label, double TotalGb, double FreeGb, double UsedPercent);

public sealed record NetReading
{
    public bool Connected { get; init; }
    public string Adapter { get; init; } = "";
    public string Type { get; init; } = "";
    public double DownMbps { get; init; }
    public double UpMbps { get; init; }
    public double? PingMs { get; init; }
    public double? GatewayPingMs { get; init; }
    public double? JitterMs { get; init; }
    public double? PacketLossPercent { get; init; }
    public bool Internet { get; init; }
    public string Stability { get; init; } = "unknown";
    public string? Ssid { get; init; }
    public int? SignalPercent { get; init; }
    public string Via { get; init; } = "";          // Wi-Fi | Ethernet | Phone (USB) | …: the adapter Windows routes internet traffic through
    public bool PhoneTether { get; init; }
}

/// <summary>Samples the PC once a second with cheap Win32 calls; slower things (disks) less often.</summary>
public sealed class Telemetry : BackgroundService
{
    private readonly Hub _hub;
    private readonly GpuMonitor _gpu;
    private readonly NetworkProbe _probe;
    private readonly ProcessSnapshot _procs;
    private readonly Func<bool> _isGaming;
    public TelemetrySnapshot Latest { get; private set; } = new();
    public readonly RingHistory History = new(600);

    private PerformanceCounter? _perf;     // % Processor Performance -> live clock
    private readonly List<PerformanceCounter> _thermal = new();
    private readonly double _baseMhz;
    private readonly string _cpuName;
    private List<DiskReading> _disks = new();
    private DateTime _disksAt = DateTime.MinValue;
    private (long rx, long tx, DateTime at) _lastNet;

    private static readonly string[] Recorders = { "obs64", "obs32", "Medal", "MedalEncoder", "NVIDIA Share", "GameBar", "Streamlabs OBS" };

    public Telemetry(Hub hub, GpuMonitor gpu, NetworkProbe probe, ProcessSnapshot procs, GameTracker games)
    {
        _hub = hub; _gpu = gpu; _probe = probe; _procs = procs;
        _isGaming = () => games.Current != null;
        using var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
        _baseMhz = Convert.ToDouble(k?.GetValue("~MHz") ?? 0);
        _cpuName = (k?.GetValue("ProcessorNameString") as string ?? "CPU").Trim();
        try { _perf = new PerformanceCounter("Processor Information", "% Processor Performance", "_Total", true); _perf.NextValue(); }
        catch (Exception ex) { Log.Warn("CPU clock counter unavailable: " + ex.Message); }
        try
        {
            var cat = new PerformanceCounterCategory("Thermal Zone Information");
            foreach (var inst in cat.GetInstanceNames())
            {
                var c = new PerformanceCounter("Thermal Zone Information", "Temperature", inst, true);
                c.NextValue();
                _thermal.Add(c);
            }
        }
        catch { /* no ACPI thermal zones exposed */ }
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var last = Native.CpuTimes();
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(ct))
        {
            try
            {
                var now = Native.CpuTimes();
                var dt = now.total - last.total;
                var cpu = dt > 0 ? Math.Clamp(100.0 * (dt - (now.idle - last.idle)) / dt, 0, 100) : 0;
                last = now;
                Latest = Sample(cpu);
                History.Add(Latest);
                _hub.Publish("telemetry", Latest);
            }
            catch (Exception ex) { Log.Error("Telemetry sample failed", ex); }
        }
    }

    private TelemetrySnapshot Sample(double cpu)
    {
        var mem = Native.Memory();
        double gb(ulong b) => Math.Round(b / 1073741824.0, 1);

        double? clock = null;
        if (_perf != null && _baseMhz > 0)
            try { clock = Math.Round(_baseMhz * _perf.NextValue() / 100 / 1000, 2); } catch { }

        // ACPI thermal zones are motherboard sensors, not the CPU package sensor. We label them honestly.
        double? temp = null;
        foreach (var t in _thermal)
            try { var k = t.NextValue(); if (k > 200) temp = Math.Max(temp ?? 0, Math.Round(k - 273.15, 1)); } catch { }

        if ((DateTime.UtcNow - _disksAt).TotalSeconds > 15)
        {
            _disks = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady && d.TotalSize > 4L * 1073741824).Select(d =>
                new DiskReading(d.Name.TrimEnd('\\'), d.VolumeLabel, Math.Round(d.TotalSize / 1073741824.0, 1),
                    Math.Round(d.AvailableFreeSpace / 1073741824.0, 1),
                    Math.Round(100.0 * (d.TotalSize - d.TotalFreeSpace) / d.TotalSize, 1))).ToList();
            _disksAt = DateTime.UtcNow;
        }

        var (fpid, ftitle) = Native.Foreground();
        string fapp = "";
        if (fpid > 0) { var p = _procs.Get(fpid); fapp = p?.Name ?? ""; }
        var idle = (long)Native.IdleTime().TotalSeconds;
        var recording = _procs.All.Where(p => Recorders.Contains(p.Name, StringComparer.OrdinalIgnoreCase)).Select(p => p.Name).Distinct().ToList();
        var mode = _isGaming() ? "gaming" : idle > 300 ? "idle" : "desktop";

        return new TelemetrySnapshot
        {
            Time = DateTimeOffset.Now,
            CpuPercent = Math.Round(cpu, 1),
            CpuClockGhz = clock,
            CpuTempC = temp,
            CpuTempSource = temp == null ? null : "ACPI thermal zone",
            CpuName = _cpuName,
            Gpu = _gpu.Latest,
            RamPercent = mem.dwMemoryLoad,
            RamTotalGb = gb(mem.ullTotalPhys),
            RamAvailableGb = gb(mem.ullAvailPhys),
            RamUsedGb = gb(mem.ullTotalPhys - mem.ullAvailPhys),
            Disks = _disks,
            Net = SampleNet(),
            UptimeSec = Environment.TickCount64 / 1000,
            ForegroundApp = fapp,
            ForegroundTitle = ftitle.Length > 120 ? ftitle[..120] : ftitle,
            UserIdleSec = idle,
            Mode = mode,
            Recording = recording,
        };
    }

    private DateTime _wifiAt; private string? _ssid; private int? _signal;
    private static (string?, int?) ReadWifi()
    {
        try
        {
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("netsh", "wlan show interfaces") { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true })!;
            var o = p.StandardOutput.ReadToEnd(); p.WaitForExit(3000);
            string? V(string k) => o.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith(k + " ") || l.StartsWith(k + ":"))?.Split(':', 2)[1].Trim();
            if (V("State") is not "connected") return (null, null);
            return (V("SSID"), int.TryParse(V("Signal")?.TrimEnd('%'), out var sig) ? sig : null);
        }
        catch { return (null, null); }
    }

    [System.Runtime.InteropServices.DllImport("iphlpapi.dll")] private static extern int GetBestInterface(uint dest, out uint index);
    /// <summary>The adapter Windows actually sends internet traffic through (route to 1.1.1.1).</summary>
    private static NetworkInterface? RouteInterface()
    {
        try
        {
            if (GetBestInterface(BitConverter.ToUInt32(new byte[] { 1, 1, 1, 1 }, 0), out var idx) != 0) return null;
            return NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n => { try { return n.GetIPProperties().GetIPv4Properties()?.Index == idx; } catch { return false; } });
        }
        catch { return null; }
    }

    private NetReading SampleNet()
    {
        NetworkInterface? best = null;
        long rx = 0, tx = 0;
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            var props = ni.GetIPProperties();
            if (props.GatewayAddresses.Count == 0) continue;
            var s = ni.GetIPStatistics();
            rx += s.BytesReceived; tx += s.BytesSent;
            best ??= ni;
        }
        var now = DateTime.UtcNow;
        double down = 0, up = 0;
        if (_lastNet.at != default)
        {
            var secs = (now - _lastNet.at).TotalSeconds;
            if (secs > 0 && rx >= _lastNet.rx && tx >= _lastNet.tx)
            {
                down = (rx - _lastNet.rx) * 8 / secs / 1_000_000;
                up = (tx - _lastNet.tx) * 8 / secs / 1_000_000;
            }
        }
        _lastNet = (rx, tx, now);
        var p = _probe.Latest;
        if ((now - _wifiAt).TotalSeconds > 10) { _wifiAt = now; (_ssid, _signal) = ReadWifi(); }
        var route = RouteInterface() ?? best;
        var phone = route != null && (route.Description.Contains("Remote NDIS", StringComparison.OrdinalIgnoreCase) || route.Description.Contains("NCM", StringComparison.Ordinal));
        return new NetReading
        {
            Ssid = _ssid, SignalPercent = _signal, PhoneTether = phone,
            Via = phone ? "Phone (USB)" : route?.NetworkInterfaceType switch { NetworkInterfaceType.Wireless80211 => "Wi-Fi", NetworkInterfaceType.Ethernet => "Ethernet", null => "", var t => t.ToString()! },
            Connected = best != null,
            Adapter = best?.Name ?? "",
            Type = best?.NetworkInterfaceType switch { NetworkInterfaceType.Wireless80211 => "Wi-Fi", NetworkInterfaceType.Ethernet => "Ethernet", null => "", var t => t.ToString()! },
            DownMbps = Math.Round(down, 2),
            UpMbps = Math.Round(up, 2),
            PingMs = p.PingMs,
            GatewayPingMs = p.GatewayMs,
            JitterMs = p.JitterMs,
            PacketLossPercent = p.LossPercent,
            Internet = p.Internet,
            Stability = p.Stability,
        };
    }
}

/// <summary>Short rolling history for graphs in the expanded panels and main app.</summary>
public sealed class RingHistory(int capacity)
{
    private readonly Queue<TelemetrySnapshot> _q = new();
    private readonly object _l = new();
    public void Add(TelemetrySnapshot s) { lock (_l) { _q.Enqueue(s); while (_q.Count > capacity) _q.Dequeue(); } }
    public List<TelemetrySnapshot> Last(int n) { lock (_l) return _q.Skip(Math.Max(0, _q.Count - n)).ToList(); }
}

/// <summary>Cached process list, refreshed every 3 s, shared by game detection, telemetry and tools.</summary>
public sealed class ProcessSnapshot : BackgroundService
{
    public sealed record Proc(int Id, string Name, string? Path, long WorkingSetMb, DateTime? Started);
    private Dictionary<int, Proc> _byId = new();
    public IReadOnlyCollection<Proc> All => _byId.Values;
    public Proc? Get(int pid) => _byId.GetValueOrDefault(pid);
    public event Action? Refreshed;
    private readonly Dictionary<int, string?> _pathCache = new();

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { Refresh(); } catch (Exception ex) { Log.Error("Process scan failed", ex); }
            await Task.Delay(3000, ct);
        }
    }

    public void Refresh()
    {
        var next = new Dictionary<int, Proc>();
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                try
                {
                    if (!_pathCache.TryGetValue(p.Id, out var path)) { path = Native.ImagePath(p.Id); _pathCache[p.Id] = path; }
                    DateTime? start = null;
                    try { start = p.StartTime; } catch { }
                    next[p.Id] = new Proc(p.Id, p.ProcessName, path, p.WorkingSet64 / 1048576, start);
                }
                catch { }
            }
        }
        foreach (var dead in _pathCache.Keys.Where(k => !next.ContainsKey(k)).ToList()) _pathCache.Remove(dead);
        _byId = next;
        Refreshed?.Invoke();
    }
}

internal static class Inv { public static readonly CultureInfo C = CultureInfo.InvariantCulture; }


