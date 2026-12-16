import Foundation

/// `Murmur.app/Contents/MacOS/Murmur --selftest [engine ...]`
/// 1. Text pipeline cases.  2. Real-time replay of a long clip through the recorder and
/// chunk pipeline, measuring release → final text with and without pause chunking.
enum SelfTest {
    /// `Murmur --bench-text`: cost of each text-cleanup step, per dictation, on real sentences.
    static func benchText() {
        let p = Prefs.shared
        let samples = [
            "Okay, battle test it, make sure it works.",
            "The flyout menu, when you tap on it, like in the top bar of Mac, it looks like very debuggish. It doesn't look very friendly.",
            "Um, so I think, uh, we ship it. New line. Thanks, git hub team.",
        ]
        let ctx = CursorContext(before: "ent", after: "")
        let n = 20_000
        func time(_ name: String, _ f: (String) -> String) {
            var sink = 0
            let t0 = DispatchTime.now().uptimeNanoseconds
            for i in 0..<n { sink &+= f(samples[i % samples.count]).count }
            let us = Double(DispatchTime.now().uptimeNanoseconds - t0) / Double(n) / 1000
            print(String(format: "  %-26@ %7.1f µs  (%.4f ms)", name as NSString, us, us / 1000) + (sink == -1 ? "" : ""))
        }
        print("Text cleanup, average per dictation (\(n) runs):")
        time("spoken commands") { TextPipeline.spokenCommands($0) }
        time("remove um / uh") { TextPipeline.removeFillers($0) }
        time("fewer commas") { TextPipeline.fewerCommas($0) }
        time("replacements (\(p.replacements.count))") { TextPipeline.applyReplacements($0, p.replacements) }
        time("snippet check (\(p.snippets.count))") { TextPipeline.snippet(for: $0, in: p.snippets)?.text ?? $0 }
        time("style (casual)") { TextPipeline.applyStyle($0, .casual, protected: []) }
        time("fit to cursor") { TextPipeline.fitToCursor($0, context: ctx, protected: []) }
        time("whole pipeline") { TextPipeline.process($0, prefs: p, context: ctx) }
    }

    static func run(_ args: [String]) async -> Int32 {
        var failures = 0
        func check(_ name: String, _ got: String, _ want: String) {
            if got == want { print("  ok   \(name)") } else { failures += 1; print("  FAIL \(name)\n       got:  \(got.debugDescription)\n       want: \(want.debugDescription)") }
        }
        let p = Prefs.shared
        print("Text pipeline")
        // Run against known settings, then put the user's back.
        let saved = (p.replacements, p.defaultStyle, p.removeFillers, p.spokenCommands, p.smartSpacing, p.verbatim)
        p.replacements = [Replacement(from: "git hub", to: "GitHub")]
        p.defaultStyle = .standard; p.removeFillers = true; p.spokenCommands = true; p.smartSpacing = true; p.verbatim = false
        defer { (p.replacements, p.defaultStyle, p.removeFillers, p.spokenCommands, p.smartSpacing, p.verbatim) = saved }
        let ctx = { (b: String?, a: String?) in CursorContext(before: b, after: a) }
        check("replacement", TextPipeline.process("I pushed the fix to git hub.", prefs: p, context: .unknown), "I pushed the fix to GitHub.")
        check("filler", TextPipeline.process("Um, so I think, uh, we ship it.", prefs: p, context: .unknown), "So I think, we ship it.")
        check("new line", TextPipeline.process("Hi Sam. New line. Thanks.", prefs: p, context: .unknown), "Hi Sam.\nThanks.")
        check("mid-sentence", TextPipeline.process("And then we ship it.", prefs: p, context: ctx("ent", "")), " and then we ship it.")
        check("mid-sentence keeps I", TextPipeline.process("I think so.", prefs: p, context: ctx("and", "")), " I think so.")
        check("after sentence", TextPipeline.process("then it works.", prefs: p, context: ctx("ne.", "")), " Then it works.")
        check("empty field", TextPipeline.process("hello there.", prefs: p, context: ctx("", "")), "Hello there.")
        check("before word", TextPipeline.process("Really.", prefs: p, context: ctx("is ", "g")), "really ")
        check("after space", TextPipeline.process("Sure.", prefs: p, context: ctx("ok ", "")), "sure.")
        check("fewer commas: opener", TextPipeline.fewerCommas("Okay, battle test it, make sure it works."), "Okay battle test it, make sure it works.")
        check("fewer commas: filler like", TextPipeline.fewerCommas("It looks, like, very debuggish."), "It looks like very debuggish.")
        check("fewer commas: keeps lists", TextPipeline.fewerCommas("Bring eggs, milk, and bread."), "Bring eggs, milk, and bread.")
        check("fewer commas: keeps address", TextPipeline.fewerCommas("What do you think, man?"), "What do you think, man?")
        check("chunk seam: continuation", TextPipeline.joinChunks(["Force it to pump out.", "As many partial reps as possible."]), "Force it to pump out as many partial reps as possible.")
        check("chunk seam: dangling word", TextPipeline.joinChunks(["I put it on the.", "Table by the door."]), "I put it on the table by the door.")
        check("chunk seam: real sentence", TextPipeline.joinChunks(["Put the weight back.", "Tell your brain to stop."]), "Put the weight back. Tell your brain to stop.")
        check("chunk seam: keeps I", TextPipeline.joinChunks(["We tried it and.", "I liked it."]), "We tried it and I liked it.")
        check("chunk seam: question", TextPipeline.joinChunks(["Is it done?", "And who sent it?"]), "Is it done? And who sent it?")
        let c1 = "If you're doing it for aesthetics, just be careful to not train.", c2 = "Your legs too much and focus more on a V taper."
        check("chunk seam: needs audio", String(TextPipeline.seamNeedsAudio(c1, c2)), "true")
        check("chunk seam: heard across", String(describing: TextPipeline.heardContinuous("To not train your legs too much.", c1, c2)), "Optional(true)")
        check("chunk seam: heard a stop", String(describing: TextPipeline.heardContinuous("Put the weight back. Tell your brain", "Put the weight back.", "Tell your brain.")), "Optional(false)")
        check("chunk seam: heard merge", TextPipeline.seam(c1, c2, heardContinuous: true), "If you're doing it for aesthetics, just be careful to not train your legs too much and focus more on a V taper.")
        check("numbers: We haven't heard from them since October", Numbers.toDigits("We haven't heard from them since October twenty eighth."), "We haven't heard from them since October 28th.")
        check("numbers: It went up twenty five percent.", Numbers.toDigits("It went up twenty five percent."), "It went up 25%.")
        check("numbers: It costs five dollars.", Numbers.toDigits("It costs five dollars."), "It costs $5.")
        check("numbers: See you in twenty twenty six.", Numbers.toDigits("See you in twenty twenty six."), "See you in 2026.")
        check("numbers: Let's meet at three thirty pm.", Numbers.toDigits("Let's meet at three thirty pm."), "Let's meet at 3:30 PM.")
        check("numbers: Call me at seven p.m. tonight.", Numbers.toDigits("Call me at seven p.m. tonight."), "Call me at 7 PM tonight.")
        check("numbers: It's two point five times faster.", Numbers.toDigits("It's two point five times faster."), "It's 2.5 times faster.")
        check("numbers: We sold one hundred and five units.", Numbers.toDigits("We sold one hundred and five units."), "We sold 105 units.")
        check("numbers: That's twenty-eight people.", Numbers.toDigits("That's twenty-eight people."), "That's 28 people.")
        check("numbers: We need about two thousand twenty six of", Numbers.toDigits("We need about two thousand twenty six of them."), "We need about 2026 of them.")
        check("numbers: Revenue hit forty five thousand three hu", Numbers.toDigits("Revenue hit forty five thousand three hundred."), "Revenue hit 45,300.")
        check("numbers: Give me a hundred reasons.", Numbers.toDigits("Give me a hundred reasons."), "Give me 100 reasons.")
        check("numbers: One of them is the one I want.", Numbers.toDigits("One of them is the one I want."), "One of them is the one I want.")
        check("numbers: You may first check the list.", Numbers.toDigits("You may first check the list."), "You may first check the list.")
        check("numbers: The first draft is on May first.", Numbers.toDigits("The first draft is on May first."), "The first draft is on May 1st.")
        check("numbers: Back in nineteen oh five.", Numbers.toDigits("Back in nineteen oh five."), "Back in 1905.")
        check("numbers: Twenty people came.", Numbers.toDigits("Twenty people came."), "20 people came.")
        check("numbers: I need two or three.", Numbers.toDigits("I need two or three."), "I need 2 or 3.")
        check("numbers: list from one", Numbers.toDigits("One, two, three, four, five, six, seven, eight, nine, ten."), "1, 2, 3, 4, 5, 6, 7, 8, 9, 10.")
        check("numbers: list ends in one", Numbers.toDigits("Ten, nine, one."), "10, 9, 1.")
        check("numbers: one or two", Numbers.toDigits("I need one or two."), "I need 1 or 2.")
        check("numbers: one orange stays", Numbers.toDigits("I have two apples and one orange."), "I have 2 apples and one orange.")
        check("plain prefix", Controller.plainPrefix("Plain, git push origin main.") ?? "", "Git push origin main.")
        check("literally prefix", Controller.plainPrefix("Literally just say hi") ?? "", "Just say hi")
        check("no prefix", Controller.plainPrefix("Make it a prompt please") ?? "nil", "nil")
        check("unknown ctx untouched", TextPipeline.process("Sure thing.", prefs: p, context: .unknown), "Sure thing.")
        let snip = Snippet(trigger: "selftest link", text: "https://example.com/x")
        p.snippets.append(snip)
        check("snippet", TextPipeline.process("Insert selftest link.", prefs: p, context: .unknown), "https://example.com/x")
        check("snippet not mid-sentence", TextPipeline.process("Send the selftest link today.", prefs: p, context: .unknown), "Send the selftest link today.")
        p.snippets.removeAll { $0.id == snip.id }
        let styles = p.appStyles
        p.appStyles = [AppStyle(bundleID: "t.casual", appName: "C", style: .casual), AppStyle(bundleID: "t.formal", appName: "F", style: .formal),
                       AppStyle(bundleID: "t.raw", appName: "R", style: .raw)]
        check("casual style", TextPipeline.process("Sounds good, I'll send it over.", prefs: p, context: .unknown, bundleID: "t.casual"), "sounds good, I'll send it over")
        check("casual keeps I", TextPipeline.process("I'm on it.", prefs: p, context: .unknown, bundleID: "t.casual"), "I'm on it")
        check("formal style", TextPipeline.process("sounds good", prefs: p, context: .unknown, bundleID: "t.formal"), "Sounds good.")
        check("raw style", TextPipeline.process("Um, git hub status.", prefs: p, context: .unknown, bundleID: "t.raw"), "Um, git hub status.")
        p.appStyles = styles

        print("\nSilence detection")
        func ending(_ audio: [Float]) async -> Recorder.Ending {
            let rec = Recorder(); rec.preRollSamples = 0; rec.chunking = true
            rec.begin { _ in }
            for i in stride(from: 0, to: audio.count, by: 160) { rec.feed(Array(audio[i..<min(i + 160, audio.count)])) }
            return await withCheckedContinuation { c in rec.end(tailMs: 0) { c.resume(returning: $0) } }
        }
        var rng = SystemRandomNumberGenerator()
        var silent = (0..<160000).map { _ in Float(Int(rng.next() % 2001) - 1000) / 400_000 }  // ±0.0025 hiss
        for k in 0..<12 { let at = 8000 + k * 12000; for i in 0..<480 { silent[at + i] += Float(i % 7 == 0 ? 0.08 : -0.05) } } // clicks, 30 ms each
        let e1 = await ending(silent)
        check("10 s of hiss and clicks counts as silence", e1.anySpeech ? "speech" : "silence", "silence")
        if let d = try? Data(contentsOf: Paths.bench.appendingPathComponent("medium.f32")) {
            let e2 = await ending(d.withUnsafeBytes { Array($0.bindMemory(to: Float.self)) })
            check("a real sentence counts as speech", e2.anySpeech ? "speech" : "silence", "speech")
        }

        let engines = EngineManager()
        let wanted = args.isEmpty ? allEngines.map(\.id) : args.filter { a in allEngines.contains { $0.id == a } }
        let root = Paths.bench
        var clip: [Float] = []
        for name in ["long", "medium", "long"] {
            let f = root.appendingPathComponent("\(name).f32")
            if !FileManager.default.fileExists(atPath: f.path) {
                let sh = Process()
                sh.executableURL = URL(fileURLWithPath: "/opt/homebrew/bin/ffmpeg")
                sh.arguments = ["-loglevel", "error", "-y", "-i", root.appendingPathComponent("\(name).aiff").path, "-ar", "16000", "-ac", "1", "-f", "f32le", f.path]
                try? sh.run(); sh.waitUntilExit()
            }
            guard let d = try? Data(contentsOf: f) else { print("missing \(f.path); run bench.py once"); return 1 }
            clip += d.withUnsafeBytes { Array($0.bindMemory(to: Float.self)) }
            clip += [Float](repeating: 0, count: 8000)  // 0.5 s pause between takes
        }
        print(String(format: "\nReplay: %.1f s of speech at real-time speed", Double(clip.count) / 16000))

        for id in wanted {
            print("\n\(engineSpec(id).name)")
            let wasRunning: Bool = await withCheckedContinuation { cont in
                var req = URLRequest(url: URL(string: "http://127.0.0.1:\(engineSpec(id).port)/health")!)
                req.timeoutInterval = 1
                URLSession.shared.dataTask(with: req) { d, _, _ in cont.resume(returning: d != nil) }.resume()
            }
            await MainActor.run { engines.start(id) }
            guard await engines.waitReady(id) else { print("  not ready"); failures += 1; continue }
            for chunking in [true, false] {
                let rec = Recorder()
                rec.preRollSamples = 0
                rec.chunking = chunking
                let pipe = ChunkPipeline { audio, _ in
                    try await engines.transcribe(id, samples: audio, language: "en", verbatim: false, prompt: "")
                }
                rec.begin { pipe.submit($0) }
                // Feed 10 ms at a time on a real-time clock.
                let t0 = Date()
                var i = 0
                while i < clip.count {
                    let n = min(160, clip.count - i)
                    rec.feed(Array(clip[i..<(i + n)]))
                    i += n
                    let due = t0.addingTimeInterval(Double(i) / 16000)
                    let wait = due.timeIntervalSinceNow
                    if wait > 0 { try? await Task.sleep(nanoseconds: UInt64(wait * 1e9)) }
                }
                let released = Date()
                let text: String = await withCheckedContinuation { cont in
                    rec.end(tailMs: 0) { ending in
                        if ending.finalHasSpeech || pipe.chunkCount == 0 { pipe.submit(ending.finalChunk) }
                        Task { cont.resume(returning: await pipe.finish()) }
                    }
                }
                let ms = Date().timeIntervalSince(released) * 1000
                print(String(format: "  chunking %@  release → text %6.0f ms  (%d chunks)  %@…", chunking ? "on " : "off", ms, pipe.chunkCount, String(text.prefix(70))))
                if let e = pipe.error { print("  error: \(e)"); failures += 1 }
            }
            if !wasRunning { await MainActor.run { engines.stop(id) } }  // never stop a model the app is using
        }
        print(failures == 0 ? "\nALL PASSED" : "\n\(failures) FAILED")
        return failures == 0 ? 0 : 1
    }
}
