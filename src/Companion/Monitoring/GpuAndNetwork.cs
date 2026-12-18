using System.Diagnostics;
using System.Net.NetworkInformation;
using Companion.Core;

namespace Companion.Monitoring;

public sealed record GpuReading
{
    public string Name { get; init; } = "";
    public string Driver { get; init; } = "";
    public double? UsagePercent { get; init; }
    public double? TempC { get; init; }
    public double? ClockMhz { get; init; }
    public double? MemClockMhz { get; init; }
    public double? VramUsedMb { get; init; }
    public double? VramTotalMb { get; init; }
    public double? VramPercent => VramUsedMb is { } u && VramTotalMb is > 0 ? Math.Round(100 * u / VramTotalMb.Value, 1) : null;
    public double? PowerW { get; init; }
    public double? FanPercent { get; init; }
}

/// <summary>
/// Reads the NVIDIA GPU through nvidia-smi (installed with the driver) in loop mode, so it is one
/// long-lived process, not a new process every second. Restarts it if it exits.
/// </summary>
public sealed class GpuMonitor : BackgroundService
{
    public GpuReading? Latest { get; private set; }
    public string? Unavailable { get; private set; }
    private const string Fields = "name,driver_version,utilization.gpu,temperature.gpu,clocks.gr,clocks.mem,memory.used,memory.total,power.draw,fan.speed";

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var psi = new ProcessStartInfo("nvidia-smi", $"--query-gpu={Fields} --format=csv,noheader,nounits -lms 1000")
                { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
                using var p = Process.Start(psi)!;
                using var reg = ct.Register(() => { try { p.Kill(); } catch { } });
                Unavailable = null;
                while (await p.StandardOutput.ReadLineAsync(ct) is { } line)
                {
                    var f = line.Split(',').Select(s => s.Trim()).ToArray();
                    if (f.Length < 10) continue;
                    Latest = new GpuReading
                    {
                        Name = f[0], Driver = f[1], UsagePercent = N(f[2]), TempC = N(f[3]), ClockMhz = N(f[4]), MemClockMhz = N(f[5]),
                        VramUsedMb = N(f[6]), VramTotalMb = N(f[7]), PowerW = N(f[8]), FanPercent = N(f[9]),
                    };
                }
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex)
            {
                Unavailable = "nvidia-smi not available: " + ex.Message;
                Latest = null;
                Log.Warn(Unavailable);
            }
            await Task.Delay(10_000, ct);
        }
    }

    private static double? N(string s) => double.TryParse(s, System.Globalization.NumberStyles.Float, Inv.C, out var v) ? v : null;
}

/// <summary>Pings the internet (1.1.1.1 and 8.8.8.8) and the router every 2 s to measure latency, jitter and loss.</summary>
public sealed class NetworkProbe : BackgroundService
{
    public sealed record Result(double? PingMs, double? GatewayMs, double? JitterMs, double? LossPercent, bool Internet, string Stability);
    public Result Latest { get; private set; } = new(null, null, null, null, false, "unknown");
    private readonly Queue<double?> _window = new(); // last 30 internet pings, null = lost
    private static readonly string[] Targets = { "1.1.1.1", "8.8.8.8" };

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var ping = new Ping();
        int i = 0;
        while (!ct.IsCancellationRequested)
        {
            double? ms = null, gw = null;
            try
            {
                var r = await ping.SendPingAsync(Targets[i++ % 2], 1500);
                if (r.Status == IPStatus.Success) ms = r.RoundtripTime;
            }
            catch { }
            try
            {
                var g = Gateway();
                if (g != null) { var r = await ping.SendPingAsync(g, 1000); if (r.Status == IPStatus.Success) gw = r.RoundtripTime; }
            }
            catch { }

            _window.Enqueue(ms);
            while (_window.Count > 30) _window.Dequeue();
            var ok = _window.Where(x => x.HasValue).Select(x => x!.Value).ToList();
            double? loss = _window.Count >= 5 ? Math.Round(100.0 * (_window.Count - ok.Count) / _window.Count, 1) : null;
            double? jitter = ok.Count >= 3 ? Math.Round(ok.Zip(ok.Skip(1), (a, b) => Math.Abs(a - b)).Average(), 1) : null;
            var stability = loss == null ? "measuring" : loss > 5 || jitter > 30 ? "unstable" : loss > 0 || jitter > 12 ? "fair" : "stable";
            Latest = new Result(ms, gw, jitter, loss, ms != null || ok.Count > 0, stability);
            await Task.Delay(2000, ct);
        }
    }

    public static string? Gateway() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up)
            .SelectMany(n => n.GetIPProperties().GatewayAddresses)
            .Select(g => g.Address)
            .FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !a.ToString().StartsWith("0."))
            ?.ToString();
}
