using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Companion.Integrations;

namespace Companion.Core;

/// <summary>
/// Checks the project's public GitHub releases for a newer version, and can install the update:
/// the Windows app (download the release zip, swap the files, restart) or the phone APK
/// (download the release APK and install it over USB with adb). Only the fixed asset names of the
/// public repository are used; the download links come from GitHub's own release answer.
/// </summary>
public sealed class Updates : IHostedService
{
    public const string Repo = "TFRzombie/GeminiPCCompanion";
    public const string ZipAsset = "GeminiPCCompanion-win-x64.zip";
    public const string ApkAsset = "GeminiDeck.apk";
    /// <summary>How often the auto update asks GitHub for a newer release.</summary>
    public const int AutoEveryHours = 6;
    private static readonly TimeSpan AutoFirstDelay = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan AutoRetryDelay = TimeSpan.FromHours(24);
    // Remembers the last automatic update try, so a failed install cannot restart the app in a loop.
    private static string AutoStateFile => Path.Combine(AppPaths.Root, "auto-update.json");
    private sealed record AutoAttempt(string Version, DateTimeOffset At);

    private static readonly HttpClient Http = MakeHttp();
    private readonly PhoneLink _phone;
    private readonly IHostApplicationLifetime _life;
    private readonly ConfigStore _cfg;
    private readonly object _lock = new();
    private UpdateInfo? _last;
    private DateTimeOffset _lastAt;
    private bool _desktopRunning, _phoneRunning;

    public Updates(PhoneLink phone, IHostApplicationLifetime life, ConfigStore cfg) { _phone = phone; _life = life; _cfg = cfg; }

    private static bool AutoTriedRecently(string? version)
    {
        try
        {
            if (version == null || !File.Exists(AutoStateFile)) return false;
            var a = JsonSerializer.Deserialize<AutoAttempt>(File.ReadAllText(AutoStateFile));
            return a != null && a.Version == version && DateTimeOffset.Now - a.At < AutoRetryDelay;
        }
        catch { return false; }
    }
    private static void MarkAutoTried(string version)
    {
        try { File.WriteAllText(AutoStateFile, JsonSerializer.Serialize(new AutoAttempt(version, DateTimeOffset.Now))); } catch { }
    }

    // ---- automatic updates: off when the user turns the switch off; on by default ----
    public Task StartAsync(CancellationToken ct) { _ = Task.Run(() => AutoLoop(ct)); return Task.CompletedTask; }
    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;

    private async Task AutoLoop(CancellationToken ct)
    {
        try { await Task.Delay(AutoFirstDelay, ct); } catch { return; }
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (_cfg.Current.Updates.Auto)
                {
                    var info = await CheckAsync(true);
                    if (info.Error == null && info.UpdateAvailable && info.Latest != null)
                    {
                        if (AutoTriedRecently(info.Latest))
                            Log.Info($"Auto update: version {info.Latest} was tried in the last 24 hours; waiting before trying again");
                        else
                        {
                            MarkAutoTried(info.Latest);
                            Log.Info($"Auto update: version {info.Latest} is ready (you have {CurrentVersion}); installing now");
                            var r = await InstallDesktopAsync();
                            if (r.Ok) return; // the app restarts and finishes the update
                            Log.Warn("Auto update did not start: " + r.Message);
                        }
                    }
                }
            }
            catch (Exception ex) { Log.Warn("Auto update check failed: " + ex.Message); }
            try { await Task.Delay(TimeSpan.FromHours(AutoEveryHours), ct); } catch { return; }
        }
    }

    private static HttpClient MakeHttp()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("GeminiPCCompanion/" + CurrentVersion);
        h.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return h;
    }

    /// <summary>The version of this build (set in Companion.csproj).</summary>
    public static string CurrentVersion
    {
        get
        {
            var v = typeof(Updates).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                    ?? typeof(Updates).Assembly.GetName().Version?.ToString() ?? "0.0.0";
            var plus = v.IndexOf('+'); if (plus >= 0) v = v[..plus];
            return v;
        }
    }

    public sealed record UpdateInfo(string Current, string? Latest, bool UpdateAvailable, string? Name, string? Notes,
        DateTimeOffset? PublishedAt, string? Url, string? DesktopUrl, long DesktopSize, string? ApkUrl, long ApkSize,
        DateTimeOffset CheckedAt, string? Error);
    public sealed record StepResult(string Name, bool Ok, string Detail);
    public sealed record UpdateResult(bool Ok, string Message, bool Restarting = false, List<StepResult>? Steps = null);

    private static (int a, int b, int c) ParseVer(string? s)
    {
        var t = (s ?? "").Trim().TrimStart('v', 'V').Split('-', '+')[0];
        var p = t.Split('.');
        int G(int i) => i < p.Length && int.TryParse(p[i], out var n) ? n : 0;
        return (G(0), G(1), G(2));
    }
    private static int Cmp((int a, int b, int c) x, (int a, int b, int c) y) =>
        x.a != y.a ? x.a.CompareTo(y.a) : x.b != y.b ? x.b.CompareTo(y.b) : x.c.CompareTo(y.c);

    /// <summary>The last GitHub check. Cached for 5 minutes unless force is true.</summary>
    public async Task<UpdateInfo> CheckAsync(bool force = false)
    {
        lock (_lock) { if (!force && _last != null && (DateTimeOffset.Now - _lastAt).TotalSeconds < 300) return _last; }
        var info = await FetchAsync();
        lock (_lock) { _last = info; _lastAt = DateTimeOffset.Now; }
        return info;
    }

    private static async Task<UpdateInfo> FetchAsync()
    {
        var now = DateTimeOffset.Now;
        UpdateInfo Fail(string err) => new(CurrentVersion, null, false, null, null, null, "https://github.com/" + Repo + "/releases", null, 0, null, 0, now, err);
        try
        {
            using var r = await Http.GetAsync($"https://api.github.com/repos/{Repo}/releases/latest");
            if (r.StatusCode == System.Net.HttpStatusCode.NotFound) return Fail("This GitHub repository has no published release yet.");
            if ((int)r.StatusCode == 403) return Fail("GitHub refused the check (rate limit). Try again in a few minutes.");
            if (!r.IsSuccessStatusCode) return Fail($"GitHub answered {(int)r.StatusCode}.");
            using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
            var root = doc.RootElement;
            string? S(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            var tag = S(root, "tag_name") ?? "";
            string? zip = null, apk = null; long zs = 0, aps = 0;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
                foreach (var a in assets.EnumerateArray())
                {
                    var n = S(a, "name"); var u = S(a, "browser_download_url"); if (u == null) continue;
                    var sz = a.TryGetProperty("size", out var s) && s.TryGetInt64(out var l) ? l : 0;
                    if (n == ZipAsset) { zip = u; zs = sz; }
                    else if (n == ApkAsset) { apk = u; aps = sz; }
                }
            var latest = tag.TrimStart('v', 'V');
            if (latest.Length == 0) return Fail("The latest GitHub release has no version tag.");
            var avail = zip != null && Cmp(ParseVer(latest), ParseVer(CurrentVersion)) > 0;
            DateTimeOffset? pub = DateTimeOffset.TryParse(S(root, "published_at"), out var pd) ? pd : null;
            return new(CurrentVersion, latest, avail, S(root, "name") ?? tag, S(root, "body"), pub, S(root, "html_url"), zip, zs, apk, aps, now, null);
        }
        catch (HttpRequestException) { return Fail("Could not reach GitHub. Check the internet connection."); }
        catch (TaskCanceledException) { return Fail("GitHub did not answer in time. Check the internet connection."); }
        catch (Exception ex) { return Fail("Could not read the GitHub answer: " + ex.Message); }
    }

    private static async Task DownloadAsync(string url, string path)
    {
        using var r = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        r.EnsureSuccessStatusCode();
        await using var fs = File.Create(path);
        await r.Content.CopyToAsync(fs);
    }

    private static string StageDir => Path.Combine(Path.GetTempPath(), "GeminiPCCompanion-update");

    private static void ResetStage()
    {
        try { if (Directory.Exists(StageDir)) Directory.Delete(StageDir, true); } catch { }
        Directory.CreateDirectory(StageDir);
    }

    /// <summary>
    /// Downloads the latest release zip, unpacks it next to the app, and starts a small PowerShell
    /// helper. The helper waits for this process to exit, copies the new files over the app folder
    /// and starts the app again with the same arguments. Settings and data are not touched.
    /// </summary>
    public async Task<UpdateResult> InstallDesktopAsync()
    {
        lock (_lock) { if (_desktopRunning) return new(false, "The desktop update is already running."); _desktopRunning = true; }
        try
        {
            var info = await FetchAsync();
            if (info.Error != null) return new(false, info.Error);
            if (!info.UpdateAvailable || info.DesktopUrl == null) return new(false, $"Already up to date (version {CurrentVersion}).");
            ResetStage();
            var zip = Path.Combine(StageDir, ZipAsset);
            var app = Path.Combine(StageDir, "app");
            await DownloadAsync(info.DesktopUrl, zip);
            ZipFile.ExtractToDirectory(zip, app);
            if (!File.Exists(Path.Combine(app, "GeminiPCCompanion.exe")))
                return new(false, "The release zip did not contain GeminiPCCompanion.exe, so nothing was changed.");
            var exe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "GeminiPCCompanion.exe");
            var dst = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
            // Base64 of a JSON string array: spaces, quotes and empty arguments stay whole through PowerShell.
            var extraArgs = Environment.GetCommandLineArgs().Skip(1).Where(a => a != "--update-child").ToArray();
            var extraB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(extraArgs)));
            var script = Path.Combine(StageDir, "apply-update.ps1");
            File.WriteAllText(script, UpdaterScript);
            var psi = new ProcessStartInfo("powershell.exe",
                $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{script}\" -oldPid {Environment.ProcessId} -src \"{app}\" -dst \"{dst}\" -exe \"{exe}\" -extraB64 \"{extraB64}\"")
            { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = StageDir };
            Process.Start(psi);
            Log.Info($"Desktop update to {info.Latest} staged; restarting");
            _ = Task.Run(async () => { await Task.Delay(1200); _life.StopApplication(); });
            return new(true, $"Version {info.Latest} is downloaded. The app restarts now and finishes the update.", true);
        }
        catch (Exception ex)
        {
            Log.Warn("Desktop update failed: " + ex.Message);
            return new(false, "Update failed: " + ex.Message);
        }
        finally { lock (_lock) _desktopRunning = false; }
    }

    private const string UpdaterScript = """
param([int]$oldPid, [string]$src, [string]$dst, [string]$exe, [string]$extraB64 = '')
$ErrorActionPreference = 'SilentlyContinue'
# Wait for the old companion to exit (up to 60 s), then give Windows a moment to release the files.
for ($i = 0; $i -lt 600; $i++) { if (-not (Get-Process -Id $oldPid -ErrorAction SilentlyContinue)) { break }; Start-Sleep -Milliseconds 100 }
Start-Sleep -Milliseconds 500
# Copy the new files over the app folder. /IS /IT also overwrite files with the same date and size.
& robocopy $src $dst /E /IS /IT /R:5 /W:1 /NFL /NDL /NP /NJH /NJS | Out-Null
# Remove the unpacked files and the downloaded release zip. The tiny helper script stays until the next update.
$stage = Split-Path $src -Parent
Remove-Item $src -Recurse -Force
Remove-Item (Join-Path $stage 'GeminiPCCompanion-win-x64.zip') -Force
# Start the new version with the same arguments (for example --background). They arrive as Base64
# JSON, so spaces and quotes stay whole; each one is quoted again for the Windows command line.
function Quote-Arg([string]$s) {
    if ($s.Length -gt 0 -and $s -notmatch '[\s"]') { return $s }
    $s = $s -replace '(\\*)"', '$1$1\"'
    $s = $s -replace '(\\+)$', '$1$1'
    return '"' + $s + '"'
}
$a = @()
if ($extraB64) {
    $json = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($extraB64))
    $parsed = ConvertFrom-Json $json
    foreach ($x in @($parsed)) { if ($null -ne $x) { $a += Quote-Arg ([string]$x) } }
}
if ($a.Count -gt 0) { Start-Process -FilePath $exe -ArgumentList $a -WorkingDirectory $dst }
else { Start-Process -FilePath $exe -WorkingDirectory $dst }
""";

    /// <summary>
    /// Downloads the latest release APK and installs it on the USB phone (Deck control flow: cable
    /// link, stay awake, landscape, install, open and pair). If the copy on the phone was signed with
    /// another key (for example an older build), it is removed and installed fresh, then paired again.
    /// </summary>
    public async Task<UpdateResult> InstallPhoneApkAsync()
    {
        lock (_lock) { if (_phoneRunning) return new(false, "The phone update is already running."); _phoneRunning = true; }
        try
        {
            var info = await FetchAsync();
            if (info.Error != null) return new(false, info.Error);
            if (info.ApkUrl == null) return new(false, "The latest release has no GeminiDeck.apk file.");
            Directory.CreateDirectory(StageDir);
            var apk = Path.Combine(StageDir, ApkAsset);
            await DownloadAsync(info.ApkUrl, apk);
            var steps = await _phone.SetupPhone(true, apk);
            try { File.Delete(apk); } catch { }
            var ok = steps.All(s => s.Ok);
            var stepsOut = steps.Select(s => new StepResult(s.Name, s.Ok, s.Detail)).ToList();
            var msg = ok ? $"GeminiDeck {info.Latest} is installed on the phone and the display is open." : "The phone update did not finish. Read the steps below.";
            Log.Info("Phone APK update: " + string.Join(", ", steps.Select(x => x.Name + "=" + x.Ok)));
            return new(ok, msg, false, stepsOut);
        }
        catch (Exception ex)
        {
            Log.Warn("Phone update failed: " + ex.Message);
            return new(false, "Update failed: " + ex.Message);
        }
        finally { lock (_lock) _phoneRunning = false; }
    }
}
