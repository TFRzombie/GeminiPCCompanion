using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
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
    private const string Repo = "TFRzombie/GeminiPCCompanion";
    private const string ZipAsset = "GeminiPCCompanion-win-x64.zip";
    private const string ZipHashAsset = ZipAsset + ".sha256";
    private const string ApkAsset = "GeminiDeck.apk";
    private const string MainBranch = "main";
    /// <summary>How often the auto update asks GitHub for a newer release.</summary>
    private const int AutoEveryHours = 6;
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
    // One shared busy flag: a desktop update and a phone update never run at the same time.
    private bool _busy;
    private bool TryBegin() { lock (_lock) { if (_busy) return false; _busy = true; return true; } }
    private void End() { lock (_lock) _busy = false; }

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
    public Task StartAsync(CancellationToken ct)
    {
        _ = Task.Run(async () => { CleanLeftovers(); await AutoLoop(ct); });
        return Task.CompletedTask;
    }
    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;

    // Delete a zip or APK that an earlier update left behind (a crash or a killed helper).
    private static void CleanLeftovers()
    {
        string[] files =
        {
            Path.Combine(StageRoot, ZipAsset),          // old layout before the desktop subfolder
            Path.Combine(DesktopStageDir, ZipAsset),
            Path.Combine(PhoneStageDir, ApkAsset),
        };
        foreach (var f in files) { try { if (File.Exists(f)) File.Delete(f); } catch { } }
        foreach (var d in new[] { Path.Combine(StageRoot, "app"), Path.Combine(DesktopStageDir, "app") })
            try { if (Directory.Exists(d)) Directory.Delete(d, true); } catch { }
    }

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
        DateTimeOffset? PublishedAt, string? Url, string? DesktopUrl, long DesktopSize, string? ApkUrl,
        string? Error, string? LastFailure,
        int MainAhead, List<MainCommitInfo>? MainCommits, string? MainUrl, string? MainError,
        string? DesktopHashUrl);
    public sealed record MainCommitInfo(string Sha, string Message, DateTimeOffset? At);
    // Written by the update helper after the file copy: tells the next start if the update really finished.
    private sealed record UpdateOutcome(bool Ok, string? Version, string? Error, DateTimeOffset At);
    private static string ResultFile => Path.Combine(AppPaths.Root, "update-result.json");
    private static string? ReadLastFailure(string? latest)
    {
        try
        {
            if (!File.Exists(ResultFile)) return null;
            var o = JsonSerializer.Deserialize<UpdateOutcome>(File.ReadAllText(ResultFile));
            if (o == null || o.Ok) return null;
            if (latest != null && o.Version != null && o.Version != latest) return null;
            return $"The update to v{o.Version} did not finish: {o.Error} The old version is still running. ({o.At:MMM d, HH:mm})";
        }
        catch { return null; }
    }
    public sealed record StepResult(string Name, bool Ok, string Detail);
    public sealed record UpdateResult(bool Ok, string Message, List<StepResult>? Steps = null);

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
        UpdateInfo Fail(string err) => new(CurrentVersion, null, false, null, null, null, "https://github.com/" + Repo + "/releases", null, 0, null, err, ReadLastFailure(null), 0, null, null, null, null);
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
            string? zip = null, apk = null, hashUrl = null; long zs = 0;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
                foreach (var a in assets.EnumerateArray())
                {
                    var n = S(a, "name"); var u = S(a, "browser_download_url"); if (u == null) continue;
                    var sz = a.TryGetProperty("size", out var s) && s.TryGetInt64(out var l) ? l : 0;
                    if (n == ZipAsset) { zip = u; zs = sz; }
                    else if (n == ApkAsset) { apk = u; }
                    else if (n == ZipHashAsset) { hashUrl = u; }
                }
            var latest = tag.TrimStart('v', 'V');
            if (latest.Length == 0) return Fail("The latest GitHub release has no version tag.");
            var avail = zip != null && Cmp(ParseVer(latest), ParseVer(CurrentVersion)) > 0;
            DateTimeOffset? pub = DateTimeOffset.TryParse(S(root, "published_at"), out var pd) ? pd : null;
            // Also look at the main branch: commits after the latest release are not built yet, so they
            // are only reported, never installed.
            var (mainAhead, mainCommits, mainUrl, mainError) = await FetchMainAsync(tag);
            return new(CurrentVersion, latest, avail, S(root, "name") ?? tag, S(root, "body"), pub, S(root, "html_url"), zip, zs, apk, null, ReadLastFailure(latest),
                mainAhead, mainCommits, mainUrl, mainError, hashUrl);
        }
        catch (HttpRequestException) { return Fail("Could not reach GitHub. Check the internet connection."); }
        catch (TaskCanceledException) { return Fail("GitHub did not answer in time. Check the internet connection."); }
        catch (Exception ex) { return Fail("Could not read the GitHub answer: " + ex.Message); }
    }

    /// <summary>Commits on the main branch that are newer than the latest release tag (compare API).</summary>
    private static async Task<(int Ahead, List<MainCommitInfo>? Commits, string? Url, string? Error)> FetchMainAsync(string tag)
    {
        try
        {
            using var r = await Http.GetAsync($"https://api.github.com/repos/{Repo}/compare/{Uri.EscapeDataString(tag)}...{MainBranch}");
            if (!r.IsSuccessStatusCode)
                return (0, null, null, (int)r.StatusCode == 403 ? "GitHub refused the main branch check (rate limit)." : $"GitHub answered {(int)r.StatusCode} for the main branch check.");
            using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
            var root = doc.RootElement;
            int ahead = root.TryGetProperty("ahead_by", out var ab) && ab.TryGetInt32(out var n) ? n : 0;
            string? S(string k) => root.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            var commits = new List<MainCommitInfo>();
            string? listError = null;
            if (ahead > 0)
            {
                // The compare answer stops at 250 commits, so ask the commits endpoint for the
                // newest 5 directly. A long list then never hides the newest commits.
                var recent = await FetchNewestCommitsAsync();
                if (recent != null) commits = recent;
                else listError = "Could not read the newest commits on the main branch.";
            }
            return (ahead, commits, S("html_url"), listError);
        }
        catch (HttpRequestException) { return (0, null, null, "Could not reach GitHub to check the main branch."); }
        catch (TaskCanceledException) { return (0, null, null, "GitHub did not answer in time for the main branch check."); }
        catch (Exception ex) { return (0, null, null, "Could not read the main branch answer: " + ex.Message); }
    }

    /// <summary>The newest commits on main (GitHub returns them newest first).</summary>
    private static async Task<List<MainCommitInfo>?> FetchNewestCommitsAsync()
    {
        try
        {
            using var r = await Http.GetAsync($"https://api.github.com/repos/{Repo}/commits?sha={MainBranch}&per_page=5");
            if (!r.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return null;
            var list = new List<MainCommitInfo>();
            foreach (var c in doc.RootElement.EnumerateArray())
            {
                if (c.ValueKind != JsonValueKind.Object) continue;
                var sha = c.TryGetProperty("sha", out var sv) && sv.ValueKind == JsonValueKind.String ? sv.GetString() ?? "" : "";
                if (sha.Length > 7) sha = sha[..7];
                string msg = "", date = "";
                if (c.TryGetProperty("commit", out var cc) && cc.ValueKind == JsonValueKind.Object)
                {
                    if (cc.TryGetProperty("message", out var mv) && mv.ValueKind == JsonValueKind.String) msg = (mv.GetString() ?? "").Split('\n')[0].Trim();
                    if (cc.TryGetProperty("author", out var au) && au.ValueKind == JsonValueKind.Object && au.TryGetProperty("date", out var dv) && dv.ValueKind == JsonValueKind.String) date = dv.GetString() ?? "";
                }
                DateTimeOffset? at = DateTimeOffset.TryParse(date, out var d) ? d : null;
                list.Add(new(sha, msg, at));
            }
            return list;
        }
        catch { return null; }
    }

    private static async Task DownloadAsync(string url, string path)
    {
        using var r = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        r.EnsureSuccessStatusCode();
        await using var fs = File.Create(path);
        await r.Content.CopyToAsync(fs);
    }

    // Separate temp subfolders for the desktop zip and the phone APK under one update folder.
    private static string StageRoot => Path.Combine(Path.GetTempPath(), "GeminiPCCompanion-update");
    private static string DesktopStageDir => Path.Combine(StageRoot, "desktop");
    private static string PhoneStageDir => Path.Combine(StageRoot, "phone");

    private static void ResetDir(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        Directory.CreateDirectory(dir);
    }

    /// <summary>
    /// Downloads the latest release zip, unpacks it next to the app, and starts a small PowerShell
    /// helper. The helper waits for this process to exit, copies the new files over the app folder
    /// and starts the app again with the same arguments. Settings and data are not touched.
    /// </summary>
    public async Task<UpdateResult> InstallDesktopAsync()
    {
        if (!TryBegin()) return new(false, "Another update is already running. Wait for it to finish.");
        var staged = false;
        try
        {
            var info = await FetchAsync();
            if (info.Error != null) return new(false, info.Error);
            if (!info.UpdateAvailable || info.DesktopUrl == null) return new(false, $"Already up to date (version {CurrentVersion}).");
            ResetDir(DesktopStageDir);
            var zip = Path.Combine(DesktopStageDir, ZipAsset);
            var app = Path.Combine(DesktopStageDir, "app");
            await DownloadAsync(info.DesktopUrl, zip);
            var hashError = await VerifyZipHashAsync(zip, info.DesktopHashUrl);
            if (hashError != null)
            {
                CleanDesktopStage();
                Log.Warn("Desktop update: " + hashError);
                return new(false, hashError + " Nothing was changed. Try the update again.");
            }
            ZipFile.ExtractToDirectory(zip, app);
            if (!File.Exists(Path.Combine(app, "GeminiPCCompanion.exe")))
            {
                CleanDesktopStage();
                return new(false, "The release zip did not contain GeminiPCCompanion.exe, so nothing was changed.");
            }
            var exe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "GeminiPCCompanion.exe");
            var dst = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
            // Base64 of a JSON string array: spaces, quotes and empty arguments stay whole through PowerShell.
            var extraArgs = Environment.GetCommandLineArgs().Skip(1).ToArray();
            var extraB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(extraArgs)));
            var script = Path.Combine(DesktopStageDir, "apply-update.ps1");
            File.WriteAllText(script, UpdaterScript);
            var psi = new ProcessStartInfo("powershell.exe",
                $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{script}\" -oldPid {Environment.ProcessId} -src \"{app}\" -dst \"{dst}\" -exe \"{exe}\" -extraB64 \"{extraB64}\" -result \"{ResultFile}\" -log \"{AppPaths.LogFile}\" -version \"{info.Latest}\"")
            { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = DesktopStageDir };
            Process.Start(psi);
            Log.Info($"Desktop update to {info.Latest} staged; restarting");
            staged = true; // keep the busy lock until the app shuts down; no other update may start
            _ = Task.Run(async () => { await Task.Delay(1200); _life.StopApplication(); });
            return new(true, $"Version {info.Latest} is downloaded. The app restarts now and finishes the update.");
        }
        catch (Exception ex)
        {
            CleanDesktopStage();
            Log.Warn("Desktop update failed: " + ex.Message);
            return new(false, "Update failed: " + ex.Message);
        }
        finally { if (!staged) End(); }
    }

    /// <summary>
    /// Compares the SHA-256 hash of the downloaded zip with the hash file of the release.
    /// Returns null when the zip is good, or a short reason when the hash does not match.
    /// </summary>
    private static async Task<string?> VerifyZipHashAsync(string zip, string? hashUrl)
    {
        if (hashUrl == null)
        {
            Log.Warn("Desktop update: the release has no zip hash file, so the download was not checked");
            return null;
        }
        string text;
        using (var r = await Http.GetAsync(hashUrl)) { r.EnsureSuccessStatusCode(); text = await r.Content.ReadAsStringAsync(); }
        var expected = (text.Trim().Split(new[] { ' ', '\t', '\r', '\n', '*' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "");
        if (expected.Length != 64 || !expected.All(Uri.IsHexDigit))
            return "The release zip hash file is not valid, so the download could not be checked.";
        var actual = await Task.Run(() => { using var fs = File.OpenRead(zip); return Convert.ToHexString(SHA256.HashData(fs)); });
        if (string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase)) return null;
        return $"The downloaded update zip is damaged: its hash does not match the release (got {actual.ToLowerInvariant()[..12]}…, expected {expected.ToLowerInvariant()[..12]}…).";
    }

    // Remove the downloaded zip and unpacked files when an update stops before the helper starts.
    private static void CleanDesktopStage()
    {
        foreach (var p in new[] { Path.Combine(DesktopStageDir, ZipAsset), Path.Combine(DesktopStageDir, "app") })
            try { if (File.Exists(p)) File.Delete(p); else if (Directory.Exists(p)) Directory.Delete(p, true); } catch { }
    }

    private const string UpdaterScript = """
param([int]$oldPid, [string]$src, [string]$dst, [string]$exe, [string]$extraB64 = '', [string]$result = '', [string]$log = '', [string]$version = '')
$ErrorActionPreference = 'SilentlyContinue'
# Wait for the old companion to exit (up to 60 s), then give Windows a moment to release the files.
for ($i = 0; $i -lt 600; $i++) { if (-not (Get-Process -Id $oldPid -ErrorAction SilentlyContinue)) { break }; Start-Sleep -Milliseconds 100 }
Start-Sleep -Milliseconds 500
$stage = Split-Path $src -Parent
# Keep a copy of the old app files first, so a failed copy can be rolled back.
$backup = Join-Path $stage 'backup'
& robocopy $dst $backup /E /R:5 /W:1 /NFL /NDL /NP /NJH /NJS | Out-Null
$backupRc = $LASTEXITCODE
$backupOk = ($backupRc -lt 8)
$rc = 0
$copyOk = $False
if ($backupOk) {
    # Copy the new files over the app folder. /IS /IT also overwrite files with the same date and size.
    & robocopy $src $dst /E /IS /IT /R:5 /W:1 /NFL /NDL /NP /NJH /NJS | Out-Null
    # robocopy exit codes 0-7 mean the copy worked; 8 or more means at least one file was not copied.
    $rc = $LASTEXITCODE
    $copyOk = ($rc -lt 8)
}
$err = ''
if (-not $backupOk) {
    $err = "The current app files could not be backed up (robocopy exit code $backupRc), so nothing was changed."
} elseif (-not $copyOk) {
    $err = "The file copy did not finish (robocopy exit code $rc). Some files in the app folder could not be replaced."
    # Roll back: mirror the backup over the app folder, so new files that were copied are removed too.
    & robocopy $backup $dst /MIR /R:5 /W:1 /NFL /NDL /NP /NJH /NJS | Out-Null
    $rollbackRc = $LASTEXITCODE
    if ($rollbackRc -lt 8) { $err += " The old files were put back." }
    else { $err += " Putting the old files back also failed (robocopy exit code $rollbackRc)." }
}
if (-not $copyOk -and $log) {
    Add-Content -Path $log -Value ("{0:o} [warn] Desktop update to {1} failed: {2} The old version is still running." -f (Get-Date), $version, $err)
}
# Tell the next start what happened, so a failed copy is reported and not hidden.
if ($result) {
    try { @{ Ok = $copyOk; Version = $version; Error = $err; At = (Get-Date).ToString('o') } | ConvertTo-Json -Compress | Set-Content -Path $result -Encoding UTF8 } catch { }
}
# Remove the backup, the unpacked files and the downloaded release zip. The tiny helper script stays until the next update.
Remove-Item $backup -Recurse -Force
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
        if (!TryBegin()) return new(false, "Another update is already running. Wait for it to finish.");
        string? apk = null;
        try
        {
            var info = await FetchAsync();
            if (info.Error != null) return new(false, info.Error);
            if (info.ApkUrl == null) return new(false, "The latest release has no GeminiDeck.apk file.");
            ResetDir(PhoneStageDir);
            apk = Path.Combine(PhoneStageDir, ApkAsset);
            await DownloadAsync(info.ApkUrl, apk);
            var steps = await _phone.SetupPhone(true, apk);
            var ok = steps.All(s => s.Ok);
            var stepsOut = steps.Select(s => new StepResult(s.Name, s.Ok, s.Detail)).ToList();
            // Report the version the phone itself reports after the install, not just the release tag.
            var installedVer = ok ? await _phone.InstalledAppVersion() : null;
            var msg = ok ? $"GeminiDeck {installedVer ?? info.Latest} is installed on the phone and the display is open." : "The phone update did not finish. Read the steps below.";
            Log.Info("Phone APK update: " + string.Join(", ", steps.Select(x => x.Name + "=" + x.Ok)));
            return new(ok, msg, stepsOut);
        }
        catch (Exception ex)
        {
            Log.Warn("Phone update failed: " + ex.Message);
            return new(false, "Update failed: " + ex.Message);
        }
        finally
        {
            if (apk != null) { try { if (File.Exists(apk)) File.Delete(apk); } catch { } }
            End();
        }
    }
}
