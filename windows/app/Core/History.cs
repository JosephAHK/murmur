using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using NAudio.Wave;

namespace Murmur;

public sealed class HistoryEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateTime Date { get; set; } = DateTime.Now;
    public string EngineID { get; set; } = "";
    public string Text { get; set; } = "";
    public string RawText { get; set; } = "";
    public double AudioSeconds { get; set; }
    public double EngineMs { get; set; }   // inference time of the last chunk (what you waited on)
    public double LatencyMs { get; set; }  // key release → text inserted
    public int Chunks { get; set; }
    public string? AppName { get; set; }
    public string? Exe { get; set; }
    public string? AppPath { get; set; }
    public bool HasAudio { get; set; }

    public int Words => Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
}

public sealed class UsageStats
{
    public int Words, Dictations, WordsToday, DictationsToday, WordsThisWeek, StreakDays;
    public double AudioSeconds;
    public double Wpm => AudioSeconds > 0 ? Words / (AudioSeconds / 60) : 0;
    public double MinutesSaved(int typingWpm) => Math.Max(0, (double)Words / Math.Max(1, typingWpm) - AudioSeconds / 60);
}

public readonly record struct DayCount(DateTime Day, int Words);
public readonly record struct LatencyStats(int Count, double P50, double P95);

/// Dictation history in <root>\history (history.json + audio\<id>.f32).
public sealed class HistoryStore
{
    public List<HistoryEntry> Entries { get; private set; } = new();
    public event Action? Changed;
    readonly string _dir = Paths.History;
    string FilePath => Path.Combine(_dir, "history.json");
    readonly SerialQueue _io = new("murmur.history", System.Threading.ThreadPriority.BelowNormal);
    const int MaxEntries = 5000;

    public HistoryStore()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "audio"));
        try
        {
            if (File.Exists(FilePath))
                Entries = JsonSerializer.Deserialize<List<HistoryEntry>>(File.ReadAllText(FilePath)) ?? new();
        }
        catch (Exception e) { Log.Write($"history unreadable: {e.Message}"); }
    }

    public string AudioPath(Guid id) => Path.Combine(_dir, "audio", id.ToString().ToUpperInvariant() + ".f32");

    public void Add(HistoryEntry e, float[]? audio)
    {
        Entries.Insert(0, e);
        var dropped = new List<HistoryEntry>();
        if (Entries.Count > MaxEntries) { dropped = Entries.Skip(MaxEntries).ToList(); Entries.RemoveRange(MaxEntries, Entries.Count - MaxEntries); }
        var snapshot = Entries.ToList();
        Changed?.Invoke();
        _io.Post(() =>
        {
            if (audio != null) File.WriteAllBytes(AudioPath(e.Id), MemoryMarshal.AsBytes(audio.AsSpan()).ToArray());
            foreach (var d in dropped) TryDelete(AudioPath(d.Id));
            Save(snapshot);
        });
    }

    public void Delete(Guid id)
    {
        Entries.RemoveAll(x => x.Id == id);
        var snapshot = Entries.ToList();
        Changed?.Invoke();
        _io.Post(() => { TryDelete(AudioPath(id)); Save(snapshot); });
    }

    public void Clear()
    {
        var ids = Entries.Select(x => x.Id).ToList();
        Entries = new();
        Changed?.Invoke();
        _io.Post(() => { foreach (var id in ids) TryDelete(AudioPath(id)); Save(new()); });
    }

    static void TryDelete(string p) { try { File.Delete(p); } catch { } }

    void Save(List<HistoryEntry> list)
    {
        try
        {
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(list));
            File.Move(tmp, FilePath, true);
        }
        catch (Exception e) { Log.Write($"history save failed: {e.Message}"); }
    }

    public float[]? LoadAudio(Guid id)
    {
        try
        {
            var b = File.ReadAllBytes(AudioPath(id));
            return MemoryMarshal.Cast<byte, float>(b.AsSpan()).ToArray();
        }
        catch { return null; }
    }

    public UsageStats Usage(DateTime? nowOpt = null)
    {
        var now = nowOpt ?? DateTime.Now;
        var u = new UsageStats();
        var today = now.Date;
        var weekAgo = today.AddDays(-6);
        var days = new HashSet<DateTime>();
        foreach (var e in Entries)
        {
            var w = e.Words;
            u.Words += w; u.Dictations++; u.AudioSeconds += e.AudioSeconds;
            var d = e.Date.Date;
            days.Add(d);
            if (d == today) { u.WordsToday += w; u.DictationsToday++; }
            if (d >= weekAgo) u.WordsThisWeek += w;
        }
        var day = days.Contains(today) ? today : today.AddDays(-1);
        while (days.Contains(day)) { u.StreakDays++; day = day.AddDays(-1); }
        return u;
    }

    public List<DayCount> WordsPerDay(int n)
    {
        var today = DateTime.Now.Date;
        var by = new Dictionary<DateTime, int>();
        foreach (var e in Entries) by[e.Date.Date] = by.GetValueOrDefault(e.Date.Date) + e.Words;
        return Enumerable.Range(0, n).Reverse().Select(i => { var d = today.AddDays(-i); return new DayCount(d, by.GetValueOrDefault(d)); }).ToList();
    }

    /// Names you say that aren't in your vocabulary yet: capitalized mid-sentence, seen at least twice.
    public List<string> VocabularySuggestions(ISet<string> knownLower, int limit = 12)
    {
        var count = new Dictionary<string, int>();
        var common = new HashSet<string> { "I", "I'm", "I'll", "I've", "I'd", "OK", "Okay" };
        foreach (var d in CultureInfo.CurrentCulture.DateTimeFormat.DayNames) common.Add(d);
        foreach (var m in CultureInfo.CurrentCulture.DateTimeFormat.MonthNames) if (m.Length > 0) common.Add(m);
        foreach (var e in Entries.Take(1000))
        {
            var words = e.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            for (var i = 1; i < words.Length; i++)
            {
                var prev = words[i - 1];
                if (".!?".IndexOf(prev[^1]) >= 0) continue;
                var w = words[i].Trim(".,!?;:\"'()[]{}“”‘’…".ToCharArray());
                if (w.Length <= 2 || !char.IsUpper(w[0]) || common.Contains(w) || knownLower.Contains(w.ToLowerInvariant())) continue;
                count[w] = count.GetValueOrDefault(w) + 1;
            }
        }
        return count.Where(kv => kv.Value >= 2).OrderByDescending(kv => kv.Value).Take(limit).Select(kv => kv.Key).ToList();
    }

    public LatencyStats? Stats(string engine, int last = 200)
    {
        var xs = Entries.Where(e => e.EngineID == engine).Take(last).Select(e => e.LatencyMs).OrderBy(x => x).ToList();
        if (xs.Count == 0) return null;
        double Pct(double p) => xs[Math.Min(xs.Count - 1, (int)((xs.Count - 1) * p + 0.5))];
        return new LatencyStats(xs.Count, Pct(0.5), Pct(0.95));
    }

    // MARK: playback

    WaveOutEvent? _out;
    public Guid? PlayingID { get; private set; }
    public event Action? PlaybackChanged;

    public void Play(Guid id)
    {
        StopPlayback();
        var samples = LoadAudio(id);
        if (samples == null) return;
        var provider = new BufferedWaveProvider(WaveFormat.CreateIeeeFloatWaveFormat(16000, 1)) { BufferLength = samples.Length * 4 + 4096, ReadFully = false };
        var bytes = MemoryMarshal.AsBytes(samples.AsSpan()).ToArray();
        provider.AddSamples(bytes, 0, bytes.Length);
        var o = new WaveOutEvent();
        o.Init(provider);
        o.PlaybackStopped += (_, _) =>
        {
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                if (_out == o) { _out = null; PlayingID = null; PlaybackChanged?.Invoke(); }
                o.Dispose();
            });
        };
        _out = o;
        PlayingID = id;
        o.Play();
        PlaybackChanged?.Invoke();
    }

    public void StopPlayback()
    {
        var o = _out;
        _out = null;
        PlayingID = null;
        o?.Stop();
        PlaybackChanged?.Invoke();
    }
}
