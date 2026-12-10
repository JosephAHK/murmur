using System;
using System.IO;
using System.Media;
using System.Threading;
using System.Threading.Tasks;

namespace Murmur;

/// Two soft cues, synthesized once at launch: a bright tick when recording starts and a low pop when it stops.
/// They play on their own thread, so waking a sleeping audio output never holds up the pill.
public static class Sounds
{
    static readonly SoundPlayer Start = Make(1760, 2637, 0.055, 0.22);
    static readonly SoundPlayer Stop = Make(880, 660, 0.06, 0.22);

    static SoundPlayer Make(double f0, double f1, double seconds, double volume)
    {
        const int rate = 44100;
        var n = (int)(rate * seconds);
        var ms = new MemoryStream();
        var w = new BinaryWriter(ms);
        w.Write("RIFF"u8.ToArray()); w.Write(36 + n * 2); w.Write("WAVEfmt "u8.ToArray());
        w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8.ToArray()); w.Write(n * 2);
        double phase = 0;
        for (var i = 0; i < n; i++)
        {
            var t = (double)i / n;
            var f = f0 + (f1 - f0) * t;
            phase += 2 * Math.PI * f / rate;
            var env = Math.Min(1, i / (rate * 0.003)) * Math.Pow(1 - t, 2.5);  // 3 ms attack, soft decay
            var s = Math.Sin(phase) * 0.8 + Math.Sin(phase * 2) * 0.2;
            w.Write((short)(s * env * volume * 32767));
        }
        ms.Position = 0;
        var p = new SoundPlayer(ms);
        p.Load();
        return p;
    }

    public static void Warm() => Task.Run(() => { _ = Start; _ = Stop; });
    public static void PlayStart() => ThreadPool.QueueUserWorkItem(_ => { try { Start.Play(); } catch { } });
    public static void PlayStop() => ThreadPool.QueueUserWorkItem(_ => { try { Stop.Play(); } catch { } });
}
