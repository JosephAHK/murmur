import AVFoundation
import AppKit
import ApplicationServices
import Combine
import ServiceManagement

enum Phase: Equatable { case idle, recording, transcribing }

/// Appends a line to <root>/logs/murmur.log (no transcript text, only events).
func mlog(_ s: String) {
    let line = "\(ISO8601DateFormatter().string(from: Date())) \(s)\n"
    let url = Paths.logs.appendingPathComponent("murmur.log")
    if let h = try? FileHandle(forWritingTo: url) { h.seekToEndOfFile(); h.write(Data(line.utf8)); try? h.close() }
    else { try? Data(line.utf8).write(to: url) }
}

/// The dictation loop: hotkey → recorder (+ chunk pipeline) → engine → text pipeline → insert.
final class Controller: ObservableObject {
    static let shared = Controller()

    let prefs = Prefs.shared
    let engines = EngineManager()
    let history = HistoryStore()
    let overlay = OverlayController()
    let audio = AudioCapture()
    let recorder = Recorder()
    let hotkey = HotkeyMonitor()

    @Published private(set) var phase: Phase = .idle
    @Published private(set) var lastLatencyMs: Int?
    @Published private(set) var lastText = ""
    @Published private(set) var micAuthorized = false
    @Published private(set) var axTrusted = false
    @Published private(set) var micDeviceName = ""
    @Published private(set) var lastError: String?

    private var cancellables = Set<AnyCancellable>()
    /// Opts out of App Nap: a menu-bar app idling in the background otherwise gets its key events late.
    private var activity: NSObjectProtocol?
    /// Sounds play on their own queue: waking a sleeping audio output can take ~200 ms,
    /// and that must never hold up the pill.
    private let soundQueue = DispatchQueue(label: "murmur.sound", qos: .userInitiated)
    private let startSound: AVAudioPlayer? = Controller.player("Tink")   // created once, at launch
    private let stopSound: AVAudioPlayer? = Controller.player("Pop")
    private static func player(_ name: String) -> AVAudioPlayer? {
        let url = URL(fileURLWithPath: "/System/Library/Sounds/\(name).aiff")
        let p = try? AVAudioPlayer(contentsOf: url)
        p?.volume = 0.25
        p?.prepareToPlay()
        return p
    }
    /// Settings › Sounds › Preview: the start sound, a beat, the stop sound (plays even with sounds off).
    func previewSounds() {
        soundQueue.async { [startSound, stopSound] in
            startSound?.currentTime = 0; startSound?.play()
            Thread.sleep(forTimeInterval: 0.5)
            stopSound?.currentTime = 0; stopSound?.play()
        }
    }

    private func play(_ p: AVAudioPlayer?) {
        guard prefs.sounds, let p else { return }
        soundQueue.async { p.currentTime = 0; p.play() }
    }
    private var permissionTimer: Timer?
    private var coldMicStop: DispatchWorkItem?

    // Hotkey gesture state (main thread)
    private var downAt: Date?
    private var lastTapAt: Date?
    private var lastTapHadSpeech = true
    private var locked = false
    private var ignoreNextUp = false

    // Current utterance (main thread)
    private var current: Live?
    private final class Live {
        let engineID: String
        let pipeline: ChunkPipeline
        let app: NSRunningApplication?
        var context = CursorContext.unknown
        var releasedAt: Date?
        var speechMs = 0
        var endedAt: Date?
        var textAt: Date?
        init(engineID: String, pipeline: ChunkPipeline, app: NSRunningApplication?) {
            self.engineID = engineID; self.pipeline = pipeline; self.app = app
        }
    }

    private init() {}

    /// A rewrite in flight: Esc types `plain` straight away instead of waiting for the prompt.
    private var rewriting: (id: UUID, plain: () -> Void)?

    /// "plain …", "literally …", "no prompt …": skip the rewrite for this one dictation.
    static func plainPrefix(_ text: String) -> String? {
        let lower = text.lowercased()
        for p in ["no prompt", "plain", "literally", "literal"] where lower.hasPrefix(p) {
            var rest = Substring(text.dropFirst(p.count))
            while let f = rest.first, " ,.:;-".contains(f) { rest = rest.dropFirst() }   // only the separator after the word
            guard !rest.isEmpty else { return nil }
            return rest.prefix(1).uppercased() + rest.dropFirst()
        }
        return nil
    }

    func setDemo(latency: Int, text: String) {
        lastLatencyMs = latency
        lastText = text
        axTrusted = true
        micAuthorized = true
        micDeviceName = "MacBook Pro Microphone"
    }

    // MARK: lifecycle

    func boot() {
        activity = ProcessInfo.processInfo.beginActivity(options: [.userInitiatedAllowingIdleSystemSleep, .latencyCritical],
                                                          reason: "Hold-to-talk must respond instantly")
        // Keep the sound output awake-ish: a silent play now means the first real one doesn't pay to open it.
        soundQueue.async { [startSound] in startSound?.volume = 0; startSound?.play(); startSound?.stop(); startSound?.volume = 0.25 }
        audio.onSamples = { [weak self] s in self?.recorder.feed(s) }
        audio.onError = { [weak self] m in mlog("audio error: \(m)"); DispatchQueue.main.async { self?.lastError = m } }
        mlog("boot root=\(Paths.root.path) ax=\(AXIsProcessTrusted())")
        recorder.onLevel = { [weak self] rms in DispatchQueue.main.async { self?.overlay.pushLevel(rms) } }
        hotkey.onDown = { [weak self] in self?.hotkeyDown() }
        hotkey.onUp = { [weak self] in self?.hotkeyUp() }
        hotkey.onKeyDown = { [weak self] code in self?.otherKey(code) ?? false }
        applyPrefs()

        prefs.objectWillChange
            .debounce(for: .milliseconds(50), scheduler: RunLoop.main)
            .sink { [weak self] in self?.applyPrefs() }
            .store(in: &cancellables)
        prefs.$engineID.removeDuplicates().dropFirst()
            .receive(on: RunLoop.main)
            .sink { [weak self] id in self?.switchEngine(to: id) }
            .store(in: &cancellables)

        refreshPermissions()
        permissionTimer = Timer.scheduledTimer(withTimeInterval: 1.0, repeats: true) { [weak self] _ in self?.refreshPermissions() }
        engines.start(prefs.engineID)
        if prefs.keepAllWarm { warmOthers() }
    }

    private var warmingOthers = false

    /// "Keep all models loaded": one at a time, the model you dictate with first, so the others don't slow it down.
    private func warmOthers() {
        guard !warmingOthers else { return }
        warmingOthers = true
        let selected = prefs.engineID
        let order = [selected] + allEngines.map { $0.id }.filter { $0 != selected }
        Task {
            for id in order {
                let wanted = await MainActor.run { () -> Bool in
                    let s = self.engines.state(id)
                    return self.prefs.keepAllWarm && (s == .offline || s == .starting)
                }
                if wanted { _ = await self.engines.waitReady(id) }
            }
            await MainActor.run { self.warmingOthers = false }
        }
    }

    func shutdown() {
        engines.stopOwned()
        audio.stop()
    }

    private var lastDeviceUID: String?
    private var lastWarm: Bool?

    private func applyPrefs() {
        hotkey.spec = prefs.hotkey
        let pre = prefs.preRollMs * Recorder.rate / 1000
        let chunking = prefs.chunking
        recorder.queue.async { self.recorder.preRollSamples = pre; self.recorder.chunking = chunking }
        if lastDeviceUID != prefs.inputDeviceUID || lastWarm != prefs.warmMic {
            lastDeviceUID = prefs.inputDeviceUID
            lastWarm = prefs.warmMic
            audio.deviceUID = prefs.inputDeviceUID
            if micAuthorized {
                if prefs.warmMic { audio.restart() } else if phase == .idle { audio.stop() }
                micDeviceName = audio.activeDeviceName
            }
        }
        if prefs.keepAllWarm { warmOthers() }
    }

    private func switchEngine(to id: String) {
        engines.start(id)
        guard !prefs.keepAllWarm else { return }
        // Free the others once the new one is ready (keeps memory down on 16 GB).
        Task {
            _ = await engines.waitReady(id)
            await MainActor.run {
                for e in allEngines where e.id != id && self.prefs.engineID == id && self.current?.engineID != e.id {
                    if self.engines.state(e.id) != .offline { self.engines.stop(e.id) }
                }
            }
        }
    }

    func refreshPermissions() {
        let ax = AXIsProcessTrusted()
        if ax != axTrusted { axTrusted = ax; mlog("accessibility trusted=\(ax)") }
        if ax, !hotkey.isInstalled { mlog("hotkey tap installed=\(hotkey.install()) key=\(prefs.hotkey.label)") }
        let mic = AVCaptureDevice.authorizationStatus(for: .audio) == .authorized
        if mic != micAuthorized {
            micAuthorized = mic
            mlog("microphone authorized=\(mic)")
            if mic, prefs.warmMic { audio.start(); micDeviceName = audio.activeDeviceName }
        }
    }

    func requestMic() {
        AVCaptureDevice.requestAccess(for: .audio) { _ in DispatchQueue.main.async { self.refreshPermissions() } }
    }

    func requestAccessibility() {
        let opts = [kAXTrustedCheckOptionPrompt.takeUnretainedValue() as String: true] as CFDictionary
        _ = AXIsProcessTrustedWithOptions(opts)
    }

    var launchAtLogin: Bool {
        get { SMAppService.mainApp.status == .enabled }
        set {
            do { if newValue { try SMAppService.mainApp.register() } else { try SMAppService.mainApp.unregister() } }
            catch { lastError = "Launch at login: \(error.localizedDescription)" }
            objectWillChange.send()
        }
    }

    // MARK: hotkey gestures

    private func hotkeyDown() {
        let t0 = Date()
        defer { mlog(String(format: "hotkey down: event arrived %.0f ms late, pill shown after %.0f ms more", hotkey.lastDeliveryMs, Date().timeIntervalSince(t0) * 1000)) }
        if locked {  // hands-free: next press stops
            locked = false
            ignoreNextUp = true
            stopAndInsert()
            return
        }
        guard phase != .recording else { return }
        // Double-tap: a silent quick tap followed by another press = hands-free.
        if prefs.doubleTapLock, let t = lastTapAt, Date().timeIntervalSince(t) < 0.45, !lastTapHadSpeech {
            lastTapAt = nil
            downAt = nil
            startRecording()
            locked = true
            ignoreNextUp = true
            overlay.model.locked = true
            return
        }
        downAt = Date()
        locked = false
        ignoreNextUp = false
        startRecording()
    }

    private func hotkeyUp() {
        if ignoreNextUp { ignoreNextUp = false; return }
        guard phase == .recording, let d = downAt else { return }
        downAt = nil
        // No minimum: a quick tap with a word in it ("yo") is transcribed like any other.
        let quick = Date().timeIntervalSince(d) < 0.3
        lastTapAt = quick ? Date() : nil
        lastTapHadSpeech = true  // until the recorder says otherwise
        stopAndInsert(quickTap: quick)
    }

    /// Other keys while recording. Returns true to swallow.
    private func otherKey(_ code: Int64) -> Bool {
        if code == 53, let r = rewriting {   // Esc during "Writing prompt": type the plain words now
            rewriting = nil
            DispatchQueue.main.async { r.plain() }
            return true
        }
        guard phase == .recording else { return false }
        if code == 53 {  // Esc cancels
            DispatchQueue.main.async { self.locked = false; self.cancel(message: "Cancelled") }
            return true
        }
        // Holding the hotkey and pressing another key = a shortcut, not dictation.
        if !locked { DispatchQueue.main.async { self.cancel(message: nil) } }
        return false
    }

    // MARK: utterance

    private func startRecording() {
        guard micAuthorized else { overlay.set(.error("Microphone permission needed"), hideAfter: 2); requestMic(); return }
        switch engines.state(prefs.engineID) {
        case .notInstalled:
            overlay.set(.error("Install \(engineSpec(prefs.engineID).name) from the menu bar first"), hideAfter: 2.5); return
        case .installing(let s):
            overlay.set(.message("Installing: \(s)"), hideAfter: 2); return
        default: break
        }
        coldMicStop?.cancel()
        if !audio.isRunning { audio.start(); micDeviceName = audio.activeDeviceName }
        let engineID = prefs.engineID
        let lang = prefs.language, verbatim = prefs.verbatim, vocab = prefs.vocabulary
        let isWhisper = engineID == "whisper"
        let pipeline = ChunkPipeline { [engines] audio, previous in
            // Whisper takes a prompt: vocabulary plus the text so far keeps names and style consistent.
            let prompt = isWhisper ? (vocab + (previous.isEmpty ? "" : ". " + String(previous.suffix(400)))) : ""
            return try await engines.transcribe(engineID, samples: audio, language: lang, verbatim: verbatim, prompt: prompt)
        }
        let live = Live(engineID: engineID, pipeline: pipeline, app: NSWorkspace.shared.frontmostApplication)
        current = live
        if prefs.showPartial {
            pipeline.onPartial = { [weak self, weak live] text in
                // Live words are for long dictations while you're still talking; never flash them after release.
                DispatchQueue.main.async {
                    if let live, self?.current === live, live.releasedAt == nil { self?.overlay.model.partial = text }
                }
            }
        }
        recorder.begin { [weak pipeline] chunk in pipeline?.submit(chunk) }
        engines.prime(engineID)
        phase = .recording
        overlay.set(.listening)
        play(startSound)
        if engines.state(engineID) != .ready { engines.start(engineID) }

        // Read the cursor context now, off the main thread, so release costs nothing.
        DispatchQueue.global(qos: .userInitiated).async { [weak live] in
            TextInserter.enableAX(for: live?.app)
            let ctx = TextInserter.readContext()
            DispatchQueue.main.async { live?.context = ctx }
        }
    }

    private func cancel(message: String?) {
        guard phase == .recording else { return }
        recorder.cancel()
        current = nil
        phase = .idle
        locked = false
        overlay.set(message.map { .message($0) } ?? .hidden, hideAfter: message == nil ? nil : 0.8)
        scheduleColdMicStop()
    }

    private func stopAndInsert(quickTap: Bool = false) {
        guard phase == .recording, let live = current else { return }
        let releasedAt = Date()
        live.releasedAt = releasedAt
        overlay.model.partial = ""
        phase = .transcribing
        play(stopSound)
        let state = engines.state(live.engineID)
        overlay.set(state == .ready ? .transcribing : .loading(engineSpec(live.engineID).name))

        recorder.end(tailMs: prefs.tailMs) { [weak self] ending in
            guard let self else { return }
            live.endedAt = Date()
            live.speechMs = ending.speechMs
            mlog("utterance audio=\(String(format: "%.1f", Double(ending.allAudio.count) / 16000))s voiced=\(ending.speechMs)ms speech=\(ending.anySpeech)")
            if quickTap { DispatchQueue.main.async { self.lastTapHadSpeech = ending.anySpeech } }
            if ending.finalHasSpeech || (ending.anySpeech && live.pipeline.chunkCount == 0) {
                live.pipeline.submit(ending.finalChunk)
            }
            Task {
                let raw = await live.pipeline.finish()
                live.textAt = Date()
                await MainActor.run { self.finish(live, raw: raw, audio: ending.allAudio, anySpeech: ending.anySpeech) }
            }
        }
    }

    private func finish(_ live: Live, raw: String, audio: [Float], anySpeech: Bool) {
        defer {
            if current === live { current = nil; phase = .idle }
            scheduleColdMicStop()
        }
        if let err = live.pipeline.error, raw.isEmpty {
            overlay.set(.error(err), hideAfter: 3)
            lastError = err
            return
        }
        // Whisper-family models invent these on silence or noise; drop them when the clip had little speech.
        let hallucinations: Set<String> = ["thank you", "thanks for watching", "thank you for watching", "thanks", "you", "bye", "so",
                                           "yeah", "yes", "yep", "okay", "ok", "oh", "hmm", "mm", "mhm", "uh", "um", "ah", "i"]
        if hallucinations.contains(TextPipeline.normalize(raw)), live.speechMs < 300, live.pipeline.chunkCount <= 1 {
            mlog("dropped likely hallucination (\(raw.count) chars)")
            overlay.set(.message("Didn't catch that"), hideAfter: 1.0)
            return
        }
        guard anySpeech, !raw.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else {
            // A silent tap is likely the first half of a double-tap: stay quiet.
            if lastTapAt != nil, !lastTapHadSpeech || !anySpeech { overlay.set(.hidden) }
            else { overlay.set(.message("No speech heard"), hideAfter: 1.0) }
            return
        }
        let cleaned = TextPipeline.process(raw, prefs: prefs, context: live.context, bundleID: live.app?.bundleIdentifier)
        let wantsPrompt = prefs.promptEnabled && TextPipeline.style(for: live.app?.bundleIdentifier, prefs: prefs) == .prompt
        if wantsPrompt, let plain = Self.plainPrefix(cleaned) {   // "plain, …": this one stays as spoken
            deliver(plain, raw: raw, audio: audio, live: live, note: nil)
            return
        }
        let longEnough = cleaned.split(separator: " ").count >= 6   // "yes", "continue" stay as they are
        if wantsPrompt, longEnough, AIRewriter.shared.isReady, TextPipeline.snippet(for: raw, in: prefs.snippets) == nil {
            overlay.set(.rewriting)
            let started = Date()
            let id = UUID()
            let plainText = cleaned
            rewriting = (id, { [weak self] in
                mlog("rewrite skipped with Esc")
                self?.deliver(plainText, raw: raw, audio: audio, live: live, note: nil)
            })
            Task {
                let result: (String, String?)
                do { result = (try await AIRewriter.shared.rewrite(cleaned), nil) }
                catch {
                    mlog("rewrite failed: \(error.localizedDescription)")
                    result = (cleaned, "Prompt rewrite failed: \(error.localizedDescription)")
                }
                mlog(String(format: "rewrite %@ in %.0f ms (%d → %d chars)", result.1 == nil ? "ok" : "fell back",
                            Date().timeIntervalSince(started) * 1000, cleaned.count, result.0.count))
                await MainActor.run {
                    guard self.rewriting?.id == id else { return }   // Esc already typed the plain words
                    self.rewriting = nil
                    self.deliver(result.0, raw: raw, audio: audio, live: live, note: result.1)
                }
            }
            return
        }
        deliver(cleaned, raw: raw, audio: audio, live: live, note: nil)
    }

    private func deliver(_ text: String, raw: String, audio: [Float], live: Live, note: String?) {
        lastText = text
        insertWhenKeyReleased(text) { [weak self] in
            guard let self else { return }
            let latency = Date().timeIntervalSince(live.releasedAt ?? Date()) * 1000
            if let r = live.releasedAt {
                let ms = { (d: Date?) in d.map { Int($0.timeIntervalSince(r) * 1000) } ?? -1 }
                mlog("latency total=\(Int(latency)) audio_done=\(ms(live.endedAt)) text=\(ms(live.textAt)) engine=\(Int(live.pipeline.engineMs)) chunks=\(live.pipeline.chunkCount) audio_s=\(String(format: "%.1f", Double(audio.count) / 16000))")
            }
            self.lastLatencyMs = Int(latency.rounded())
            if let note { self.overlay.set(.error(note), hideAfter: 2.5) }
            else { self.overlay.set(.done(Int(latency.rounded())), hideAfter: 0.9) }
            let entry = HistoryEntry(engineID: live.engineID, text: text, rawText: raw,
                                     audioSeconds: Double(audio.count) / Double(Recorder.rate),
                                     engineMs: live.pipeline.engineMs, latencyMs: latency,
                                     chunks: live.pipeline.chunkCount, appName: live.app?.localizedName,
                                     hasAudio: self.prefs.saveAudio, bundleID: live.app?.bundleIdentifier)
            self.history.add(entry, audio: self.prefs.saveAudio ? audio : nil)
        }
    }

    /// Never paste while the hotkey (a modifier) is physically down: ⌥⌘V is not ⌘V.
    private func insertWhenKeyReleased(_ text: String, deadline: Date = Date().addingTimeInterval(3), done: @escaping () -> Void) {
        if hotkey.isDown && Date() < deadline {
            DispatchQueue.main.asyncAfter(deadline: .now() + 0.01) { self.insertWhenKeyReleased(text, deadline: deadline, done: done) }
            return
        }
        TextInserter.insert(text, method: prefs.insertMethod, restoreClipboard: prefs.restoreClipboard)
        done()
    }

    private func scheduleColdMicStop() {
        guard !prefs.warmMic else { return }
        coldMicStop?.cancel()
        let w = DispatchWorkItem { [weak self] in
            guard let self, self.phase == .idle, !self.prefs.warmMic else { return }
            self.audio.stop()
        }
        coldMicStop = w
        DispatchQueue.main.asyncAfter(deadline: .now() + 8, execute: w)
    }

    // MARK: re-transcribe / compare (History window)

    /// Runs a saved clip through one engine (whole clip, no chunking). Starts the engine if needed
    /// and, unless it's the active one or "keep all warm" is on, stops it afterwards.
    /// Benchmarks run one at a time so models never compete for the GPU.
    private var benchTail: Task<Void, Never>?

    func benchmark(_ entry: HistoryEntry, engine id: String) async -> (String, Double)? {
        let prev = benchTail
        let job = Task { () -> (String, Double)? in
            await prev?.value
            return await self.retranscribe(entry, engine: id, timedRuns: 2)
        }
        benchTail = Task { _ = await job.value }
        return await job.value
    }

    /// Transcribes a saved clip. With timedRuns > 0, first does an untimed warm-up pass and reports the
    /// fastest of the timed passes: steady-state speed, not load or first-run cost.
    func retranscribe(_ entry: HistoryEntry, engine id: String, timedRuns: Int = 0) async -> (String, Double)? {
        guard let audio = history.loadAudio(entry.id) else { return nil }
        let wasUp = engines.state(id) == .ready || engines.state(id) == .starting
        defer {
            if !wasUp, id != prefs.engineID, !prefs.keepAllWarm {
                DispatchQueue.main.async { self.engines.stop(id) }
            }
        }
        guard await engines.waitReady(id) else { return nil }
        let isWhisper = id == "whisper"
        func once() async -> TranscribeResult? {
            try? await engines.transcribe(id, samples: audio, language: prefs.language, verbatim: prefs.verbatim,
                                          prompt: isWhisper ? prefs.vocabulary : "")
        }
        guard var r = await once() else { return nil }
        if timedRuns > 0 {
            var best = Double.infinity
            for _ in 0..<timedRuns { if let t = await once() { best = min(best, t.engineMs); r = t } }
            if best.isFinite { r = TranscribeResult(text: r.text, engineMs: best) }
        }
        let text = TextPipeline.process(r.text, prefs: prefs, context: .unknown)
        return (text, r.engineMs)
    }
}

extension NSSound {
    func playSoftly() {
        volume = 0.25
        play()
    }
}
