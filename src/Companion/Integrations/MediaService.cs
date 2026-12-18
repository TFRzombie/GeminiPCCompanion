using Companion.Core;
using NAudio.CoreAudioApi;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace Companion.Integrations;

public sealed record MediaState
{
    public bool Available { get; init; }
    public string App { get; init; } = "";
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public string Album { get; init; } = "";
    public string Status { get; init; } = "none"; // playing | paused | stopped | none
    public double? PositionSec { get; init; }
    public double? DurationSec { get; init; }
    public string? ArtDataUrl { get; init; }
    public int? SystemVolume { get; init; }
    public bool? SystemMuted { get; init; }
    public int? AppVolume { get; init; }
    public string? Playlist { get; init; }    // only when the Spotify Web API is connected
    public bool IsSpotify { get; init; }
}

/// <summary>
/// Now-playing info and transport controls through Windows' own media session API (the same one the
/// volume flyout uses). Works with the Spotify desktop app with no Spotify account link. Album art
/// comes from the thumbnail Spotify hands to Windows.
/// </summary>
public sealed class MediaService : BackgroundService
{
    private readonly Hub _hub;
    private readonly SpotifyApi _spotify;
    private GlobalSystemMediaTransportControlsSessionManager? _mgr;
    private string _artKey = "";
    private string? _art;
    private readonly MMDeviceEnumerator _devices = new();
    public MediaState Latest { get; private set; } = new();

    private readonly ConfigStore _cfg;
    public MediaService(Hub hub, SpotifyApi spotify, ConfigStore cfg) { _hub = hub; _spotify = spotify; _cfg = cfg; }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        try { _mgr = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync(); }
        catch (Exception ex) { Log.Warn("Windows media sessions unavailable: " + ex.Message); }
        while (!ct.IsCancellationRequested)
        {
            try { Latest = await Read(); _hub.Publish("media", Latest); }
            catch (Exception ex) { Log.Warn("Media read failed: " + ex.Message); }
            await Task.Delay(1000, ct);
        }
    }

    private GlobalSystemMediaTransportControlsSession? Session()
    {
        if (_mgr == null) return null;
        var allowed = _cfg.Current.Media.AllowedApps;
        bool Ok(GlobalSystemMediaTransportControlsSession s) => allowed.Any(a => s.SourceAppUserModelId.Contains(a, StringComparison.OrdinalIgnoreCase) || FriendlyApp(s.SourceAppUserModelId).Equals(a, StringComparison.OrdinalIgnoreCase));
        var all = _mgr.GetSessions().Where(Ok).ToList();
        // Prefer the one that is playing, then Spotify, then any allowed one.
        return all.FirstOrDefault(s => s.GetPlaybackInfo().PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
            ?? all.FirstOrDefault(s => s.SourceAppUserModelId.Contains("Spotify", StringComparison.OrdinalIgnoreCase)) ?? all.FirstOrDefault();
    }

    private async Task<MediaState> Read()
    {
        var (vol, muted) = SystemVolume();
        var s = Session();
        if (s == null) return new MediaState { SystemVolume = vol, SystemMuted = muted };
        var props = await s.TryGetMediaPropertiesAsync();
        var pb = s.GetPlaybackInfo();
        var tl = s.GetTimelineProperties();
        var app = s.SourceAppUserModelId;
        var isSpotify = app.Contains("Spotify", StringComparison.OrdinalIgnoreCase);
        var status = pb.PlaybackStatus switch
        {
            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing => "playing",
            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused => "paused",
            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Stopped => "stopped",
            _ => "none",
        };
        // Windows reports position as of LastUpdatedTime; advance it while playing.
        double? pos = tl.EndTime > TimeSpan.Zero ? tl.Position.TotalSeconds : null;
        if (pos != null && status == "playing") pos += Math.Max(0, (DateTimeOffset.Now - tl.LastUpdatedTime).TotalSeconds);
        double? dur = tl.EndTime > TimeSpan.Zero ? tl.EndTime.TotalSeconds : null;
        if (pos > dur) pos = dur;

        var key = props.Title + "|" + props.Artist + "|" + props.AlbumTitle;
        if (key != _artKey)
        {
            _artKey = key;
            _art = props.Thumbnail == null ? null : await ReadThumb(props.Thumbnail);
        }
        return new MediaState
        {
            Available = true, App = FriendlyApp(app), Title = props.Title, Artist = props.Artist, Album = props.AlbumTitle,
            Status = status, PositionSec = pos, DurationSec = dur, ArtDataUrl = _art,
            SystemVolume = vol, SystemMuted = muted, AppVolume = AppVolume(isSpotify ? "Spotify" : null),
            Playlist = isSpotify ? _spotify.CurrentPlaylistName : null, IsSpotify = isSpotify,
        };
    }

    private static string FriendlyApp(string aumid) =>
        aumid.Contains("Spotify", StringComparison.OrdinalIgnoreCase) ? "Spotify" :
        aumid.Contains("chrome", StringComparison.OrdinalIgnoreCase) ? "Chrome" :
        aumid.Contains("MSEdge", StringComparison.OrdinalIgnoreCase) ? "Edge" :
        aumid.Contains("firefox", StringComparison.OrdinalIgnoreCase) ? "Firefox" :
        aumid.Split('!', '.').LastOrDefault(x => x.Length > 2) ?? aumid;

    private static async Task<string?> ReadThumb(IRandomAccessStreamReference r)
    {
        try
        {
            using var stream = await r.OpenReadAsync();
            if (stream.Size == 0 || stream.Size > 4_000_000) return null;
            var buf = new Windows.Storage.Streams.Buffer((uint)stream.Size);
            await stream.ReadAsync(buf, (uint)stream.Size, InputStreamOptions.None);
            var bytes = new byte[buf.Length];
            using (var reader = DataReader.FromBuffer(buf)) reader.ReadBytes(bytes);
            var mime = string.IsNullOrEmpty(stream.ContentType) ? "image/png" : stream.ContentType;
            return $"data:{mime};base64,{Convert.ToBase64String(bytes)}";
        }
        catch { return null; }
    }

    public async Task<string> Control(string action)
    {
        var s = Session() ?? throw new InvalidOperationException("Nothing is playing media on this PC right now (no media session found).");
        bool ok = action switch
        {
            "play" => await s.TryPlayAsync(),
            "pause" => await s.TryPauseAsync(),
            "toggle" => await s.TryTogglePlayPauseAsync(),
            "next" => await s.TrySkipNextAsync(),
            "previous" => await s.TrySkipPreviousAsync(),
            "stop" => await s.TryStopAsync(),
            _ => throw new ArgumentException("Unknown media action " + action),
        };
        if (!ok) throw new InvalidOperationException($"{FriendlyApp(s.SourceAppUserModelId)} refused the '{action}' command.");
        await Task.Delay(400);
        Latest = await Read();
        _hub.Publish("media", Latest);
        return $"{action} sent to {FriendlyApp(s.SourceAppUserModelId)}";
    }

    // ---- volume (Windows Core Audio) ----
    private (int?, bool?) SystemVolume()
    {
        try { using var d = _devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia); return ((int)Math.Round(d.AudioEndpointVolume.MasterVolumeLevelScalar * 100), d.AudioEndpointVolume.Mute); }
        catch { return (null, null); }
    }

    /// <summary>The PC's default microphone (communications device): mute state.</summary>
    public object MicState()
    {
        using var d = _devices.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
        return new { device = d.FriendlyName, muted = d.AudioEndpointVolume.Mute };
    }
    public object SetMicMute(bool? mute)
    {
        using var d = _devices.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
        d.AudioEndpointVolume.Mute = mute ?? !d.AudioEndpointVolume.Mute;
        Log.Info($"Microphone {d.FriendlyName} {(d.AudioEndpointVolume.Mute ? "muted" : "unmuted")} from the deck");
        return new { device = d.FriendlyName, muted = d.AudioEndpointVolume.Mute };
    }

    public object VolumeState()
    {
        using var d = _devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        return new { device = d.FriendlyName, percent = (int)Math.Round(d.AudioEndpointVolume.MasterVolumeLevelScalar * 100), muted = d.AudioEndpointVolume.Mute, devices = AudioDevices() };
    }

    public string SetSystemVolume(int? percent, bool? mute)
    {
        using var d = _devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        if (percent is { } p) d.AudioEndpointVolume.MasterVolumeLevelScalar = Math.Clamp(p, 0, 100) / 100f;
        if (mute is { } m) d.AudioEndpointVolume.Mute = m;
        return $"Volume on {d.FriendlyName}: {(int)Math.Round(d.AudioEndpointVolume.MasterVolumeLevelScalar * 100)}%{(d.AudioEndpointVolume.Mute ? " (muted)" : "")}";
    }

    private int? AppVolume(string? process)
    {
        if (process == null) return null;
        try
        {
            using var d = _devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            var sessions = d.AudioSessionManager.Sessions;
            for (int i = 0; i < sessions.Count; i++)
            {
                var s = sessions[i];
                try { if (System.Diagnostics.Process.GetProcessById((int)s.GetProcessID).ProcessName.Equals(process, StringComparison.OrdinalIgnoreCase)) return (int)Math.Round(s.SimpleAudioVolume.Volume * 100); } catch { }
            }
        }
        catch { }
        return null;
    }

    public string SetAppVolume(string process, int percent)
    {
        using var d = _devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        var sessions = d.AudioSessionManager.Sessions;
        int n = 0;
        for (int i = 0; i < sessions.Count; i++)
        {
            var s = sessions[i];
            try
            {
                var name = System.Diagnostics.Process.GetProcessById((int)s.GetProcessID).ProcessName;
                if (name.Contains(process, StringComparison.OrdinalIgnoreCase)) { s.SimpleAudioVolume.Volume = Math.Clamp(percent, 0, 100) / 100f; n++; }
            }
            catch { }
        }
        return n == 0 ? throw new InvalidOperationException($"No audio session for '{process}' is open right now.") : $"Set {process} volume to {percent}% ({n} session{(n > 1 ? "s" : "")})";
    }

    public List<object> AudioDevices()
    {
        var list = new List<object>();
        string? def = null;
        try { using var d = _devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia); def = d.ID; } catch { }
        foreach (var d in _devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            using (d) list.Add(new { name = d.FriendlyName, isDefault = d.ID == def });
        return list;
    }
}
