using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Murmur;

/// A serial work queue on its own high-priority thread (the macOS DispatchQueue equivalent).
public sealed class SerialQueue
{
    readonly BlockingCollection<Action> _q = new();

    public SerialQueue(string name, ThreadPriority priority = ThreadPriority.AboveNormal)
    {
        var t = new Thread(() =>
        {
            foreach (var a in _q.GetConsumingEnumerable())
            {
                try { a(); }
                catch (Exception e) { Log.Write($"{name} queue error: {e}"); }
            }
        }) { IsBackground = true, Name = name, Priority = priority };
        t.Start();
    }

    public void Post(Action a) => _q.Add(a);

    public void PostAfter(int ms, Action a)
    {
        if (ms <= 0) { Post(a); return; }
        Task.Delay(ms).ContinueWith(_ => Post(a));
    }
}

/// Owns the pre-roll ring and the current utterance. Everything runs on `Queue`.
///
/// While you hold the key it watches for pauses; each pause after a few seconds of speech hands a finished
/// chunk to `onChunk` so the engine transcribes it while you keep talking. On release only the audio after
/// the last pause is left to transcribe.
public sealed class Recorder
{
    public const int Rate = 16000;
    public readonly SerialQueue Queue = new("murmur.recorder", ThreadPriority.Highest);

    // Tunables (set from prefs, read on the queue)
    public volatile int PreRollSamples = 4800;
    public volatile bool Chunking = true;

    // Pre-roll ring: the last 2 s of audio, always filled while the mic is warm.
    readonly float[] _ring = new float[32000];
    int _ringPos, _ringFilled;

    Utterance? _utterance;
    public Action<float>? OnLevel;

    sealed class Utterance
    {
        public readonly List<float> Samples = new(Rate * 30);
        public int Committed;               // samples before this index are already sent as chunks
        public readonly List<float> FrameRMS = new();
        public readonly List<float> PendingFrame = new();
        public int SilentRun, SpeechSinceCommit, SpeechTotal, Run, LongestRun, LongestRunSinceCommit;
        public int PreRollFrames = int.MaxValue;   // frames before the key went down (set once the pre-roll is analysed)
        public int LongestRunAfterPress;           // speech heard after the press, ignoring the pre-roll
        public float NoiseFloor = 0.003f;
        public required Action<float[]> OnChunk;
    }

    const int Frame = 320;                   // 20 ms
    const int MinChunkSamples = 4 * Rate;    // don't cut before 4 s of audio
    // 600 ms of silence = a pause. Breaths and thinking pauses inside a sentence run 300-500 ms;
    // cutting there made the model close a sentence mid-thought ("pump out. As many reps").
    const int PauseFrames = 30;
    const int ForceCutSamples = 25 * Rate;   // cut at the quietest point if no pause by 25 s

    /// Real speech is sustained: at least 5 consecutive voiced frames (100 ms). Clicks, breaths and
    /// headset hiss are one or two frames, so a silent hold never reaches the model.
    public const int MinSpeechRun = 5;

    public void Feed(float[] s) => Queue.Post(() => FeedNow(s));

    void FeedNow(float[] s)
    {
        foreach (var x in s)
        {
            _ring[_ringPos] = x;
            _ringPos = (_ringPos + 1) % _ring.Length;
        }
        _ringFilled = Math.Min(_ring.Length, _ringFilled + s.Length);

        var u = _utterance;
        if (u == null) return;
        float sum = 0;
        foreach (var x in s) sum += x * x;
        OnLevel?.Invoke(s.Length == 0 ? 0 : MathF.Sqrt(sum / s.Length));
        u.Samples.AddRange(s);
        u.PendingFrame.AddRange(s);
        DrainFrames(u);
    }

    void DrainFrames(Utterance u)
    {
        var pos = 0;
        while (u.PendingFrame.Count - pos >= Frame)
        {
            float fs = 0;
            for (var i = 0; i < Frame; i++) { var x = u.PendingFrame[pos + i]; fs += x * x; }
            pos += Frame;
            AnalyzeFrame(u, MathF.Sqrt(fs / Frame));
        }
        if (pos > 0) u.PendingFrame.RemoveRange(0, pos);
    }

    void AnalyzeFrame(Utterance u, float rms)
    {
        u.FrameRMS.Add(rms);
        // Adaptive noise floor: drops instantly, rises slowly.
        u.NoiseFloor = rms < u.NoiseFloor ? rms : u.NoiseFloor + (rms - u.NoiseFloor) * 0.002f;
        u.NoiseFloor = MathF.Max(u.NoiseFloor, 0.0004f);
        var speech = rms > MathF.Max(u.NoiseFloor * 3.2f, 0.006f);
        if (speech)
        {
            u.SilentRun = 0;
            u.SpeechSinceCommit++;
            u.SpeechTotal++;
            u.Run++;
            u.LongestRun = Math.Max(u.LongestRun, u.Run);
            u.LongestRunSinceCommit = Math.Max(u.LongestRunSinceCommit, u.Run);
            if (u.FrameRMS.Count > u.PreRollFrames) u.LongestRunAfterPress = Math.Max(u.LongestRunAfterPress, Math.Min(u.Run, u.FrameRMS.Count - u.PreRollFrames));
        }
        else
        {
            u.SilentRun++;
            u.Run = 0;
        }
        if (!Chunking) return;
        var end = u.FrameRMS.Count * Frame;
        var pending = end - u.Committed;
        if (u.SilentRun == PauseFrames && pending >= MinChunkSamples && u.SpeechSinceCommit >= 25)
        {
            Cut(u, end - (PauseFrames / 2) * Frame);  // cut in the middle of the pause
        }
        else if (pending >= ForceCutSamples)
        {
            // No pause: cut at the quietest frame of the last 3 s.
            const int lastFrames = 150;
            var startF = Math.Max(u.Committed / Frame, u.FrameRMS.Count - lastFrames);
            int best = startF; var bestV = float.MaxValue;
            for (var i = startF; i < u.FrameRMS.Count; i++)
                if (u.FrameRMS[i] < bestV) { bestV = u.FrameRMS[i]; best = i; }
            Cut(u, best * Frame + Frame / 2);
        }
    }

    static void Cut(Utterance u, int idx)
    {
        idx = Math.Min(Math.Max(idx, u.Committed), u.Samples.Count);
        if (idx <= u.Committed) return;
        var chunk = u.Samples.GetRange(u.Committed, idx - u.Committed).ToArray();
        u.Committed = idx;
        u.SpeechSinceCommit = 0;
        u.LongestRunSinceCommit = 0;
        u.OnChunk(chunk);
    }

    /// Starts an utterance seeded with the pre-roll. `onChunk` runs on the recorder queue.
    public void Begin(Action<float[]> onChunk) => Queue.Post(() =>
    {
        var u = new Utterance { OnChunk = onChunk };
        var n = Math.Min(PreRollSamples, _ringFilled);
        if (n > 0)
        {
            var pre = new float[n];
            var start = (_ringPos - n + _ring.Length) % _ring.Length;
            for (var i = 0; i < n; i++) pre[i] = _ring[(start + i) % _ring.Length];
            u.Samples.AddRange(pre);
            u.PendingFrame.AddRange(pre);  // run VAD over the pre-roll too, so speech in it counts
            DrainFrames(u);
        }
        u.PreRollFrames = u.FrameRMS.Count;
        _utterance = u;
    });

    /// TapHadSpeech: speech while the key was down (not in the pre-roll), which decides whether a quick tap
    /// was a silent first half of a double-tap.
    public sealed record Ending(float[] FinalChunk, bool FinalHasSpeech, float[] AllAudio, bool AnySpeech, int SpeechMs, bool TapHadSpeech);

    /// Ends the utterance after `tailMs` more audio and returns what's left to transcribe (on the queue).
    public void End(int tailMs, Action<Ending> completion) => Queue.PostAfter(Math.Max(0, tailMs), () =>
    {
        var u = _utterance;
        if (u == null) return;
        _utterance = null;
        var rest = u.Samples.GetRange(u.Committed, u.Samples.Count - u.Committed).ToArray();
        completion(new Ending(rest, u.LongestRunSinceCommit >= MinSpeechRun, u.Samples.ToArray(),
                              u.LongestRun >= MinSpeechRun, u.SpeechTotal * 20, u.LongestRunAfterPress >= MinSpeechRun));
    });

    public void Cancel() => Queue.Post(() => _utterance = null);
}

public readonly record struct TranscribeResult(string Text, double EngineMs);

/// Transcribes chunks strictly in order, each with the text so far as context, while recording continues.
public sealed class ChunkPipeline
{
    readonly object _lock = new();
    Task _tail = Task.CompletedTask;
    string _text = "";
    float[] _lastAudio = Array.Empty<float>();
    /// Audio each side of a cut that the seam check hears.
    const int SeamSamples = 2 * Recorder.Rate;
    public double EngineMs { get; private set; }
    public string? Error { get; private set; }
    int _chunkCount;
    public int ChunkCount { get { lock (_lock) return _chunkCount; } }
    readonly Func<float[], string, Task<TranscribeResult>> _transcribe;
    public Action<string>? OnPartial;

    public ChunkPipeline(Func<float[], string, Task<TranscribeResult>> transcribe) => _transcribe = transcribe;

    public void Submit(float[] audio)
    {
        lock (_lock)
        {
            var prev = _tail;
            _chunkCount++;
            _tail = Task.Run(async () =>
            {
                await prev;
                string context;
                float[] before;
                lock (_lock) { context = _text; before = _lastAudio; }
                try
                {
                    var r = await _transcribe(audio, context);
                    bool? heard = null;
                    if (TextPipeline.SeamNeedsAudio(context, r.Text) && before.Length > 0)
                    {
                        // The model closed a sentence at the cut. Hear the audio across it to tell a real
                        // sentence end from a pause mid-sentence.
                        var window = before.Skip(Math.Max(0, before.Length - SeamSamples)).Concat(audio.Take(SeamSamples)).ToArray();
                        try { heard = TextPipeline.HeardContinuous((await _transcribe(window, "")).Text, context, r.Text); }
                        catch { }
                    }
                    string all;
                    lock (_lock)
                    {
                        if (r.Text.Length > 0) _text = TextPipeline.Seam(_text, r.Text, heard);
                        _lastAudio = audio;
                        EngineMs = r.EngineMs;  // the last chunk's time is what you wait for
                        all = _text;
                    }
                    OnPartial?.Invoke(all);
                }
                catch (Exception e)
                {
                    lock (_lock) Error = e is EngineException ee ? ee.Message : e.Message;
                }
            });
        }
    }

    public async Task<string> Finish()
    {
        Task t;
        lock (_lock) t = _tail;
        await t;
        lock (_lock) return _text;
    }
}
