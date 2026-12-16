using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NAudio.Wave;

namespace Murmur;

/// `Murmur.exe --selftest [engine …]`
/// 1. Text pipeline cases.  2. Silence detection.  3. Real-time replay of a long clip through the recorder and
/// chunk pipeline for each installed engine, measuring release → final text with and without pause chunking.
/// `Murmur.exe --bench-text`: cost of each text-cleanup step, per dictation.
public static class SelfTest
{
    static int _failures;

    static void Check(string name, string got, string want)
    {
        if (got == want) Console.WriteLine($"  ok   {name}");
        else
        {
            _failures++;
            Console.WriteLine($"  FAIL {name}\n       got:  {Show(got)}\n       want: {Show(want)}");
        }
    }

    static string Show(string s) => "\"" + s.Replace("\n", "\\n") + "\"";

    public static void BenchText()
    {
        var p = Prefs.Scratch();
        var samples = new[]
        {
            "Okay, battle test it, make sure it works.",
            "The flyout menu, when you tap on it, like in the top bar, it looks like very debuggish. It doesn't look very friendly.",
            "Um, so I think, uh, we ship it. New line. Thanks, git hub team.",
        };
        var ctx = new CursorContext("ent", "");
        const int n = 20_000;
        void Time(string name, Func<string, string> f)
        {
            var sink = 0;
            var sw = Stopwatch.StartNew();
            for (var i = 0; i < n; i++) sink += f(samples[i % samples.Length]).Length;
            var us = sw.Elapsed.TotalMilliseconds * 1000 / n;
            Console.WriteLine($"  {name,-26} {us,7:F1} µs  ({us / 1000:F4} ms){(sink == -1 ? "" : "")}");
        }
        Console.WriteLine($"Text cleanup, average per dictation ({n} runs):");
        Time("spoken commands", TextPipeline.SpokenCommands);
        Time("remove um / uh", TextPipeline.RemoveFillers);
        Time("fewer commas", TextPipeline.FewerCommas);
        Time($"replacements ({p.Replacements.Count})", s => TextPipeline.ApplyReplacements(s, p.Replacements));
        Time($"snippet check ({p.Snippets.Count})", s => TextPipeline.SnippetFor(s, p.Snippets)?.Text ?? s);
        Time("style (casual)", s => TextPipeline.ApplyStyle(s, WritingStyle.Casual, new HashSet<string>()));
        Time("fit to cursor", s => TextPipeline.FitToCursor(s, ctx, new HashSet<string>()));
        Time("whole pipeline", s => TextPipeline.Process(s, p, ctx));
    }

    public static async Task<int> Run(string[] args)
    {
        Console.WriteLine("Text pipeline");
        // Known settings on a throwaway copy: the user's own are never touched.
        var p = Prefs.Scratch();
        p.Replacements = new() { new Replacement { From = "git hub", To = "GitHub" } };
        p.Vocabulary = "";
        p.DefaultStyle = WritingStyle.Standard; p.RemoveFillers = true; p.SpokenCommands = true; p.SmartSpacing = true; p.Verbatim = false;
        p.FewerCommas = true;
        p.AppStyles = new();
        static CursorContext Ctx(string? b, string? a) => new(b, a);
        var u = CursorContext.Unknown;
        Check("replacement", TextPipeline.Process("I pushed the fix to git hub.", p, u), "I pushed the fix to GitHub.");
        Check("filler", TextPipeline.Process("Um, so I think, uh, we ship it.", p, u), "So I think, we ship it.");
        Check("new line", TextPipeline.Process("Hi Sam. New line. Thanks.", p, u), "Hi Sam.\nThanks.");
        Check("mid-sentence", TextPipeline.Process("And then we ship it.", p, Ctx("ent", "")), " and then we ship it.");
        Check("mid-sentence keeps I", TextPipeline.Process("I think so.", p, Ctx("and", "")), " I think so.");
        Check("after sentence", TextPipeline.Process("then it works.", p, Ctx("ne.", "")), " Then it works.");
        Check("empty field", TextPipeline.Process("hello there.", p, Ctx("", "")), "Hello there.");
        Check("before word", TextPipeline.Process("Really.", p, Ctx("is ", "g")), "really ");
        Check("after space", TextPipeline.Process("Sure.", p, Ctx("ok ", "")), "sure.");
        Check("after newline", TextPipeline.Process("next line.", p, Ctx("ab\n", "")), "Next line.");
        Check("fewer commas: opener", TextPipeline.FewerCommas("Okay, battle test it, make sure it works."), "Okay battle test it, make sure it works.");
        Check("fewer commas: filler like", TextPipeline.FewerCommas("It looks, like, very debuggish."), "It looks like very debuggish.");
        Check("fewer commas: keeps lists", TextPipeline.FewerCommas("Bring eggs, milk, and bread."), "Bring eggs, milk, and bread.");
        Check("fewer commas: keeps address", TextPipeline.FewerCommas("What do you think, man?"), "What do you think, man?");
        Check("chunk seam: continuation", TextPipeline.JoinChunks(new[] { "Force it to pump out.", "As many partial reps as possible." }), "Force it to pump out as many partial reps as possible.");
        Check("chunk seam: dangling word", TextPipeline.JoinChunks(new[] { "I put it on the.", "Table by the door." }), "I put it on the table by the door.");
        Check("chunk seam: real sentence", TextPipeline.JoinChunks(new[] { "Put the weight back.", "Tell your brain to stop." }), "Put the weight back. Tell your brain to stop.");
        Check("chunk seam: keeps I", TextPipeline.JoinChunks(new[] { "We tried it and.", "I liked it." }), "We tried it and I liked it.");
        Check("chunk seam: question", TextPipeline.JoinChunks(new[] { "Is it done?", "And who sent it?" }), "Is it done? And who sent it?");
        const string c1 = "If you're doing it for aesthetics, just be careful to not train.", c2 = "Your legs too much and focus more on a V taper.";
        Check("chunk seam: needs audio", TextPipeline.SeamNeedsAudio(c1, c2).ToString(), "True");
        Check("chunk seam: heard across", TextPipeline.HeardContinuous("To not train your legs too much.", c1, c2)?.ToString() ?? "null", "True");
        Check("chunk seam: heard a stop", TextPipeline.HeardContinuous("Put the weight back. Tell your brain", "Put the weight back.", "Tell your brain.")?.ToString() ?? "null", "False");
        Check("chunk seam: heard merge", TextPipeline.Seam(c1, c2, true), "If you're doing it for aesthetics, just be careful to not train your legs too much and focus more on a V taper.");
        Check("numbers: We haven't heard from them sin", Numbers.ToDigits("We haven't heard from them since October twenty eighth."), "We haven't heard from them since October 28th.");
        Check("numbers: It went up twenty five percent", Numbers.ToDigits("It went up twenty five percent."), "It went up 25%.");
        Check("numbers: It costs five dollars.", Numbers.ToDigits("It costs five dollars."), "It costs $5.");
        Check("numbers: See you in twenty twenty six.", Numbers.ToDigits("See you in twenty twenty six."), "See you in 2026.");
        Check("numbers: Let's meet at three thirty pm.", Numbers.ToDigits("Let's meet at three thirty pm."), "Let's meet at 3:30 PM.");
        Check("numbers: Call me at seven p.m. tonight.", Numbers.ToDigits("Call me at seven p.m. tonight."), "Call me at 7 PM tonight.");
        Check("numbers: It's two point five times fast", Numbers.ToDigits("It's two point five times faster."), "It's 2.5 times faster.");
        Check("numbers: We sold one hundred and five u", Numbers.ToDigits("We sold one hundred and five units."), "We sold 105 units.");
        Check("numbers: That's twenty-eight people.", Numbers.ToDigits("That's twenty-eight people."), "That's 28 people.");
        Check("numbers: We need about two thousand twe", Numbers.ToDigits("We need about two thousand twenty six of them."), "We need about 2026 of them.");
        Check("numbers: Revenue hit forty five thousan", Numbers.ToDigits("Revenue hit forty five thousand three hundred."), "Revenue hit 45,300.");
        Check("numbers: Give me a hundred reasons.", Numbers.ToDigits("Give me a hundred reasons."), "Give me 100 reasons.");
        Check("numbers: One of them is the one I want.", Numbers.ToDigits("One of them is the one I want."), "One of them is the one I want.");
        Check("numbers: You may first check the list.", Numbers.ToDigits("You may first check the list."), "You may first check the list.");
        Check("numbers: The first draft is on May firs", Numbers.ToDigits("The first draft is on May first."), "The first draft is on May 1st.");
        Check("numbers: Back in nineteen oh five.", Numbers.ToDigits("Back in nineteen oh five."), "Back in 1905.");
        Check("numbers: Twenty people came.", Numbers.ToDigits("Twenty people came."), "20 people came.");
        Check("numbers: I need two or three.", Numbers.ToDigits("I need two or three."), "I need 2 or 3.");
        Check("numbers: list from one", Numbers.ToDigits("One, two, three, four, five, six, seven, eight, nine, ten."), "1, 2, 3, 4, 5, 6, 7, 8, 9, 10.");
        Check("numbers: list ends in one", Numbers.ToDigits("Ten, nine, one."), "10, 9, 1.");
        Check("numbers: one or two", Numbers.ToDigits("I need one or two."), "I need 1 or 2.");
        Check("numbers: one orange stays", Numbers.ToDigits("I have two apples and one orange."), "I have 2 apples and one orange.");
        Check("plain prefix", TextPipeline.PlainPrefix("Plain, git push origin main.") ?? "", "Git push origin main.");
        Check("literally prefix", TextPipeline.PlainPrefix("Literally just say hi") ?? "", "Just say hi");
        Check("no prefix", TextPipeline.PlainPrefix("Make it a prompt please") ?? "nil", "nil");
        Check("unknown ctx untouched", TextPipeline.Process("Sure thing.", p, u), "Sure thing.");
        Check("replacement with $", TextPipeline.ApplyReplacements("pay five bucks", new[] { new Replacement { From = "five bucks", To = "$5" } }), "pay $5");
        Check("dictionary word keeps capital mid-sentence", TextPipeline.FitToCursor("Murmur rocks.", Ctx("and", ""), new HashSet<string> { "Murmur" }), " Murmur rocks.");
        p.Snippets = new() { new Snippet { Trigger = "selftest link", Text = "https://example.com/x" } };
        Check("snippet", TextPipeline.Process("Insert selftest link.", p, u), "https://example.com/x");
        Check("snippet not mid-sentence", TextPipeline.Process("Send the selftest link today.", p, u), "Send the selftest link today.");
        p.AppStyles = new()
        {
            new AppStyle { Exe = "t.casual", AppName = "C", Style = WritingStyle.Casual },
            new AppStyle { Exe = "t.formal", AppName = "F", Style = WritingStyle.Formal },
            new AppStyle { Exe = "t.raw", AppName = "R", Style = WritingStyle.Raw },
        };
        Check("casual style", TextPipeline.Process("Sounds good, I'll send it over.", p, u, "t.casual"), "sounds good, I'll send it over");
        Check("casual keeps I", TextPipeline.Process("I'm on it.", p, u, "t.casual"), "I'm on it");
        Check("formal style", TextPipeline.Process("sounds good", p, u, "t.formal"), "Sounds good.");
        Check("raw style", TextPipeline.Process("Um, git hub status.", p, u, "t.raw"), "Um, git hub status.");
        Check("hotkey label", HotkeySpec.RightCtrl.Label, "Right Ctrl");
        Check("hotkey combo label", HotkeySpec.CtrlWin.Label, "Ctrl + Win");
        var fresh = new Prefs { Ephemeral = true };
        Check("fresh install: Claude desktop uses Prompt engineer", fresh.AppStyles.FirstOrDefault(x => x.Exe == "claude.exe")?.Style.Label() ?? "missing", "Prompt engineer");
        Check("fresh install: default style", fresh.DefaultStyle.Label(), "Prompt engineer");
        Check("default hotkey label", HotkeySpec.LeftCtrlShift.Label, "Left Ctrl + Left Shift");
        Check("default hotkey: left keys match", HotkeySpec.LeftCtrlShift.ModsMatch(ModBits.LCtrl | ModBits.LShift) ? "match" : "no", "match");
        Check("default hotkey: right Shift doesn't", HotkeySpec.LeftCtrlShift.ModsMatch(ModBits.LCtrl | ModBits.RShift) ? "match" : "no", "no");
        Check("hotkey match: right only", HotkeySpec.RightCtrl.ModsMatch(ModBits.LCtrl) ? "match" : "no", "no");
        Check("hotkey match: either side", HotkeySpec.CtrlWin.ModsMatch(ModBits.LCtrl | ModBits.RWin) ? "match" : "no", "match");
        Check("hotkey match: extra modifier", HotkeySpec.CtrlWin.ModsMatch(ModBits.LCtrl | ModBits.RWin | ModBits.LShift) ? "match" : "no", "no");

        Console.WriteLine("\nSilence detection");
        async Task<Recorder.Ending> Ending(float[] audio)
        {
            var rec = new Recorder { PreRollSamples = 0, Chunking = true };
            rec.Begin(_ => { });
            for (var i = 0; i < audio.Length; i += 160) rec.Feed(audio[i..Math.Min(i + 160, audio.Length)]);
            var tcs = new TaskCompletionSource<Recorder.Ending>();
            rec.End(0, e => tcs.SetResult(e));
            return await tcs.Task;
        }
        var rng = new Random(1);
        var silent = Enumerable.Range(0, 160000).Select(_ => (rng.Next(2001) - 1000) / 400_000f).ToArray();  // ±0.0025 hiss
        for (var k = 0; k < 12; k++) { var at = 8000 + k * 12000; for (var i = 0; i < 480; i++) silent[at + i] += i % 7 == 0 ? 0.08f : -0.05f; } // clicks
        var e1 = await Ending(silent);
        Check("10 s of hiss and clicks counts as silence", e1.AnySpeech ? "speech" : "silence", "silence");
        var medium = LoadClip("medium");
        if (medium != null)
        {
            var e2 = await Ending(medium);
            Check("a real sentence counts as speech", e2.AnySpeech ? "speech" : "silence", "speech");
        }

        // Real-time replay through the recorder + chunk pipeline, per engine.
        var wanted = args.Length == 0 ? EngineSpec.All.Select(e => e.Id).ToList() : args.Where(a => EngineSpec.All.Any(e => e.Id == a)).ToList();
        var clip = new List<float>();
        foreach (var name in new[] { "long", "medium", "long" })
        {
            var c = LoadClip(name);
            if (c == null) { Console.WriteLine($"\nmissing {name}.wav in {Paths.Bench}; run windows\\bench\\bench.py once"); return Finish(); }
            clip.AddRange(c);
            clip.AddRange(new float[8000]);  // 0.5 s pause between takes
        }
        var audio = clip.ToArray();
        Console.WriteLine($"\nReplay: {audio.Length / 16000.0:F1} s of speech at real-time speed");
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(1) };
        foreach (var id in wanted)
        {
            var spec = EngineSpec.Get(id);
            Console.WriteLine($"\n{spec.Name}");
            if (!EngineManager.IsInstalled(id)) { Console.WriteLine("  not installed"); continue; }
            var wasRunning = false;
            try { await http.GetStringAsync($"http://127.0.0.1:{spec.Port}/health"); wasRunning = true; } catch { }
            var engines = Controller.Shared.Engines;
            if (!await engines.WaitReady(id, 600)) { Console.WriteLine("  not ready"); _failures++; continue; }
            Console.WriteLine($"  on {engines.Device(id)}");
            foreach (var chunking in new[] { true, false })
            {
                var rec = new Recorder { PreRollSamples = 0, Chunking = chunking };
                var pipe = new ChunkPipeline((a, _) => engines.Transcribe(id, a, "en", false, ""));
                rec.Begin(pipe.Submit);
                var sw = Stopwatch.StartNew();
                for (var i = 0; i < audio.Length; i += 160)
                {
                    rec.Feed(audio[i..Math.Min(i + 160, audio.Length)]);
                    var due = (i + 160) / 16.0;  // ms
                    var wait = due - sw.Elapsed.TotalMilliseconds;
                    if (wait > 1) await Task.Delay(TimeSpan.FromMilliseconds(wait));
                }
                var released = Stopwatch.StartNew();
                var tcs = new TaskCompletionSource<string>();
                rec.End(0, ending =>
                {
                    if (ending.FinalHasSpeech || pipe.ChunkCount == 0) pipe.Submit(ending.FinalChunk);
                    Task.Run(async () => tcs.SetResult(await pipe.Finish()));
                });
                var text = await tcs.Task;
                var ms = released.Elapsed.TotalMilliseconds;
                Console.WriteLine($"  chunking {(chunking ? "on " : "off")}  release → text {ms,6:F0} ms  ({pipe.ChunkCount} chunks)  {text[..Math.Min(70, text.Length)]}…");
                if (pipe.Error is { } err) { Console.WriteLine($"  error: {err}"); _failures++; }
            }
            if (!wasRunning) engines.Stop(id);  // never stop a model the app is using
        }
        return Finish();
    }

    static int Finish()
    {
        Console.WriteLine(_failures == 0 ? "\nALL PASSED" : $"\n{_failures} FAILED");
        return _failures == 0 ? 0 : 1;
    }

    /// 16 kHz mono clips made by windows\bench\bench.py (Windows' built-in voice).
    static float[]? LoadClip(string name)
    {
        var path = Path.Combine(Paths.Bench, name + ".wav");
        if (!File.Exists(path)) return null;
        using var r = new WaveFileReader(path);
        var sp = r.ToSampleProvider();
        var buf = new float[r.SampleCount * r.WaveFormat.Channels];
        var n = sp.Read(buf, 0, buf.Length);
        return buf[..n];
    }
}
