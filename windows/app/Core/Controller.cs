using System;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Murmur;

public enum Phase { Idle, Recording, Transcribing }

/// The dictation loop: hotkey → recorder (+ chunk pipeline) → engine → text pipeline → insert.
/// Everything here runs on the UI thread unless noted.
public sealed class Controller : INotifyPropertyChanged
{
    public static Controller Shared { get; private set; } = null!;

    public Prefs Prefs => Prefs.Shared;
    public readonly EngineManager Engines;
    public readonly HistoryStore History = new();
    public readonly OverlayController Overlay;
    public readonly AudioCapture Audio = new();
    public readonly Recorder Recorder = new();
    public readonly HotkeyMonitor Hotkey = new();
    readonly Dispatcher _ui;

    public event PropertyChangedEventHandler? PropertyChanged;
    void Notify([CallerMemberName] string n = "") => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));

    volatile int _phase;
    public Phase Phase { get => (Phase)_phase; private set { _phase = (int)value; Notify(); } }
    int? _lastLatencyMs;
    public int? LastLatencyMs { get => _lastLatencyMs; private set { _lastLatencyMs = value; Notify(); } }
    string _lastText = "";
    public string LastText { get => _lastText; private set { _lastText = value; Notify(); } }
    public bool MicAuthorized => !Audio.AccessDenied;
    public string MicDeviceName => Audio.ActiveDeviceName;
    string? _lastError;
    public string? LastError { get => _lastError; set { _lastError = value; Notify(); } }

    // Hotkey gesture state
    DateTime? _downAt, _lastTapAt;
    bool _lastTapHadSpeech = true, _locked, _ignoreNextUp;

    // Current utterance
    Live? _current;
    sealed class Live
    {
        public required string EngineID;
        public required ChunkPipeline Pipeline;
        public ForegroundApp? App;
        public CursorContext Context = CursorContext.Unknown;
        public DateTime? ReleasedAt, EndedAt, TextAt;
        public int SpeechMs;
    }

    /// A rewrite in flight: Esc types the plain words straight away instead of waiting for the prompt.
    volatile Tuple<Guid, Action>? _rewriting;

    DispatcherTimer? _coldMicStop;
    readonly DispatcherTimer _housekeeping;
    bool _micSleeping;

    public Controller(Dispatcher ui)
    {
        _ui = ui;
        Shared = this;
        Engines = new EngineManager();
        Overlay = new OverlayController();
        _housekeeping = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
    }

    // MARK: lifecycle

    public void Boot()
    {
        Sounds.Warm();
        Audio.OnSamples = s => { if (!_simulating) Recorder.Feed(s); };
        Audio.OnError = m => _ui.BeginInvoke(() => LastError = m);
        Audio.StateChanged += () => _ui.BeginInvoke(() => { Notify(nameof(MicAuthorized)); Notify(nameof(MicDeviceName)); });
        Recorder.OnLevel = rms => Overlay.PushLevel(rms);
        Hotkey.OnDown = () => _ui.BeginInvoke(HotkeyDown, DispatcherPriority.Send);
        Hotkey.OnUp = () => _ui.BeginInvoke(HotkeyUp, DispatcherPriority.Send);
        Hotkey.OnKeyDown = OtherKey;
        Hotkey.OnUserPaste = TextInserter.RestoreNow;
        Log.Write($"boot root={Paths.Root} pid={Environment.ProcessId}");
        ApplyPrefs();
        Prefs.Changed += OnPrefChanged;

        // After an update, engines still running from before would serve the old code: stop those, and start them
        // again only once the old process has let go of its port.
        var updated = EngineSpec.All.Where(e => (Paths.ChangedEngines.Contains(e.Id) || Paths.ChangedEngines.Contains("*"))
                                                && EngineManager.IsListening(e.Port)).ToList();
        foreach (var e in updated) { Log.Write($"engine {e.Id} updated; restarting it"); Engines.Stop(e.Id); }
        var ok = Hotkey.Install();
        Log.Write($"hotkey hook installed={ok} key={Prefs.Hotkey.Label}");
        if (Prefs.WarmMic) Audio.Start();
        _ = StartEnginesWhenFree(updated.Select(e => e.Port).ToList());

        SystemEvents.SessionSwitch += (_, e) => _ui.BeginInvoke(() =>
        {
            if (e.Reason == SessionSwitchReason.SessionLock) { if (Phase == Phase.Idle) Audio.Stop(); }
            else if (e.Reason == SessionSwitchReason.SessionUnlock && Prefs.WarmMic) Audio.Start();
        });
        SystemEvents.PowerModeChanged += (_, e) => _ui.BeginInvoke(() =>
        {
            if (e.Mode == PowerModes.Suspend) Audio.Stop();
            else if (e.Mode == PowerModes.Resume && Prefs.WarmMic) { Audio.Restart(); Engines.Start(Prefs.EngineID); }
        });
        _housekeeping.Tick += (_, _) => Housekeeping();
        _housekeeping.Start();
        // UI Automation's first call is slow; pay for it now rather than on the first dictation.
        Task.Run(() => TextInserter.ReadContext(null, 2000));
    }

    async Task StartEnginesWhenFree(System.Collections.Generic.List<int> ports)
    {
        for (var i = 0; i < 40 && ports.Any(p => EngineManager.IsListening(p)); i++) await Task.Delay(150);
        // A health check from before the old engines stopped can still say "Ready", and Start would then do nothing.
        await Task.WhenAll(EngineSpec.All.Where(e => ports.Contains(e.Port)).Select(e => Engines.Refresh(e.Id)));
        Engines.Start(Prefs.EngineID);
        _enginesBooted = true;
        if (Prefs.KeepAllWarm) await WarmOthers();
    }

    bool _enginesBooted, _warmingOthers;

    /// "Keep all models loaded": one at a time, after the model you dictate with is at full speed. Loading all of
    /// them together at login made that one take minutes.
    async Task WarmOthers()
    {
        if (_warmingOthers || !_enginesBooted) return;
        _warmingOthers = true;
        try
        {
            foreach (var next in EngineSpec.All.OrderByDescending(e => e.Id == Prefs.EngineID).ToList())
            {
                if (!Prefs.KeepAllWarm) return;
                if (Engines.State(next.Id).Status is EngineStatus.NotInstalled or EngineStatus.Installing or EngineStatus.Failed) continue;
                if (!await Engines.WaitReady(next.Id)) continue;
                for (var i = 0; i < 600 && Engines.IsOptimizing(next.Id); i++) await Task.Delay(1000);
            }
        }
        finally { _warmingOthers = false; }
    }

    public void Shutdown()
    {
        Engines.StopOwned();
        Hotkey.Uninstall();
        Audio.Stop();
        Prefs.SaveNow();
    }

    string _lastDevice = "\0";
    bool? _lastWarm;

    void OnPrefChanged(string name)
    {
        if (name == nameof(Prefs.EngineID)) _ui.BeginInvoke(() => SwitchEngine(Prefs.EngineID));
        _ui.BeginInvoke(ApplyPrefs);
    }

    void ApplyPrefs()
    {
        Hotkey.Spec = Prefs.Hotkey;
        Recorder.PreRollSamples = Prefs.PreRollMs * Recorder.Rate / 1000;
        Recorder.Chunking = Prefs.Chunking;
        if (_lastDevice != Prefs.InputDeviceID || _lastWarm != Prefs.WarmMic)
        {
            var first = _lastWarm == null;
            _lastDevice = Prefs.InputDeviceID;
            _lastWarm = Prefs.WarmMic;
            Audio.DeviceId = Prefs.InputDeviceID;
            if (!first)
            {
                if (Prefs.WarmMic) Audio.Restart();
                else if (Phase == Phase.Idle) Audio.Stop();
            }
        }
        if (Prefs.KeepAllWarm) _ = WarmOthers();
    }

    async void SwitchEngine(string id)
    {
        Engines.Start(id);
        if (Prefs.KeepAllWarm) return;
        // Free the others once the new one is ready (keeps GPU memory down).
        await Engines.WaitReady(id);
        foreach (var e in EngineSpec.All)
            if (e.Id != id && Prefs.EngineID == id && _current?.EngineID != e.Id
                && Engines.State(e.Id).Status is not (EngineStatus.Offline or EngineStatus.NotInstalled or EngineStatus.Installing))
                Engines.Stop(e.Id);
    }

    /// Every second: retry a blocked mic, and let a warm mic sleep while you're away so Windows can sleep too.
    void Housekeeping()
    {
        if (Prefs.WarmMic && !Audio.IsRunning && Audio.AccessDenied && Phase == Phase.Idle && DateTime.Now.Second % 3 == 0) Audio.Start();
        if (!Prefs.WarmMic || !Prefs.MicSleeps) { _micSleeping = false; return; }
        var idle = Native.IdleMilliseconds();
        if (!_micSleeping && idle > 10 * 60 * 1000 && Audio.IsRunning && Phase == Phase.Idle)
        {
            _micSleeping = true;
            Audio.Stop();
            Log.Write("no input for 10 min: microphone sleeping");
        }
        else if (_micSleeping && idle < 3000)
        {
            _micSleeping = false;
            Audio.Start();
        }
    }

    public bool LaunchAtLogin
    {
        get
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
            return k?.GetValue("Murmur") is string;
        }
        set
        {
            try
            {
                using var k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
                if (value) k.SetValue("Murmur", $"\"{Environment.ProcessPath}\" --background");
                else k.DeleteValue("Murmur", false);
            }
            catch (Exception e) { LastError = "Launch at login: " + e.Message; }
            Notify();
        }
    }

    public static void OpenMicPrivacySettings() =>
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:privacy-microphone") { UseShellExecute = true });

    // MARK: hotkey gestures

    // Double-tap for hands-free: a quick, silent tap, then another press soon after.
    // Generous enough to hit every time, strict enough that a held dictation or a tapped word never locks.
    public const double TapMaxSeconds = 0.35;     // a press this short counts as a tap
    public const double DoubleTapWindow = 0.5;    // the second press must start within this of the tap's release

    bool _tapVerdictPending;   // the recorder hasn't said yet whether the last tap had speech
    bool _lockCandidate;       // pressed again inside the window before that verdict arrived
    bool _candidateReleased;   // ...and already let go of that second press

    void HotkeyDown()
    {
        if (_locked)
        {  // hands-free: the next press stops
            _locked = false;
            _ignoreNextUp = true;
            StopAndInsert();
            return;
        }
        if (Phase == Phase.Recording) return;
        var inWindow = Prefs.DoubleTapLock && _lastTapAt is { } t && (DateTime.Now - t).TotalSeconds < DoubleTapWindow;
        _lastTapAt = null;
        if (inWindow && !_tapVerdictPending && !_lastTapHadSpeech)
        {
            Log.Write("double-tap: hands-free");
            EnterHandsFree(keyIsDown: true);
            return;
        }
        _downAt = DateTime.Now;
        _locked = false;
        _ignoreNextUp = false;
        _lockCandidate = inWindow && _tapVerdictPending;  // decide when the verdict lands (a few ms away)
        _candidateReleased = false;
        StartRecording();
    }

    void EnterHandsFree(bool keyIsDown)
    {
        _downAt = null;
        _lockCandidate = false;
        if (Phase != Phase.Recording) StartRecording();
        if (Phase != Phase.Recording) return;  // couldn't start (no model, no mic)
        _locked = true;
        _ignoreNextUp = keyIsDown;   // releasing this press mustn't stop it
        Overlay.SetLocked(true);
    }

    /// The recorder's answer for the last quick tap (UI thread).
    void TapVerdict(bool hadSpeech)
    {
        _tapVerdictPending = false;
        _lastTapHadSpeech = hadSpeech;
        if (!_lockCandidate) return;
        _lockCandidate = false;
        if (!hadSpeech && Phase == Phase.Recording)
        {
            Log.Write("double-tap: hands-free (decided after the second press)");
            EnterHandsFree(keyIsDown: !_candidateReleased);
        }
        else if (_candidateReleased && Phase == Phase.Recording)
        {
            StopAndInsert();  // the first tap had a word in it: the second press was an ordinary short dictation
        }
    }

    void HotkeyUp()
    {
        if (_ignoreNextUp) { _ignoreNextUp = false; return; }
        if (Phase != Phase.Recording || _downAt is not { } d) return;
        if (_lockCandidate)
        {   // wait for the tap verdict before deciding whether this press locked
            _candidateReleased = true;
            return;
        }
        _downAt = null;
        // No minimum: a quick tap with a word in it ("yo") is transcribed like any other.
        var quick = (DateTime.Now - d).TotalSeconds < TapMaxSeconds;
        _lastTapAt = quick ? DateTime.Now : null;
        _tapVerdictPending = quick;
        StopAndInsert(quick);
    }

    /// Other keys (hook thread). Returns true to swallow.
    bool OtherKey(int vk)
    {
        if (vk == 0x1B && _rewriting is { } r)
        {  // Esc during "Writing prompt": type the plain words now
            _rewriting = null;
            _ui.BeginInvoke(r.Item2);
            return true;
        }
        if (Phase != Phase.Recording) return false;
        if (vk == 0x1B)
        {  // Esc cancels
            _ui.BeginInvoke(() => { _locked = false; Cancel("Cancelled"); });
            return true;
        }
        // Holding the hotkey and pressing another key = a shortcut, not dictation.
        if (!_locked) _ui.BeginInvoke(() => Cancel(null));
        return false;
    }

    // MARK: utterance

    void StartRecording()
    {
        var engineID = Prefs.EngineID;
        var st = Engines.State(engineID);
        if (st.Status == EngineStatus.NotInstalled)
        {
            Overlay.Set(OverlayState.Error($"Install {EngineSpec.Get(engineID).Name} from the Murmur window first"), 2.5);
            return;
        }
        if (st.Status == EngineStatus.Installing) { Overlay.Set(OverlayState.Message("Installing: " + st.Detail), 2); return; }
        _coldMicStop?.Stop();
        _micSleeping = false;
        if (!Audio.IsRunning) Audio.Start();
        if (Audio.AccessDenied)
        {
            Overlay.Set(OverlayState.Error("Windows is blocking the microphone: Settings › Privacy › Microphone"), 3);
            return;
        }
        var lang = Prefs.Language;
        var verbatim = Prefs.Verbatim;
        var vocab = Prefs.Vocabulary;
        var isWhisper = engineID == "whisper";
        var engines = Engines;
        var pipeline = new ChunkPipeline((audio, previous) =>
        {
            // Whisper takes a prompt: vocabulary plus the text so far keeps names and style consistent.
            var prompt = isWhisper ? vocab + (previous.Length == 0 ? "" : ". " + (previous.Length > 400 ? previous[^400..] : previous)) : "";
            return engines.Transcribe(engineID, audio, lang, verbatim, prompt);
        });
        var live = new Live { EngineID = engineID, Pipeline = pipeline, App = ForegroundApp.Current() };
        _current = live;
        if (Prefs.ShowPartial)
            pipeline.OnPartial = text => _ui.BeginInvoke(() =>
            {
                // Live words are for long dictations while you're still talking; never flash them after release.
                if (_current == live && live.ReleasedAt == null) Overlay.SetPartial(text);
            });
        Recorder.Begin(chunk => pipeline.Submit(chunk));
        Engines.Prime(engineID);
        Phase = Phase.Recording;
        Overlay.Set(OverlayState.Listening);
        if (Prefs.Sounds) Sounds.PlayStart();
        if (st.Status != EngineStatus.Ready) Engines.Start(engineID);

        // Read the cursor context now, off the UI thread, so release costs nothing.
        var app = live.App;
        Task.Run(() =>
        {
            var ctx = TextInserter.ReadContext(app);
            _ui.BeginInvoke(() => live.Context = ctx);
        });
    }

    void Cancel(string? message)
    {
        if (Phase != Phase.Recording) return;
        Recorder.Cancel();
        _current = null;
        Phase = Phase.Idle;
        _locked = false;
        if (message == null) Overlay.Set(OverlayState.Hidden);
        else Overlay.Set(OverlayState.Message(message), 0.8);
        ScheduleColdMicStop();
    }

    void StopAndInsert(bool quickTap = false)
    {
        if (Phase != Phase.Recording || _current is not { } live) return;
        live.ReleasedAt = DateTime.Now;
        Overlay.SetPartial("");
        Phase = Phase.Transcribing;
        if (Prefs.Sounds) Sounds.PlayStop();
        var state = Engines.State(live.EngineID);
        Overlay.Set(state.Status == EngineStatus.Ready ? OverlayState.Transcribing : OverlayState.Loading(EngineSpec.Get(live.EngineID).Name));

        // A quick tap is answered at once (no tail), so a fast second press already knows whether it locked.
        Recorder.End(quickTap ? 0 : Prefs.TailMs, ending =>
        {
            live.EndedAt = DateTime.Now;
            live.SpeechMs = ending.SpeechMs;
            Log.Write($"utterance audio={ending.AllAudio.Length / 16000.0:F1}s voiced={ending.SpeechMs}ms speech={ending.AnySpeech}");
            if (quickTap) _ui.BeginInvoke(() => TapVerdict(ending.TapHadSpeech), DispatcherPriority.Send);
            // A quick tap only counts what was said while the key was down: talk just before tapping isn't typed.
            var speech = quickTap ? ending.TapHadSpeech : ending.AnySpeech;
            if (speech && (ending.FinalHasSpeech || live.Pipeline.ChunkCount == 0))
                live.Pipeline.Submit(ending.FinalChunk);
            Task.Run(async () =>
            {
                var raw = await live.Pipeline.Finish();
                live.TextAt = DateTime.Now;
                _ = _ui.BeginInvoke(() => Finish(live, raw, ending.AllAudio, speech));
            });
        });
    }

    static readonly string[] Hallucinations =
    {
        "thank you", "thanks for watching", "thank you for watching", "thanks", "you", "bye", "so",
        "yeah", "yes", "yep", "okay", "ok", "oh", "hmm", "mm", "mhm", "uh", "um", "ah", "i", "mm hmm", "mm hm", "uh huh", "hmm hmm",
    };

    void Finish(Live live, string raw, float[] audio, bool anySpeech)
    {
        try { FinishCore(live, raw, audio, anySpeech); }
        finally
        {
            if (_current == live) { _current = null; Phase = Phase.Idle; }
            ScheduleColdMicStop();
        }
    }

    void FinishCore(Live live, string raw, float[] audio, bool anySpeech)
    {
        if (live.Pipeline.Error is { } err && raw.Length == 0)
        {
            Overlay.Set(OverlayState.Error(err), 3);
            LastError = err;
            return;
        }
        // Whisper-family models invent these on silence or noise; drop them when the clip had little speech.
        if (Hallucinations.Contains(TextPipeline.Normalize(raw)) && live.SpeechMs < 300 && live.Pipeline.ChunkCount <= 1)
        {
            Log.Write($"dropped likely hallucination ({raw.Length} chars)");
            Overlay.Set(OverlayState.Message("Didn't catch that"), 1.0);
            return;
        }
        if (!anySpeech || raw.Trim().Length == 0)
        {
            if (_current != null && _current != live) return;  // a newer dictation (e.g. the hands-free one) owns the pill
            // A silent tap is likely the first half of a double-tap: stay quiet.
            if (_lastTapAt != null && (!_lastTapHadSpeech || !anySpeech)) Overlay.Set(OverlayState.Hidden);
            else Overlay.Set(OverlayState.Message("No speech heard"), 1.0);
            return;
        }
        var exe = live.App?.Exe;
        var cleaned = TextPipeline.Process(raw, Prefs, live.Context, exe);
        var wantsPrompt = Prefs.PromptEnabled && TextPipeline.StyleFor(exe, Prefs) == WritingStyle.Prompt;
        if (wantsPrompt && TextPipeline.PlainPrefix(cleaned) is { } plain)
        {  // "plain, …": this one stays as spoken
            Deliver(plain, raw, audio, live, null);
            return;
        }
        var longEnough = cleaned.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length >= 6;  // "yes", "continue" stay as they are
        if (wantsPrompt && longEnough && AIRewriter.Shared.IsReady && TextPipeline.SnippetFor(raw, Prefs.Snippets) == null)
        {
            Overlay.Set(OverlayState.Rewriting);
            var started = DateTime.Now;
            var id = Guid.NewGuid();
            _rewriting = Tuple.Create(id, (Action)(() =>
            {
                Log.Write("rewrite skipped with Esc");
                Deliver(cleaned, raw, audio, live, null);
            }));
            _ = RunRewrite(id, cleaned, raw, audio, live, started);
            return;
        }
        Deliver(cleaned, raw, audio, live, null);
    }

    async Task RunRewrite(Guid id, string cleaned, string raw, float[] audio, Live live, DateTime started)
    {
        string text; string? note = null;
        try { text = await AIRewriter.Shared.Rewrite(cleaned); }
        catch (Exception e)
        {
            Log.Write($"rewrite failed: {e.Message}");
            text = cleaned;
            note = "Prompt rewrite failed: " + e.Message;
        }
        Log.Write($"rewrite {(note == null ? "ok" : "fell back")} in {(DateTime.Now - started).TotalMilliseconds:F0} ms ({cleaned.Length} → {text.Length} chars)");
        if (_rewriting?.Item1 != id) return;  // Esc already typed the plain words
        _rewriting = null;
        Deliver(text, raw, audio, live, note);
    }

    void Deliver(string text, string raw, float[] audio, Live live, string? note)
    {
        if (_testNoInsert) { Log.Write("test: would insert (skipped)"); Overlay.Set(OverlayState.Hidden); return; }
        LastText = text;
        InsertWhenKeysReleased(text, DateTime.Now.AddSeconds(3), () =>
        {
            var released = live.ReleasedAt ?? DateTime.Now;
            var latency = (DateTime.Now - released).TotalMilliseconds;
            int Ms(DateTime? d) => d is { } x ? (int)(x - released).TotalMilliseconds : -1;
            Log.Write($"latency total={latency:F0} audio_done={Ms(live.EndedAt)} text={Ms(live.TextAt)} engine={live.Pipeline.EngineMs:F0} chunks={live.Pipeline.ChunkCount} audio_s={audio.Length / 16000.0:F1}");
            LastLatencyMs = (int)Math.Round(latency);
            if (note != null) Overlay.Set(OverlayState.Error(note), 2.5);
            else Overlay.Set(OverlayState.Done((int)Math.Round(latency)), 0.9);
            History.Add(new HistoryEntry
            {
                EngineID = live.EngineID, Text = text, RawText = raw,
                AudioSeconds = audio.Length / (double)Recorder.Rate, EngineMs = live.Pipeline.EngineMs, LatencyMs = latency,
                Chunks = live.Pipeline.ChunkCount, AppName = live.App?.Name, Exe = live.App?.Exe, AppPath = live.App?.Path, HasAudio = Prefs.SaveAudio,
            }, Prefs.SaveAudio ? audio : null);
        });
    }

    /// Never paste while a modifier is physically down: Alt+Ctrl+V is not Ctrl+V.
    void InsertWhenKeysReleased(string text, DateTime deadline, Action done)
    {
        if ((Hotkey.IsDown || (Hotkey.Held & ~ModBits.Ctrl) != ModBits.None) && DateTime.Now < deadline)
        {
            var t = new DispatcherTimer(DispatcherPriority.Send) { Interval = TimeSpan.FromMilliseconds(10) };
            t.Tick += (_, _) => { t.Stop(); InsertWhenKeysReleased(text, deadline, done); };
            t.Start();
            return;
        }
        TextInserter.Insert(text, Prefs.InsertMethod, Prefs.RestoreClipboard);
        done();
    }

    void ScheduleColdMicStop()
    {
        if (Prefs.WarmMic) return;
        _coldMicStop?.Stop();
        _coldMicStop = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
        _coldMicStop.Tick += (_, _) =>
        {
            _coldMicStop?.Stop();
            if (Phase == Phase.Idle && !Prefs.WarmMic) Audio.Stop();
        };
        _coldMicStop.Start();
    }

    // MARK: end-to-end test

    volatile bool _simulating;

    /// Runs the real dictation path (press → recorder → engine → text pipeline → paste → history) with a speech
    /// file standing in for the microphone, fed at real-time speed. `Murmur.exe --page simulate:<file.wav>`.
    public async void SimulateDictation(string wavPath)
    {
        float[] audio;
        try
        {
            using var r = new NAudio.Wave.WaveFileReader(wavPath);
            var sp = NAudio.Wave.WaveExtensionMethods.ToSampleProvider(r);
            var buf = new float[r.SampleCount * r.WaveFormat.Channels];
            audio = buf[..sp.Read(buf, 0, buf.Length)];
        }
        catch (Exception e) { Log.Write($"simulate: {e.Message}"); return; }
        Log.Write($"simulate: {audio.Length / 16000.0:F1}s from {System.IO.Path.GetFileName(wavPath)}");
        _simulating = true;
        try
        {
            HotkeyDown();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            for (var i = 0; i < audio.Length; i += 160)
            {
                Recorder.Feed(audio[i..Math.Min(i + 160, audio.Length)]);
                var wait = (i + 160) / 16.0 - sw.Elapsed.TotalMilliseconds;
                if (wait > 1) await Task.Delay(TimeSpan.FromMilliseconds(wait));
            }
            // A short silent tail, as a real mic would deliver after release.
            for (var i = 0; i < 10; i++) Recorder.Feed(new float[160]);
            _downAt = DateTime.Now.AddSeconds(-1);
            HotkeyUp();
            await Task.Delay(Prefs.TailMs + 50);
        }
        finally { _simulating = false; }
    }

    // MARK: gesture test (`Murmur.exe --page gesture-test`)

    volatile bool _testNoInsert;
    volatile int _feedMode;   // 0 quiet room noise, 1 speech
    float[]? _speech;
    int _speechPos;

    /// Drives real press/release sequences through the hotkey logic with simulated audio, and checks which ones
    /// went hands-free. Nothing is typed. Results go to logs\gesture-test.txt.
    public async void RunGestureTest()
    {
        var report = new System.Text.StringBuilder();
        try
        {
            var wav = System.IO.Path.Combine(Paths.Bench, "short.wav");
            using (var r = new NAudio.Wave.WaveFileReader(wav))
            {
                var sp = NAudio.Wave.WaveExtensionMethods.ToSampleProvider(r);
                var buf = new float[r.SampleCount];
                _speech = buf[..sp.Read(buf, 0, buf.Length)];
            }
            _simulating = true;
            _testNoInsert = true;
            var feeding = true;
            var rng = new Random(7);
            var feeder = Task.Run(async () =>
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                long n = 0;
                while (feeding)
                {
                    var f = new float[160];
                    for (var i = 0; i < 160; i++)
                        f[i] = _feedMode == 1 && _speech != null ? _speech[(_speechPos++) % _speech.Length] : (float)((rng.NextDouble() - 0.5) * 0.004);
                    Recorder.Feed(f);
                    n++;
                    var wait = n * 10 - sw.Elapsed.TotalMilliseconds;
                    if (wait > 1) await Task.Delay(TimeSpan.FromMilliseconds(wait));
                }
            });
            await Task.Delay(500);  // fill the pre-roll

            async Task Reset()
            {
                if (Phase == Phase.Recording) { _locked = false; _ignoreNextUp = false; _lockCandidate = false; Cancel(null); }
                _feedMode = 0;
                await Task.Delay(900);  // let any transcription finish and the tap window expire
                _lastTapAt = null; _tapVerdictPending = false; _lastTapHadSpeech = true;
            }
            async Task Press(int ms, bool speech = false)
            {
                if (speech) { _speechPos = 1600; _feedMode = 1; }  // start just before the first word
                HotkeyDown();
                await Task.Delay(ms);
                HotkeyUp();
                _feedMode = 0;
            }

            var cases = new (string Name, bool WantLock, Func<Task> Run)[]
            {
                ("silent tap 120 ms, press again after 200 ms", true, async () => { await Press(120); await Task.Delay(200); await Press(700); }),
                ("silent tap 100 ms, press again after 30 ms (very fast)", true, async () => { await Press(100); await Task.Delay(30); await Press(700); }),
                ("silent tap 150 ms, very fast short second tap (60 ms)", true, async () => { await Press(150); await Task.Delay(40); await Press(60); }),
                ("silent tap 330 ms (slow tap), press again after 450 ms", true, async () => { await Press(330); await Task.Delay(450); await Press(500); }),
                ("talking right before a silent tap, then press again", true, async () => { _speechPos = 1600; _feedMode = 1; await Task.Delay(500); _feedMode = 0; await Press(110); await Task.Delay(150); await Press(600); }),
                ("silent tap, second press after 700 ms (too late)", false, async () => { await Press(120); await Task.Delay(700); await Press(600); }),
                ("a held dictation (600 ms), then a quick press", false, async () => { await Press(600, speech: true); await Task.Delay(150); await Press(600); }),
                ("tap with a word in it, then a quick press", false, async () => { await Press(320, speech: true); await Task.Delay(120); await Press(600); }),
                ("one silent tap on its own", false, async () => { await Press(120); await Task.Delay(800); }),
            };
            var fails = 0;
            foreach (var (name, want, run) in cases)
            {
                var hits = 0;
                for (var i = 0; i < 5; i++)
                {
                    await Reset();
                    await run();
                    await Task.Delay(120);
                    var locked = _locked && Phase == Phase.Recording;
                    if (locked == want) hits++;
                }
                if (hits != 5) fails++;
                report.AppendLine($"{(hits == 5 ? "ok  " : "FAIL")} {hits}/5  {(want ? "locks    " : "no lock  ")} {name}");
            }
            await Reset();
            report.AppendLine(fails == 0 ? "ALL PASSED" : $"{fails} FAILED");
            feeding = false;
            await feeder;
        }
        catch (Exception e) { report.AppendLine("error: " + e); }
        finally
        {
            _simulating = false;
            _testNoInsert = false;
            _feedMode = 0;
            System.IO.File.WriteAllText(System.IO.Path.Combine(Paths.Logs, "gesture-test.txt"), report.ToString());
            Log.Write("gesture test done");
        }
    }

    // MARK: re-transcribe / compare (History page)

    Task _benchTail = Task.CompletedTask;

    /// Benchmarks run one at a time so models never compete for the GPU.
    public Task<(string Text, double Ms)?> Benchmark(HistoryEntry entry, string engine)
    {
        var prev = _benchTail;
        var job = RunAfter(prev, () => Retranscribe(entry, engine, 2));
        _benchTail = job;
        return job;
    }

    static async Task<T> RunAfter<T>(Task prev, Func<Task<T>> f)
    {
        try { await prev; } catch { }
        return await f();
    }

    /// Transcribes a saved clip. With timedRuns > 0, first does an untimed warm-up pass and reports the
    /// fastest of the timed passes: steady-state speed, not load or first-run cost.
    public async Task<(string Text, double Ms)?> Retranscribe(HistoryEntry entry, string id, int timedRuns = 0)
    {
        var audio = History.LoadAudio(entry.Id);
        if (audio == null) return null;
        var wasUp = Engines.State(id).Status is EngineStatus.Ready or EngineStatus.Starting;
        try
        {
            if (!await Engines.WaitReady(id)) return null;
            var prompt = id == "whisper" ? Prefs.Vocabulary : "";
            TranscribeResult r;
            try { r = await Engines.Transcribe(id, audio, Prefs.Language, Prefs.Verbatim, prompt); }
            catch { return null; }
            if (timedRuns > 0)
            {
                var best = double.PositiveInfinity;
                for (var i = 0; i < timedRuns; i++)
                {
                    try { r = await Engines.Transcribe(id, audio, Prefs.Language, Prefs.Verbatim, prompt); best = Math.Min(best, r.EngineMs); }
                    catch { }
                }
                if (!double.IsInfinity(best)) r = r with { EngineMs = best };
            }
            return (TextPipeline.Process(r.Text, Prefs, CursorContext.Unknown), r.EngineMs);
        }
        finally
        {
            if (!wasUp && id != Prefs.EngineID && !Prefs.KeepAllWarm) Engines.Stop(id);
        }
    }
}
