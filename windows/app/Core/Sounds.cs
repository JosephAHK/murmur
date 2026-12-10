using System;
using System.IO;
using System.Media;
using System.Threading;
using System.Threading.Tasks;

namespace Murmur;

/// The two cues the Mac app plays: a glassy "tink" when recording starts and a soft "pop" when it stops.
/// macOS's own sound files can't ship with Murmur, so these are synthesized to match them: a struck, steady-pitch
/// tap with inharmonic overtones, and a short bubble pop that drops in pitch. No upward sweeps (those sound like a bird).
/// To use your own, put start.wav / stop.wav in %LOCALAPPDATA%\Murmur\sounds.
public static class Sounds
{
    const int Rate = 44100;
    static readonly SoundPlayer Start = Load("start.wav") ?? Tink();
    static readonly SoundPlayer Stop = Load("stop.wav") ?? Pop();

    static SoundPlayer? Load(string name)
    {
        var path = Path.Combine(Paths.Root, "sounds", name);
        if (!File.Exists(path)) return null;
        try { var p = new SoundPlayer(new MemoryStream(File.ReadAllBytes(path))); p.Load(); return p; }
        catch (Exception e) { Log.Write($"sound {name} unreadable: {e.Message}"); return null; }
    }

    /// A small glass or metal bar tapped once: fixed pitch, overtones at a struck bar's ratios that die faster
    /// than the fundamental, a click-free 1 ms attack and a ~90 ms ring.
    static SoundPlayer Tink()
    {
        const double f = 1975;  // B6
        var partials = new (double Ratio, double Gain, double Decay)[] { (1.0, 1.0, 0.045), (2.756, 0.32, 0.018), (5.404, 0.12, 0.008) };
        return Make(0.16, 0.20, t =>
        {
            double s = 0;
            foreach (var (r, g, d) in partials) s += g * Math.Sin(2 * Math.PI * f * r * t) * Math.Exp(-t / d);
            return s * Math.Min(1, t / 0.001);
        });
    }

    /// A bubble popping: a round low tone whose pitch falls quickly from ~620 Hz to ~260 Hz, over in ~60 ms.
    static SoundPlayer Pop()
    {
        double phase = 0, last = 0;
        return Make(0.075, 0.30, t =>
        {
            var f = 260 + 360 * Math.Exp(-t / 0.012);
            phase += 2 * Math.PI * f * (t - last);
            last = t;
            var env = Math.Min(1, t / 0.0015) * Math.Exp(-t / 0.018);
            return (Math.Sin(phase) + 0.15 * Math.Sin(2 * phase)) * env;
        });
    }

    static SoundPlayer Make(double seconds, double volume, Func<double, double> wave)
    {
        var n = (int)(Rate * seconds);
        var ms = new MemoryStream();
        var w = new BinaryWriter(ms);
        w.Write("RIFF"u8.ToArray()); w.Write(36 + n * 2); w.Write("WAVEfmt "u8.ToArray());
        w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(Rate); w.Write(Rate * 2); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8.ToArray()); w.Write(n * 2);
        for (var i = 0; i < n; i++)
        {
            var t = (double)i / Rate;
            var fadeOut = Math.Min(1, (n - i) / (Rate * 0.004));  // never end on a click
            w.Write((short)Math.Clamp(wave(t) * fadeOut * volume * 32767, -32767, 32767));
        }
        ms.Position = 0;
        var p = new SoundPlayer(ms);
        p.Load();
        return p;
    }

    public static void Warm() => Task.Run(() => { _ = Start; _ = Stop; });
    public static void PlayStart() => ThreadPool.QueueUserWorkItem(_ => { try { Start.Play(); } catch { } });
    public static void PlayStop() => ThreadPool.QueueUserWorkItem(_ => { try { Stop.Play(); } catch { } });

    /// Settings preview: start, a beat, stop.
    public static void Preview() => ThreadPool.QueueUserWorkItem(_ =>
    {
        try { Start.PlaySync(); Thread.Sleep(450); Stop.Play(); } catch { }
    });
}
