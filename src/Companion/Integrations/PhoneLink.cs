using System.Diagnostics;
using System.Net.NetworkInformation;
using Companion.Core;
using Companion.Monitoring;

namespace Companion.Integrations;

/// <summary>
/// The phone over USB (adb): its status, and its mobile data as internet for the PC through USB tethering.
/// Only fixed adb commands are ever run (status reads and the USB tethering function), never anything
/// built from user or AI text. Modes: off, backup (tether only while the PC's own internet is down), on.
/// </summary>
public sealed class PhoneLink : BackgroundService
{
    private readonly ConfigStore _cfg;
    private readonly Hub _hub;
    private readonly NetworkProbe _probe;
    private DateTimeOffset? _downSince, _wifiBackSince;
    private bool _autoOn, _ours;
    private DateTimeOffset _lastFail = DateTimeOffset.MinValue;

    private readonly Pairing _pairing;
    public PhoneLink(ConfigStore cfg, Hub hub, NetworkProbe probe, Pairing pairing) { _cfg = cfg; _hub = hub; _probe = probe; _pairing = pairing; }
    public const string AppPackage = "com.geminipc.deck";

    /// <summary>The deck app APK shipped next to the companion (built from /android), if present.</summary>
    public static string? ApkPath()
    {
        foreach (var f in new[] { Path.Combine(AppContext.BaseDirectory, "android", "GeminiDeck.apk"), Path.Combine(AppContext.BaseDirectory, @"..\..\..\..\..\android\build\GeminiDeck.apk") })
            if (File.Exists(f)) return Path.GetFullPath(f);
        return null;
    }

    public sealed record SetupStep(string Name, bool Ok, string Detail);

    /// <summary>One adb call: its output when it worked, or why it failed. Kept per call so parallel work can't mix results.</summary>
    private sealed record AdbOut(string Text, string? Error)
    {
        public bool Ok => Error == null;
        /// <summary>Worked and printed no "Error…" line (am start reports failure that way with exit code 0).</summary>
        public bool Clean => Error == null && !Text.Contains("Error", StringComparison.Ordinal);
        public string Why => Error ?? (string.IsNullOrWhiteSpace(Text) ? "no answer" : Text.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? "no answer");
        public static AdbOut Fail(string why) => new("", why);
    }

    /// <summary>
    /// One-click setup of a phone plugged in by USB: display link over the cable (no Wi-Fi or firewall needed),
    /// screen stays on while charging, landscape, the deck app installed (when the APK is available), and the
    /// display opened and paired. Every command is fixed; nothing comes from user or AI text.
    /// </summary>
    public async Task<List<SetupStep>> SetupPhone(bool installApp, string? apkOverride = null)
    {
        var steps = new List<SetupStep>();
        var st = await Refresh();
        if (!st.Connected) { steps.Add(new("Phone connected by USB", false, st.Problem ?? "Not connected")); return steps; }
        var s = $"-s {st.Serial}";
        steps.Add(new("Phone connected by USB", true, $"{st.Model} · Android {st.Android}"));
        var port = _cfg.Current.Server.Port;
        var rev = await Adb($"{s} reverse tcp:{port} tcp:{port}");
        steps.Add(new("Display link over the USB cable", rev.Ok, rev.Ok ? $"The phone reaches the PC at localhost:{port} through the cable" : "adb reverse failed: " + rev.Why));
        var awake = await Adb($"{s} shell settings put global stay_on_while_plugged_in 7");
        steps.Add(new("Screen stays on while charging", awake.Ok, awake.Ok ? "Android setting: Stay awake while plugged in" : "Couldn't change the setting: " + awake.Why));
        var r1 = await Adb($"{s} shell settings put system accelerometer_rotation 0");
        var r2 = await Adb($"{s} shell settings put system user_rotation 1");
        var rot = r1.Ok ? r2 : r1;
        steps.Add(new("Landscape, rotation locked", rot.Ok, rot.Ok ? "Auto-rotate off, turned sideways" : "Couldn't lock rotation: " + rot.Why));
        var hasApp = (await Adb($"{s} shell pm list packages {AppPackage}")).Text.Contains(AppPackage);
        var apk = apkOverride ?? ApkPath();
        if (installApp && apk != null)
        {
            var inst = await Adb($"{s} install -r \"{apk}\"", 180000);
            var installed = inst.Ok && inst.Text.Contains("Success");
            if (!installed && (inst.Text + " " + inst.Error).Contains("INSTALL_FAILED_UPDATE_INCOMPATIBLE"))
            {
                // The copy on the phone was signed with a different key: remove it, install this one fresh,
                // and the display is opened and paired again below.
                await Adb($"{s} uninstall {AppPackage}", 60000);
                inst = await Adb($"{s} install \"{apk}\"", 180000);
                installed = inst.Ok && inst.Text.Contains("Success");
            }
            hasApp = installed;
            steps.Add(new("Deck app installed", hasApp, hasApp ? "Gemini Deck app on the phone" : "Install failed: " + inst.Why));
        }
        else if (!hasApp) steps.Add(new("Deck app installed", false, apk == null ? "The APK isn't built yet, so the display opens in Chrome instead" : "Skipped"));
        var code = _pairing.NewCode();
        var url = $"http://localhost:{port}/pair?code={code}&next=/display/";
        AdbOut open;
        var browser = "Chrome";
        if (hasApp) open = await Adb($"{s} shell am start -n {AppPackage}/.MainActivity -d '{url}'");
        else
        {
            open = await Adb($"{s} shell am start -a android.intent.action.VIEW -d '{url}' com.android.chrome");
            if (!open.Clean)
            {
                browser = "the default browser";
                open = await Adb($"{s} shell am start -a android.intent.action.VIEW -d '{url}'");
            }
        }
        await Task.Delay(2500); // the browser can reset rotation as it opens; set it again
        await Adb($"{s} shell settings put system accelerometer_rotation 0"); await Adb($"{s} shell settings put system user_rotation 1");
        var opened = open.Clean;
        string openDetail;
        if (!opened) openDetail = "Couldn't open the display: " + open.Why;
        else if (hasApp) openDetail = "Opened in the Gemini Deck app";
        else if (browser == "Chrome") openDetail = "Opened in Chrome. Use ⋮ → Add to Home screen for an icon.";
        else openDetail = "Opened in the default browser. Add it to the home screen for an icon.";
        steps.Add(new("Display opened and paired", opened, openDetail));
        _cfg.Update(c => c.Phone.UsbDisplay = true);
        Log.Info("Phone set up over USB: " + string.Join(", ", steps.Select(x => x.Name + "=" + x.Ok)));
        return steps;
    }

    /// <summary>The versionName that the installed Gemini Deck app reports on the USB phone, or null.</summary>
    public async Task<string?> InstalledAppVersion()
    {
        var st = Latest;
        if (!st.Connected || st.Serial == null) return null;
        var o = await Adb($"-s {st.Serial} shell dumpsys package {AppPackage}");
        var m = System.Text.RegularExpressions.Regex.Match(o.Text, @"versionName=(\S+)");
        return m.Success ? m.Groups[1].Value : null;
    }

    private DateTimeOffset _reverseAt, _deckCheckAt, _deckRelaunchAt;
    private bool _deckMissing;
    /// <summary>adb reverse is lost when the cable is replugged; put it back.</summary>
    private async Task KeepReverse(Status st)
    {
        if (!_cfg.Current.Phone.UsbDisplay || (DateTimeOffset.Now - _reverseAt).TotalSeconds < 15) return;
        _reverseAt = DateTimeOffset.Now;
        var port = _cfg.Current.Server.Port;
        var list = (await Adb($"-s {st.Serial} reverse --list")).Text;
        if (!list.Contains($"tcp:{port}")) await Adb($"-s {st.Serial} reverse tcp:{port} tcp:{port}");
    }

    /// <summary>
    /// Auto-relaunch watch for the phone display: when the phone was set up over USB and the Gemini Deck
    /// app is not running (for example after a crash), open it again. Checks every 10 s and waits 30 s
    /// between reopen tries, so a fast crash loop cannot flood adb. Settings stay the same.
    /// </summary>
    private async Task KeepDeckApp(Status st)
    {
        if (!_cfg.Current.Phone.UsbDisplay || st.Serial == null) return;
        if ((DateTimeOffset.Now - _deckCheckAt).TotalSeconds < 10) return;
        _deckCheckAt = DateTimeOffset.Now;
        var pid = (await Adb($"-s {st.Serial} shell pidof {AppPackage} || echo none")).Text.Trim();
        if (pid.Length > 0 && pid != "none") { _deckMissing = false; return; }
        if ((DateTimeOffset.Now - _deckRelaunchAt).TotalSeconds < 30) return;
        _deckRelaunchAt = DateTimeOffset.Now;
        var installed = (await Adb($"-s {st.Serial} shell pm list packages {AppPackage}")).Text.Contains(AppPackage);
        if (!installed)
        {
            if (!_deckMissing) Log.Info("USB display watch: the Gemini Deck app is not installed on the phone, so it cannot be reopened");
            _deckMissing = true;
            return;
        }
        _deckMissing = false;
        var port = _cfg.Current.Server.Port;
        var url = $"http://localhost:{port}/display/";
        var open = await Adb($"-s {st.Serial} shell am start -n {AppPackage}/.MainActivity -d '{url}'");
        if (open.Clean)
        {
            Log.Info("Deck display was closed; opened it again on the phone");
            await Task.Delay(2000); // the app can reset rotation as it opens; set it again
            await Adb($"-s {st.Serial} shell settings put system accelerometer_rotation 0");
            await Adb($"-s {st.Serial} shell settings put system user_rotation 1");
        }
        else Log.Warn("Could not reopen the Deck display on the phone: " + open.Why);
    }

    public sealed record Status(bool AdbFound, string? AdbPath, bool Connected, string? Serial, string? Model, string? Android, int? Battery, bool Charging,
        string? Carrier, string? NetworkType, bool Tethering, string? TetherAdapter, bool TetherHasInternet, string Mode, bool AutoOn, string? Problem, string? LastAction);
    public Status Latest { get; private set; } = new(false, null, false, null, null, null, null, false, null, null, false, null, false, "off", false, "Starting", null);
    private string? _lastAction;
    private int _adbCrashes; private DateTimeOffset _adbPauseUntil;
    private DateTimeOffset _detailsAt; private (int? level, bool charging, string? carrier, string? ntype, string funcs) _details;
    private string? _model, _android, _serialCached, _pickLogged;

    /// <summary>One line of "adb devices -l": serial, state (device, unauthorized, …) and the model reported in the list.</summary>
    private sealed record UsbDev(string Serial, string State, string Model);
    private static bool IsMotorola(string model) => model.Contains("moto", StringComparison.OrdinalIgnoreCase);
    private static bool IsHeadset(string model) => new[] { "quest", "oculus", "pico", "vive", "meta" }.Any(h => model.Contains(h, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Reads "adb devices -l" and returns the whole list. The model comes from the list itself, so it is known
    /// even when the phone is unauthorized and cannot answer shell commands yet.
    /// </summary>
    private static List<UsbDev> ParseDevices(string text)
    {
        var list = new List<UsbDev>();
        foreach (var raw in text.Split('\n').Skip(1))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;
            var model = parts.Skip(2).FirstOrDefault(p => p.StartsWith("model:", StringComparison.Ordinal))?[@"model:".Length..].Replace('_', ' ') ?? "";
            list.Add(new(parts[0], parts[1], model));
        }
        return list;
    }

    public string? AdbExe
    {
        get
        {
            var p = _cfg.Current.Phone.AdbPath;
            if (!string.IsNullOrWhiteSpace(p) && File.Exists(p)) return p;
            foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
                try { var f = Path.Combine(dir.Trim(), "adb.exe"); if (dir.Length > 0 && File.Exists(f)) return f; } catch { }
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var sdk = Path.Combine(local, @"Android\Sdk\platform-tools\adb.exe");
            if (File.Exists(sdk)) return sdk;
            var winget = Path.Combine(local, @"Microsoft\WinGet\Packages");
            try { if (Directory.Exists(winget)) return Directory.EnumerateFiles(winget, "adb.exe", SearchOption.AllDirectories).FirstOrDefault(); } catch { }
            return null;
        }
    }

    private async Task<AdbOut> Adb(string args, int timeoutMs = 6000)
    {
        var exe = AdbExe; if (exe == null) return AdbOut.Fail("adb is not installed");
        // If adb keeps crashing (it did ~600 times an hour on one bad night), stop launching it for a while
        // instead of crashing again every few seconds: 15 s, 30 s, 1 min … up to 10 min.
        if (DateTimeOffset.Now < _adbPauseUntil) return AdbOut.Fail("adb is paused after repeated crashes");
        try
        {
            using var p = Process.Start(new ProcessStartInfo(exe, args) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true })!;
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch { } return AdbOut.Fail("adb timed out"); }
            if (p.ExitCode < 0 || (uint)p.ExitCode >= 0xC0000000)
            {
                _adbCrashes++;
                var wait = TimeSpan.FromSeconds(Math.Min(600, 15 * Math.Pow(2, Math.Min(6, _adbCrashes - 1))));
                _adbPauseUntil = DateTimeOffset.Now + wait;
                var crash = $"adb crashed (0x{(uint)p.ExitCode:X8})";
                Log.Warn($"{crash}; pausing phone checks for {wait.TotalSeconds:0} s");
                return AdbOut.Fail(crash);
            }
            _adbCrashes = 0;
            var outText = (await outTask).Trim();
            var errText = (await errTask).Trim();
            if (p.ExitCode != 0)
            {
                var why = (errText.Length > 0 ? errText : outText).Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? $"adb exited with code {p.ExitCode}";
                Log.Warn($"adb {args} failed: {why}");
                return AdbOut.Fail(why);
            }
            return new AdbOut(outText, null);
        }
        catch (Exception ex) { return AdbOut.Fail(ex.Message); }
    }

    /// <summary>The PC-side network adapter that the phone's USB tethering creates, when it is up.</summary>
    public static NetworkInterface? TetherInterface() => NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n =>
        n.OperationalStatus == OperationalStatus.Up &&
        (n.Description.Contains("Remote NDIS", StringComparison.OrdinalIgnoreCase) || n.Description.Contains("UsbNcm", StringComparison.OrdinalIgnoreCase) || n.Description.Contains("NCM", StringComparison.Ordinal)));

    public async Task<string> SetTether(bool on, string why)
    {
        var st = await Refresh();
        if (!st.Connected) return "The phone isn't connected over USB with USB debugging allowed, so I can't switch its internet.";
        if (on == st.Tethering) return on ? "Phone internet is already on." : "Phone internet is already off.";
        await Adb($"-s {st.Serial} shell svc usb setFunctions {(on ? "rndis" : "")}".TrimEnd());
        _detailsAt = default; // re-read USB mode on the next pass
        _lastAction = $"{DateTimeOffset.Now:t} {(on ? "turned on" : "turned off")} ({why})";
        Log.Info("Phone internet " + (on ? "on" : "off") + ": " + why);
        for (var i = 0; i < 12; i++)
        {
            await Task.Delay(1000);
            if ((TetherInterface() != null) == on) break;
        }
        var after = await Refresh();
        _ours = on && after.Tethering;
        if (on && !after.Tethering) _lastFail = DateTimeOffset.Now;
        if (on && !after.Tethering) return "I asked the phone to share its internet over USB, but no tethering connection appeared on the PC. Your carrier may block tethering, or the phone may need you to allow it.";
        return on ? "Phone internet is on: the PC can now use the phone's mobile data over USB." : "Phone internet is off.";
    }

    public async Task<Status> Refresh()
    {
        var mode = _cfg.Current.Phone.TetherMode;
        var exe = AdbExe;
        var tif = TetherInterface();
        var tetherNet = tif != null && tif.GetIPProperties().GatewayAddresses.Any();
        if (exe == null)
            return Latest = new(false, null, false, null, null, null, null, false, null, null, tif != null, tif?.Name, tetherNet, mode, _autoOn,
                "adb (Android platform tools) is not installed, so the PC can't talk to the phone over USB.", _lastAction);
        var devices = ParseDevices((await Adb("devices -l")).Text);
        var online = devices.Where(d => d.State == "device").ToList();
        // Pick the phone, never a VR headset: a connected Motorola phone first, then any other non-headset device.
        var picksPhone = online.FirstOrDefault(d => IsMotorola(d.Model)) ?? online.FirstOrDefault(d => !IsHeadset(d.Model));
        if (picksPhone == null)
        {
            string problem;
            if (devices.Any(d => d.State == "unauthorized" && !IsHeadset(d.Model)))
                problem = "The phone is asking to allow USB debugging. Unlock it and tap Allow.";
            else if (online.Any(d => IsHeadset(d.Model)))
                problem = "Only a VR headset is connected over USB. Connect an Android phone with USB debugging on.";
            else if (devices.Any(d => d.State == "unauthorized"))
                problem = "The phone is asking to allow USB debugging. Unlock it and tap Allow.";
            else
                problem = "No phone connected over USB (or USB debugging is off).";
            return Latest = new(true, exe, false, null, null, null, null, false, null, null, tif != null, tif?.Name, tetherNet, mode, _autoOn, problem, _lastAction);
        }
        var serial = picksPhone.Serial;
        if (online.Count > 1 || devices.Count > 1)
        {
            var pickKey = serial + "|" + string.Join(",", devices.Select(d => d.Serial + ":" + d.State));
            if (pickKey != _pickLogged)
            {
                _pickLogged = pickKey;
                Log.Info($"Several USB devices connected; using {serial} ({picksPhone.Model.Replace("  ", " ").Trim()}) for the phone");
            }
        }
        if (serial != _serialCached) { _serialCached = serial; _model = (await Adb($"-s {serial} shell getprop ro.product.model")).Text; _android = (await Adb($"-s {serial} shell getprop ro.build.version.release")).Text; _detailsAt = default; }
        // Battery, carrier and USB mode change slowly: read them every 30 s (and right after we change tethering),
        // not on every 5 s pass, so adb is started far less often.
        if ((DateTimeOffset.Now - _detailsAt).TotalSeconds >= 30)
        {
            _detailsAt = DateTimeOffset.Now;
            var batt = (await Adb($"-s {serial} shell dumpsys battery")).Text;
            int? lvl = int.TryParse(batt.Split('\n').FirstOrDefault(l => l.Trim().StartsWith("level:"))?.Split(':')[1].Trim(), out var lv) ? lv : null;
            _details = (lvl, batt.Contains("AC powered: true") || batt.Contains("USB powered: true"),
                (await Adb($"-s {serial} shell getprop gsm.operator.alpha")).Text.Split(',').FirstOrDefault(x => x.Length > 0),
                (await Adb($"-s {serial} shell getprop gsm.network.type")).Text.Split(',').FirstOrDefault(x => x.Length > 0 && x != "Unknown"),
                (await Adb($"-s {serial} shell svc usb getFunctions")).Text);
        }
        var (level, charging, carrier, ntype, funcs) = _details;
        var tethering = tif != null || funcs.Contains("rndis") || funcs.Contains("ncm");
        return Latest = new(true, exe, true, serial, _model, _android, level, charging, carrier, ntype, tethering, tif?.Name, tetherNet, mode, _autoOn, null, _lastAction);
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        await Task.Delay(3000, ct);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var st = await Refresh();
                var mode = _cfg.Current.Phone.TetherMode;
                if (st.Connected)
                {
                    await KeepReverse(st);
                    await KeepDeckApp(st);
                    var mayRetry = (DateTimeOffset.Now - _lastFail).TotalMinutes >= 2;
                    if (mode == "on" && !st.Tethering && mayRetry) await SetTether(true, "always on");
                    else if (mode == "off" && st.Tethering && _ours) { _autoOn = false; await SetTether(false, "mode set to off"); }
                    else if (mode == "backup" && (st.Tethering || mayRetry)) await Backup(st);
                }
                _hub.Publish("phone", Latest);
            }
            catch (Exception ex) { Log.Warn("Phone link: " + ex.Message); }
            try { await Task.Delay(5000, ct); } catch { }
        }
    }

    private async Task Backup(Status st)
    {
        var p = _cfg.Current.Phone;
        if (!st.Tethering)
        {
            // PC's own internet down long enough → turn the phone on.
            if (!_probe.Latest.Internet) { _downSince ??= DateTimeOffset.Now; if ((DateTimeOffset.Now - _downSince.Value).TotalSeconds >= p.BackupAfterSec) { _autoOn = true; _downSince = null; await SetTether(true, "backup: PC internet down"); } }
            else _downSince = null;
            return;
        }
        if (!_autoOn) return; // turned on by hand: leave it
        // Tethered by backup: turn off once the PC's own (non-phone) connection is back and healthy for a while.
        if (await OwnConnectionHealthy()) { _wifiBackSince ??= DateTimeOffset.Now; if ((DateTimeOffset.Now - _wifiBackSince.Value).TotalSeconds >= p.RestoreAfterSec) { _autoOn = false; _wifiBackSince = null; await SetTether(false, "backup: PC internet back"); } }
        else _wifiBackSince = null;
    }

    private static async Task<bool> OwnConnectionHealthy()
    {
        var own = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType is NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.Ethernet
            && !n.Description.Contains("Remote NDIS", StringComparison.OrdinalIgnoreCase) && !n.Description.Contains("NCM") && n.GetIPProperties().GatewayAddresses.Any(g => g.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork));
        var gw = own?.GetIPProperties().GatewayAddresses.FirstOrDefault(g => g.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)?.Address;
        if (gw == null) return false;
        try { using var ping = new Ping(); var r = await ping.SendPingAsync(gw, 1000); return r.Status == IPStatus.Success; } catch { return false; }
    }
}
