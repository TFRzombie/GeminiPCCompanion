using System.Diagnostics;
using System.Runtime.InteropServices;
using Companion.Core;
using Companion.Games;

namespace Companion.Diagnostics;

/// <summary>
/// One-click fixes for diagnostic findings. Every fix is a fixed, known action (never generated text).
///  auto    = safe and reversible enough to run from "Auto-fix all" (install a free tool per-user, delete old temp files)
///  confirm = only when the user presses that fix and confirms (restart, empty Recycle Bin, force-close)
///  link    = opens the right page or Windows tool; nothing changes by itself
/// </summary>
public sealed class Fixes
{
    public sealed record FixInfo(string Id, string Label, string Kind, string Explain, bool NeedsAdmin = false, string? Url = null);

    public static readonly Dictionary<string, FixInfo> Catalog = new FixInfo[]
    {
        new("install_presentmon", "Install PresentMon", "auto", "Installs Intel PresentMon (free, open source) for your user with winget. No admin needed. Enables FPS, frame time and 1% lows."),
        new("clear_temp_files", "Clear temp files", "auto", "Deletes temp files older than 2 days. Files in use are skipped."),
        new("free_space", "Free up space on C:", "auto", "Clears old temp files and reports what else is taking space. Emptying the Recycle Bin is a separate button because it can't be undone."),
        new("empty_recycle_bin", "Empty Recycle Bin", "confirm", "Permanently deletes everything in the Recycle Bin on all drives. This can't be undone."),
        new("restart_pc", "Restart in 2 minutes", "confirm", "Schedules a Windows restart in 2 minutes so you can save your work. Cancel any time with the Cancel restart button or 'shutdown /a'."),
        new("close_hung_apps", "Close frozen apps", "confirm", "Asks frozen windows to close; anything still frozen after 10 seconds is force-closed, which loses unsaved work in that app."),
        new("open_keys", "Open Keys & connections", "link", "Opens the page where you paste your keys.", Url: "/app/#keys"),
        new("open_reliability", "Open Reliability Monitor", "link", "Opens Windows Reliability Monitor, which groups errors and crashes by app and day."),
    }.ToDictionary(f => f.Id);

    private readonly DiagnosticsService _diag; private readonly ConfigStore _cfg; private readonly FpsMonitor _fps;
    public Fixes(DiagnosticsService diag, ConfigStore cfg, FpsMonitor fps) { _diag = diag; _cfg = cfg; _fps = fps; }

    public async Task<object> Run(string id, CancellationToken ct)
    {
        if (!Catalog.ContainsKey(id)) throw new ArgumentException("Unknown fix " + id);
        Log.Info("Diagnostics fix: " + id);
        switch (id)
        {
            case "install_presentmon":
            {
                if (_fps.PresentMonExe is { } have) return new { ok = true, result = "PresentMon is already installed: " + have };
                var (code, outp) = await Exec("winget", "install --id Intel.PresentMon.Console -e --scope user --silent --accept-package-agreements --accept-source-agreements --disable-interactivity", 300000, ct);
                var exe = _fps.PresentMonExe;
                return exe != null ? new { ok = true, result = "Installed PresentMon. FPS stats turn on the next time a game runs." }
                                   : new { ok = false, result = "winget couldn't install PresentMon (exit " + code + "). " + Tail(outp) };
            }
            case "clear_temp_files":
                return new { ok = true, result = await _diag.Fix("clear_temp_files", ct) };
            case "free_space":
            {
                var temp = await _diag.Fix("clear_temp_files", ct);
                var bin = RecycleBinGb();
                var c = new DriveInfo("C");
                return new { ok = true, result = temp, nowFreeGb = Math.Round(c.AvailableFreeSpace / 1073741824.0, 1), recycleBinGb = Math.Round(bin, 1),
                    next = bin > 0.5 ? $"The Recycle Bin holds {bin:0.0} GB: use Empty Recycle Bin to free it." : "Moving a big game to another drive (Steam → Storage → Move) frees the most space." };
            }
            case "empty_recycle_bin":
            {
                var before = RecycleBinGb();
                var hr = SHEmptyRecycleBin(IntPtr.Zero, null, 0x1 | 0x2 | 0x4);
                return new { ok = hr == 0 || hr == unchecked((int)0x8000FFFF), result = $"Emptied the Recycle Bin ({before:0.0} GB)." };
            }
            case "restart_pc":
                await Exec("shutdown", "/r /t 120 /c \"Gemini PC Companion: restarting to finish Windows updates. Run 'shutdown /a' to cancel.\"", 10000, ct);
                return new { ok = true, result = "Windows will restart in 2 minutes. Save your work, or press Cancel restart." };
            case "close_hung_apps":
            {
                var closed = new List<string>();
                foreach (var p in Process.GetProcesses())
                    try { if (p.MainWindowHandle != IntPtr.Zero && !p.Responding) { p.CloseMainWindow(); closed.Add(p.ProcessName); } } catch { }
                await Task.Delay(10000, ct);
                var killed = new List<string>();
                foreach (var p in Process.GetProcesses())
                    try { if (p.MainWindowHandle != IntPtr.Zero && !p.Responding && closed.Contains(p.ProcessName)) { p.Kill(); killed.Add(p.ProcessName); } } catch { }
                return new { ok = true, result = closed.Count == 0 ? "No frozen apps right now." : $"Asked to close: {string.Join(", ", closed)}." + (killed.Count > 0 ? $" Force-closed: {string.Join(", ", killed)}." : "") };
            }
            case "open_reliability":
                Process.Start(new ProcessStartInfo("perfmon", "/rel") { UseShellExecute = true });
                return new { ok = true, result = "Opened Reliability Monitor on the PC." };
            case "open_keys":
                return new { ok = true, result = "Open Keys & connections in the app.", url = "/app/#keys" };
        }
        throw new ArgumentException("Unknown fix " + id);
    }

    /// <summary>Runs every "auto" fix the last report asked for.</summary>
    public async Task<List<object>> RunAll(CancellationToken ct)
    {
        var ids = (_diag.Last?.Checks ?? new()).Where(c => c.FixId != null && Catalog.TryGetValue(c.FixId, out var f) && f.Kind == "auto").Select(c => c.FixId!).Distinct().ToList();
        if (ids.Contains("free_space")) ids.Remove("clear_temp_files");
        var results = new List<object>();
        foreach (var id in ids)
            try { results.Add(new { id, label = Catalog[id].Label, outcome = await Run(id, ct) }); }
            catch (Exception ex) { results.Add(new { id, label = Catalog[id].Label, outcome = new { ok = false, result = ex.Message } }); }
        return results;
    }

    public static async Task<string> CancelRestart() { var (_, o) = await Exec("shutdown", "/a", 10000, default); return string.IsNullOrWhiteSpace(o) ? "Restart cancelled." : o.Trim(); }

    private static string Tail(string s) => s.Length > 300 ? "…" + s[^300..] : s;

    private static async Task<(int, string)> Exec(string exe, string args, int timeoutMs, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe, args) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        using var p = Process.Start(psi)!;
        var o = p.StandardOutput.ReadToEndAsync(); var e = p.StandardError.ReadToEndAsync();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct); cts.CancelAfter(timeoutMs);
        try { await p.WaitForExitAsync(cts.Token); } catch { try { p.Kill(); } catch { } return (-1, "timed out"); }
        return (p.ExitCode, (await o) + (await e));
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)] private struct SHQUERYRBINFO { public int cbSize; public long i64Size; public long i64NumItems; }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHQueryRecycleBin(string? root, ref SHQUERYRBINFO info);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? root, uint flags);
    public static double RecycleBinGb() { var i = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() }; return SHQueryRecycleBin(null, ref i) == 0 ? i.i64Size / 1073741824.0 : 0; }
}
