using System;
using System.Diagnostics;
using System.IO;
using System.Media;
using System.Threading;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Murmur;

/// The two cues the Mac app plays: a glassy "tink" when recording starts and a soft "pop" when it stops.
///
/// Like the Mac app (players created once at launch, a silent play to wake the output, playback on its own queue),
/// everything that costs time happens at launch, in the background:
///   - both cues are synthesized up front, in the speaker's own format (nothing is converted at play time);
///   - the speaker output (WASAPI) is opened once and kept ready but idle, so it doesn't keep the PC awake;
///   - a silent cue wakes the device straight away.
/// A play is then just "point at the cue, start": on the sound thread, never on the hotkey or recording path.
/// If the output can't be opened (no speakers, device changed), it falls back to Windows' PlaySound.
/// To use your own, put start.wav / stop.wav in %LOCALAPPDATA%\Murmur\sounds.
public static class Sounds
{
    static readonly SerialQueue Queue = new("murmur.sound", ThreadPriority.AboveNormal);
    static WasapiOut? _out;
    static CueProvider? _cue;
    static float[]? _tink, _pop, _silence;
    static SoundPlayer? _fallbackStart, _fallbackStop;
    static int _rate = 48000, _channels = 2;
    static string _deviceId = "";

    public static void Warm() => Queue.Post(() =>
    {
        var sw = Stopwatch.StartNew();
        Open();
        Play(_silence);   // wake the output now, so the first real cue doesn't pay for it
        Log.Write($"sounds ready in {sw.ElapsedMilliseconds} ms ({(_out != null ? $"WASAPI {_rate} Hz" : "fallback")})");
    });

    public static void PlayStart() { var t = Stopwatch.GetTimestamp(); Queue.Post(() => Timed("start", t, () => Play(_tink, fallback: _fallbackStart))); }
    public static void PlayStop() { var t = Stopwatch.GetTimestamp(); Queue.Post(() => Timed("stop", t, () => Play(_pop, fallback: _fallbackStop))); }

    static int _timedPlays;

    /// Logs request → sound started for the first few cues after launch (the cold ones).
    static void Timed(string what, long requested, Action play)
    {
        play();
        if (_timedPlays++ < 4) Log.Write($"sound {what}: started {Stopwatch.GetElapsedTime(requested).TotalMilliseconds:F1} ms after the request");
    }

    /// `--page sound-check`: records what the speakers actually output (loopback) while each cue plays, and logs
    /// the peak level, so "the player started" can't hide "but nothing came out".
    public static void Check() => Queue.Post(() =>
    {
        try
        {
            using var en = new MMDeviceEnumerator();
            var dev = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Console);
            foreach (var (name, cue) in new[] { ("start", _tink), ("stop", _pop) })
            {
                float peak = 0;
                using var cap = new WasapiLoopbackCapture(dev);
                var fmt = cap.WaveFormat;
                cap.DataAvailable += (_, e) =>
                {
                    if (fmt.Encoding != WaveFormatEncoding.IeeeFloat && fmt.BitsPerSample != 32) return;
                    for (var i = 0; i + 4 <= e.BytesRecorded; i += 4) peak = Math.Max(peak, Math.Abs(BitConverter.ToSingle(e.Buffer, i)));
                };
                cap.StartRecording();
                Thread.Sleep(150);
                Play(cue);
                Thread.Sleep(450);
                cap.StopRecording();
                Log.Write($"sound check {name}: device \"{dev.FriendlyName}\" loopback {fmt.SampleRate} Hz {fmt.Encoding}, peak {peak:F3}, out state {_out?.PlaybackState}, cue {cue?.Length ?? 0} samples");
            }
        }
        catch (Exception e) { Log.Write($"sound check failed: {e}"); }
    });

    /// Settings preview: start, a beat, stop.
    public static void Preview() => Queue.Post(() => { Play(_tink, _fallbackStart); Thread.Sleep(500); Play(_pop, _fallbackStop); });

    static void Open()
    {
        try
        {
            using var en = new MMDeviceEnumerator();
            var dev = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Console);
            _deviceId = dev.ID;
            var mix = dev.AudioClient.MixFormat;
            _rate = mix.SampleRate;
            _channels = Math.Max(1, mix.Channels);
            BuildCues();
            _cue = new CueProvider(WaveFormat.CreateIeeeFloatWaveFormat(_rate, _channels));
            // Timer-driven, not event-driven: some drivers (Realtek at 192 kHz here) never signal the event, which
            // leaves the output "playing" silence forever.
            var o = new WasapiOut(dev, AudioClientShareMode.Shared, false, 30);
            o.Init(_cue);
            _out = o;
        }
        catch (Exception e)
        {
            Log.Write($"sound output unavailable ({e.Message}); using PlaySound");
            _out = null;
            if (_tink == null) { _rate = 44100; _channels = 1; BuildCues(); }
            _fallbackStart ??= Wav(_tink!);
            _fallbackStop ??= Wav(_pop!);
        }
    }

    static void Play(float[]? cue, SoundPlayer? fallback = null)
    {
        if (cue == null) { Open(); return; }
        try
        {
            // The default speaker changed (headphones plugged in): reopen on the new one.
            using (var en = new MMDeviceEnumerator())
                if (_out != null && en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Console).ID != _deviceId) { _out.Dispose(); _out = null; }
            if (_out == null) Open();
            if (_out == null) { fallback?.Play(); return; }
            _out.Stop();
            _cue!.Start(cue);
            _out.Play();
        }
        catch (Exception e)
        {
            Log.Write($"sound play failed ({e.Message}); reopening");
            try { _out?.Dispose(); } catch { }
            _out = null;
            try { (fallback ?? Wav(cue))?.Play(); } catch { }
        }
    }

    // MARK: the cues

    static void BuildCues()
    {
        var custom = Load("start.wav");
        _tink = custom ?? Synth(0.16, 0.20, Tink());
        _pop = Load("stop.wav") ?? Synth(0.075, 0.30, Pop());
        _silence = new float[_rate / 20 * _channels];
    }

    /// A small glass or metal bar tapped once: fixed pitch, overtones at a struck bar's ratios that die faster
    /// than the fundamental, a click-free 1 ms attack and a ~90 ms ring.
    static Func<double, double> Tink()
    {
        const double f = 1975;  // B6
        var partials = new (double Ratio, double Gain, double Decay)[] { (1.0, 1.0, 0.045), (2.756, 0.32, 0.018), (5.404, 0.12, 0.008) };
        return t =>
        {
            double s = 0;
            foreach (var (r, g, d) in partials) s += g * Math.Sin(2 * Math.PI * f * r * t) * Math.Exp(-t / d);
            return s * Math.Min(1, t / 0.001);
        };
    }

    /// A bubble popping: a round low tone whose pitch falls quickly from ~620 Hz to ~260 Hz, over in ~60 ms.
    static Func<double, double> Pop()
    {
        double phase = 0, last = 0;
        return t =>
        {
            var f = 260 + 360 * Math.Exp(-t / 0.012);
            phase += 2 * Math.PI * f * (t - last);
            last = t;
            var env = Math.Min(1, t / 0.0015) * Math.Exp(-t / 0.018);
            return (Math.Sin(phase) + 0.15 * Math.Sin(2 * phase)) * env;
        };
    }

    /// Interleaved float samples at the output's rate and channel count.
    static float[] Synth(double seconds, double volume, Func<double, double> wave)
    {
        var n = (int)(_rate * seconds);
        var buf = new float[n * _channels];
        for (var i = 0; i < n; i++)
        {
            var fadeOut = Math.Min(1, (n - i) / (_rate * 0.004));  // never end on a click
            var v = (float)Math.Clamp(wave((double)i / _rate) * fadeOut * volume, -1, 1);
            for (var c = 0; c < _channels; c++) buf[i * _channels + c] = v;
        }
        return buf;
    }

    /// A user's own cue, converted once to the output's format.
    static float[]? Load(string name)
    {
        var path = Path.Combine(Paths.Root, "sounds", name);
        if (!File.Exists(path)) return null;
        try
        {
            using var r = new AudioFileReader(path);
            ISampleProvider sp = r;
            if (r.WaveFormat.Channels != _channels)
                sp = _channels == 2 && r.WaveFormat.Channels == 1 ? new NAudio.Wave.SampleProviders.MonoToStereoSampleProvider(sp)
                   : new NAudio.Wave.SampleProviders.StereoToMonoSampleProvider(sp);
            if (sp.WaveFormat.SampleRate != _rate) sp = new NAudio.Wave.SampleProviders.WdlResamplingSampleProvider(sp, _rate);
            var list = new System.Collections.Generic.List<float>();
            var buf = new float[4096];
            int n;
            while ((n = sp.Read(buf, 0, buf.Length)) > 0) list.AddRange(buf.AsSpan(0, n).ToArray());
            return list.ToArray();
        }
        catch (Exception e) { Log.Write($"sound {name} unreadable: {e.Message}"); return null; }
    }

    static SoundPlayer? Wav(float[] samples)
    {
        var ms = new MemoryStream();
        var w = new BinaryWriter(ms);
        var n = samples.Length;
        w.Write("RIFF"u8.ToArray()); w.Write(36 + n * 2); w.Write("WAVEfmt "u8.ToArray());
        w.Write(16); w.Write((short)1); w.Write((short)_channels); w.Write(_rate); w.Write(_rate * 2 * _channels); w.Write((short)(2 * _channels)); w.Write((short)16);
        w.Write("data"u8.ToArray()); w.Write(n * 2);
        foreach (var s in samples) w.Write((short)(s * 32767));
        ms.Position = 0;
        var p = new SoundPlayer(ms);
        p.Load();
        return p;
    }

    /// Plays one cue, then reports the end so the output stops by itself (it never streams silence).
    sealed class CueProvider : ISampleProvider
    {
        float[] _cue = Array.Empty<float>();
        int _pos;
        public CueProvider(WaveFormat f) => WaveFormat = f;
        public WaveFormat WaveFormat { get; }
        public void Start(float[] cue) { _cue = cue; _pos = 0; }
        public int Read(float[] buffer, int offset, int count)
        {
            var n = Math.Min(count, _cue.Length - _pos);
            if (n <= 0) return 0;
            Array.Copy(_cue, _pos, buffer, offset, n);
            _pos += n;
            return n;
        }
    }
}
