using System.Diagnostics;
using System.Windows.Forms;
using Companion.Core;
using Companion.Integrations;
using Companion.Monitoring;

namespace Companion;

/// <summary>Watches readings and raises real alerts (persistent on the display until dismissed).</summary>
public sealed class Alerts(Telemetry tel, NotificationService notes, Hub hub) : BackgroundService
{
    private readonly Dictionary<string, DateTime> _last = new();
    private int _gpuHot;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        await Task.Delay(15000, ct);
        while (!ct.IsCancellationRequested)
        {
            var t = tel.Latest;
            _gpuHot = t.Gpu?.TempC >= 85 ? _gpuHot + 1 : 0;
            if (_gpuHot == 20) Raise("gpu-hot", TimeSpan.FromMinutes(30), "GPU running hot", $"{t.Gpu!.Name} has been at {t.Gpu.TempC:0}°C for 20 seconds.");
            foreach (var d in t.Disks)
                if (d.FreeGb < 15 || 100 - d.UsedPercent < 5)
                    Raise("disk-" + d.Name, TimeSpan.FromHours(12), $"Drive {d.Name} almost full", $"Only {d.FreeGb:0} GB free ({100 - d.UsedPercent:0.0}%).");
            if (t.RamPercent >= 95) Raise("ram", TimeSpan.FromMinutes(20), "Memory almost full", $"{t.RamUsedGb:0.0} of {t.RamTotalGb:0} GB in use.");
            if (t.Net.PacketLossPercent >= 10) Raise("loss", TimeSpan.FromMinutes(15), "Network packet loss", $"{t.Net.PacketLossPercent:0}% of pings lost in the last minute.");
            await Task.Delay(1000, ct);
        }
    }

    private void Raise(string key, TimeSpan every, string title, string body)
    {
        if (_last.TryGetValue(key, out var at) && DateTime.UtcNow - at < every) return;
        _last[key] = DateTime.UtcNow;
        notes.AddCompanionAlert(title, body);
        hub.Publish("alert", new { key, title, body, persistent = true });
        Log.Warn($"Alert: {title} — {body}");
    }
}

/// <summary>Opens the dashboard already paired, using a fresh one-time code.</summary>
public static class Launcher
{
    public static void OpenPaired(int port, Pairing pairing, string page)
    {
        var url = $"http://127.0.0.1:{port}/pair?code={pairing.NewCode()}&next={Uri.EscapeDataString(page)}";
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch (Exception ex) { Log.Warn("Couldn't open browser: " + ex.Message); }
    }

    /// <summary>Open the mini display as a borderless app window (Edge/Chrome --app), optionally on a given monitor.</summary>
    public static void OpenDisplayWindow(int port, Pairing pairing)
    {
        var url = $"http://127.0.0.1:{port}/pair?code={pairing.NewCode()}&next=%2Fdisplay%2F";
        var edge = new[] { @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe", @"C:\Program Files\Microsoft\Edge\Application\msedge.exe" }.FirstOrDefault(File.Exists);
        var chrome = new[] { @"C:\Program Files\Google\Chrome\Application\chrome.exe", @"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe" }.FirstOrDefault(File.Exists);
        var exe = chrome ?? edge;
        var profile = Path.Combine(AppPaths.Root, "display-browser-profile");
        if (exe != null) Process.Start(new ProcessStartInfo(exe, $"--app=\"{url}\" --user-data-dir=\"{profile}\" --window-size=960,320 --no-first-run --disable-features=Translate") { UseShellExecute = false });
        else OpenPaired(port, pairing, "/display/");
    }
}

/// <summary>System tray icon: open the app or display, show the pairing code, quit.</summary>
public static class Tray
{
    private static NotifyIcon? _icon;
    public static void Hide() { try { if (_icon != null) _icon.Visible = false; } catch { } }

    public static void Start(ConfigStore cfg, Pairing pairing, int port, Action quit)
    {
        var t = new Thread(() =>
        {
            Application.EnableVisualStyles();
            using var icon = new NotifyIcon
            {
                Icon = MakeIcon(), Visible = true, Text = cfg.Current.ProjectName.Length > 60 ? cfg.Current.ProjectName[..60] : cfg.Current.ProjectName,
                ContextMenuStrip = new ContextMenuStrip(),
            };
            icon.ContextMenuStrip.Items.Add("Open main app", null, (_, _) => Launcher.OpenPaired(port, pairing, "/app/"));
            icon.ContextMenuStrip.Items.Add("Open mini display window", null, (_, _) => Launcher.OpenDisplayWindow(port, pairing));
            icon.ContextMenuStrip.Items.Add("Show pairing code", null, (_, _) => MessageBox.Show($"Pairing code: {pairing.NewCode()}\n\nValid for 15 minutes, once.\nEnter it on the device you want to pair (mini display, phone, tablet).", cfg.Current.ProjectName));
            icon.ContextMenuStrip.Items.Add("Open data folder", null, (_, _) => Process.Start(new ProcessStartInfo("explorer.exe", $"\"{AppPaths.Root}\"") { UseShellExecute = true }));
            icon.ContextMenuStrip.Items.Add(new ToolStripSeparator());
            icon.ContextMenuStrip.Items.Add("Quit", null, (_, _) => { icon.Visible = false; Application.ExitThread(); quit(); });
            icon.DoubleClick += (_, _) => Launcher.OpenPaired(port, pairing, "/app/");
            _icon = icon;
            Application.Run();
        }) { IsBackground = true, Name = "Tray" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
    }

    private static Icon MakeIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using var bg = new SolidBrush(Color.FromArgb(20, 8, 10));
            g.FillEllipse(bg, 1, 1, 30, 30);
            using var pen = new Pen(Color.FromArgb(255, 51, 71), 2.5f);
            g.DrawEllipse(pen, 3, 3, 26, 26);
            var star = new[] { new PointF(16, 7), new PointF(18.6f, 13.4f), new PointF(25, 16), new PointF(18.6f, 18.6f), new PointF(16, 25), new PointF(13.4f, 18.6f), new PointF(7, 16), new PointF(13.4f, 13.4f) };
            using var red = new SolidBrush(Color.FromArgb(255, 51, 71));
            g.FillPolygon(red, star);
        }
        return Icon.FromHandle(bmp.GetHicon());
    }
}
