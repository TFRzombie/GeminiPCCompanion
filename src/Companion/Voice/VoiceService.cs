using System.Speech.Recognition;
using System.Speech.Synthesis;
using Companion.Assistant;
using Companion.Core;
using NAudio.Wave;

namespace Companion.Voice;

/// <summary>
/// Voice pipeline, all on the PC:
///  1. Wake word: Windows' built-in offline speech recognizer listens ONLY for the configured phrases.
///     Nothing leaves the PC at this stage.
///  2. After the wake word (or Tap-to-talk), the PC mic records one request until you stop talking.
///  3. That clip is sent to Gemini, which transcribes and answers it in one call.
///  4. The reply is spoken with a local Windows voice.
/// The wake word is off by default and can be toggled any time; the dashboard always shows the mic state.
/// </summary>
public sealed class VoiceService : IHostedService, IDisposable
{
    private readonly ConfigStore _cfg;
    private readonly Hub _hub;
    private readonly IServiceProvider _sp;
    private SpeechRecognitionEngine? _wake;
    private readonly SpeechSynthesizer _tts = new();
    private readonly object _l = new();
    private bool _recording;
    public string? WakeUnavailable { get; private set; }
    public string MicState { get; private set; } = "off"; // off | wake-listening | recording | sending

    public VoiceService(ConfigStore cfg, Hub hub, IServiceProvider sp)
    {
        _cfg = cfg; _hub = hub; _sp = sp;
        _cfg.Changed += _ => { ApplyTts(); RestartWake(); };
    }

    public Task StartAsync(CancellationToken ct) { ApplyTts(); RestartWake(); return Task.CompletedTask; }
    public Task StopAsync(CancellationToken ct) { StopWake(); return Task.CompletedTask; }

    private AssistantService Assistant => _sp.GetRequiredService<AssistantService>();

    public object Status() => new
    {
        micState = MicState,
        wakeEnabled = _cfg.Current.Voice.WakeWordEnabled,
        wakePhrases = _cfg.Current.Voice.WakePhrases,
        wakeUnavailable = WakeUnavailable,
        recognizers = SafeRecognizers(),
        voices = _tts.GetInstalledVoices().Where(v => v.Enabled).Select(v => v.VoiceInfo.Name).ToList(),
        microphones = Enumerable.Range(0, WaveInEvent.DeviceCount).Select(i => WaveInEvent.GetCapabilities(i).ProductName).ToList(),
        speakReplies = _cfg.Current.Voice.SpeakReplies,
    };

    private static List<string> SafeRecognizers() { try { return SpeechRecognitionEngine.InstalledRecognizers().Select(r => r.Culture.Name + " " + r.Name).ToList(); } catch { return new(); } }

    private void Publish() => _hub.Publish("voice", Status());

    // ---------------- wake word ----------------
    private void RestartWake()
    {
        lock (_l)
        {
            StopWake();
            if (!_cfg.Current.Voice.WakeWordEnabled) { MicState = "off"; Publish(); return; }
            try
            {
                var info = SpeechRecognitionEngine.InstalledRecognizers().FirstOrDefault(r => r.Culture.Name.StartsWith("en"))
                           ?? throw new InvalidOperationException("No Windows speech recognizer is installed. Add 'Speech recognition' for English in Settings → Time & language → Speech.");
                _wake = new SpeechRecognitionEngine(info);
                var phrases = _cfg.Current.Voice.WakePhrases.Where(p => p.Trim().Length > 2).Select(p => p.Trim()).ToArray();
                if (phrases.Length == 0) throw new InvalidOperationException("Set at least one wake phrase.");
                var gb = new GrammarBuilder(new Choices(phrases)) { Culture = info.Culture };
                _wake.LoadGrammar(new Grammar(gb) { Name = "wake" });
                // A garbage grammar soaks up ordinary speech so it doesn't get forced onto the wake phrase.
                var dict = new DictationGrammar("grammar:dictation#pronunciation") { Name = "garbage", Weight = 0.2f };
                try { _wake.LoadGrammar(dict); } catch { }
                _wake.SetInputToDefaultAudioDevice();
                _wake.SpeechRecognized += OnWake;
                _wake.RecognizeAsync(RecognizeMode.Multiple);
                WakeUnavailable = null;
                MicState = "wake-listening";
                Log.Info($"Wake word listening for: {string.Join(" / ", phrases)} (offline Windows recognizer)");
            }
            catch (Exception ex)
            {
                WakeUnavailable = ex.Message;
                MicState = "off";
                Log.Warn("Wake word unavailable: " + ex.Message);
            }
            Publish();
        }
    }

    private void StopWake()
    {
        try { _wake?.RecognizeAsyncCancel(); _wake?.Dispose(); } catch { }
        _wake = null;
    }

    private void OnWake(object? s, SpeechRecognizedEventArgs e)
    {
        if (e.Result.Grammar.Name != "wake" || e.Result.Confidence < _cfg.Current.Voice.WakeConfidence) return;
        Log.Info($"Wake word '{e.Result.Text}' ({e.Result.Confidence:0.00})");
        _ = Listen("voice");
    }

    // ---------------- one request ----------------
    /// <summary>Record one spoken request from the PC microphone and send it to Gemini.</summary>
    public async Task Listen(string source)
    {
        lock (_l) { if (_recording) return; _recording = true; }
        try
        {
            Assistant.Cancel();
            StopSpeaking();
            try { _wake?.RecognizeAsyncCancel(); } catch { }
            MicState = "recording"; Publish();
            Assistant.SetState("listening");
            var wav = await Record(TimeSpan.FromSeconds(Math.Clamp(_cfg.Current.Voice.MaxUtteranceSec, 3, 30)));
            MicState = "sending"; Publish();
            if (wav == null) { Assistant.SetState("ready"); _hub.Publish("toast", new { text = "I didn't hear anything." }); return; }
            await Assistant.Ask(null, wav, source);
        }
        catch (Exception ex) { Log.Error("Voice request failed", ex); _hub.Publish("toast", new { text = "Microphone error: " + ex.Message }); Assistant.SetState("ready"); }
        finally
        {
            lock (_l) _recording = false;
            if (_wake != null && _cfg.Current.Voice.WakeWordEnabled)
            {
                try { _wake.RecognizeAsync(RecognizeMode.Multiple); MicState = "wake-listening"; } catch { RestartWake(); }
            }
            else MicState = "off";
            Publish();
        }
    }

    /// <summary>16 kHz mono PCM. Stops 1.1 s after speech ends, or at the time limit. Returns null if it heard only silence.</summary>
    private async Task<byte[]?> Record(TimeSpan max)
    {
        var fmt = new WaveFormat(16000, 16, 1);
        using var ms = new MemoryStream();
        var done = new TaskCompletionSource();
        bool heard = false;
        var lastLoud = DateTime.UtcNow;
        var start = DateTime.UtcNow;
        double noise = 300; // adapts to the room
        using var wi = new WaveInEvent { WaveFormat = fmt, BufferMilliseconds = 50, DeviceNumber = Math.Clamp(_cfg.Current.Voice.MicDevice, 0, Math.Max(0, WaveInEvent.DeviceCount - 1)) };
        using (var writer = new WaveFileWriter(new IgnoreDisposeStream(ms), fmt))
        {
            wi.DataAvailable += (_, a) =>
            {
                writer.Write(a.Buffer, 0, a.BytesRecorded);
                double sum = 0; int n = a.BytesRecorded / 2;
                for (int i = 0; i < a.BytesRecorded; i += 2) { var v = BitConverter.ToInt16(a.Buffer, i); sum += v * (double)v; }
                var rms = n > 0 ? Math.Sqrt(sum / n) : 0;
                _hub.Publish("mic", new { level = Math.Min(1, rms / 6000) });
                var now = DateTime.UtcNow;
                if ((now - start).TotalMilliseconds < 300) { noise = Math.Max(150, rms); return; }
                if (rms > Math.Max(900, noise * 2.6)) { heard = true; lastLoud = now; }
                else if (!heard) noise = noise * 0.95 + rms * 0.05;
                if ((heard && (now - lastLoud).TotalMilliseconds > 1100) || now - start > max || (!heard && (now - start).TotalSeconds > 6)) done.TrySetResult();
            };
            wi.RecordingStopped += (_, _) => done.TrySetResult();
            wi.StartRecording();
            await done.Task;
            wi.StopRecording();
        }
        return heard ? ms.ToArray() : null;
    }

    // ---------------- speech output ----------------
    private void ApplyTts()
    {
        var v = _cfg.Current.Voice;
        try
        {
            if (!string.IsNullOrWhiteSpace(v.TtsVoice)) _tts.SelectVoice(v.TtsVoice);
            _tts.Volume = Math.Clamp(v.TtsVolume, 0, 100);
            _tts.Rate = Math.Clamp(v.TtsRate, -10, 10);
            _tts.SetOutputToDefaultAudioDevice();
        }
        catch (Exception ex) { Log.Warn("TTS setup: " + ex.Message); }
    }

    private TaskCompletionSource? _speaking;

    /// <summary>Speak and complete when finished, so the dashboard can start its "return to normal" timer.</summary>
    public async Task Speak(string text, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _speaking = tcs;
        void Done(object? s, SpeakCompletedEventArgs e) => tcs.TrySetResult();
        _tts.SpeakCompleted += Done;
        try
        {
            _tts.SpeakAsync(text);
            using var reg = ct.Register(() => { StopSpeaking(); tcs.TrySetResult(); });
            await tcs.Task;
        }
        finally { _tts.SpeakCompleted -= Done; }
    }

    public void StopSpeaking() { try { _tts.SpeakAsyncCancelAll(); } catch { } _speaking?.TrySetResult(); }

    public void Dispose() { StopWake(); _tts.Dispose(); }
}

/// <summary>Lets WaveFileWriter finish its header without closing our MemoryStream.</summary>
internal sealed class IgnoreDisposeStream(Stream inner) : Stream
{
    public override bool CanRead => inner.CanRead; public override bool CanSeek => inner.CanSeek; public override bool CanWrite => inner.CanWrite;
    public override long Length => inner.Length; public override long Position { get => inner.Position; set => inner.Position = value; }
    public override void Flush() => inner.Flush();
    public override int Read(byte[] b, int o, int c) => inner.Read(b, o, c);
    public override long Seek(long o, SeekOrigin s) => inner.Seek(o, s);
    public override void SetLength(long v) => inner.SetLength(v);
    public override void Write(byte[] b, int o, int c) => inner.Write(b, o, c);
    protected override void Dispose(bool disposing) { Flush(); }
}
