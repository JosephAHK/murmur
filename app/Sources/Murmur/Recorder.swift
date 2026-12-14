import Foundation

/// Owns the pre-roll ring and the current utterance. Everything runs on `queue`.
///
/// While you hold the key it watches for pauses; each pause after a few seconds of speech
/// hands a finished chunk to `onChunk` so the engine transcribes it while you keep talking.
/// On release only the audio after the last pause is left to transcribe.
final class Recorder {
    static let rate = 16000
    let queue = DispatchQueue(label: "murmur.recorder", qos: .userInteractive)

    // Tunables (set from prefs on the queue)
    var preRollSamples = 4800
    var chunking = true

    // Pre-roll ring: the last 2 s of audio, always filled while the mic is warm.
    private var ring = [Float](repeating: 0, count: 32000)
    private var ringPos = 0
    private var ringFilled = 0

    private var utterance: Utterance?
    var onLevel: ((Float) -> Void)?

    private final class Utterance {
        var samples: [Float] = []
        var committed = 0               // samples before this index are already sent as chunks
        var frameRMS: [Float] = []      // per 20 ms frame, for the whole utterance
        var pendingFrame: [Float] = []
        var silentRun = 0               // consecutive silent frames
        var speechSinceCommit = 0       // speech frames since the last cut
        var speechTotal = 0
        var run = 0                     // current run of consecutive speech frames
        var longestRun = 0              // longest run in the whole utterance
        var longestRunSinceCommit = 0
        var noiseFloor: Float = 0.003
        var onChunk: ([Float]) -> Void
        init(onChunk: @escaping ([Float]) -> Void) { self.onChunk = onChunk }
    }

    private static let frame = 320                 // 20 ms
    private static let minChunkSamples = 4 * rate  // don't cut before 4 s of audio
    // 600 ms of silence = a pause. Breaths and thinking pauses inside a sentence run 300-500 ms;
    // cutting there made the model close a sentence mid-thought ("pump out. As many reps").
    private static let pauseFrames = 30
    private static let forceCutSamples = 25 * rate // cut at the quietest point if no pause by 25 s

    func feed(_ s: [Float]) {
        queue.async { self._feed(s) }
    }

    private func _feed(_ s: [Float]) {
        for x in s {
            ring[ringPos] = x
            ringPos = (ringPos + 1) % ring.count
        }
        ringFilled = min(ring.count, ringFilled + s.count)

        var sum: Float = 0
        for x in s { sum += x * x }
        let rms = s.isEmpty ? 0 : (sum / Float(s.count)).squareRoot()

        guard let u = utterance else { return }
        onLevel?(rms)
        u.samples.append(contentsOf: s)
        u.pendingFrame.append(contentsOf: s)
        while u.pendingFrame.count >= Self.frame {
            let f = u.pendingFrame.prefix(Self.frame)
            u.pendingFrame.removeFirst(Self.frame)
            var fs: Float = 0
            for x in f { fs += x * x }
            analyzeFrame(u, rms: (fs / Float(Self.frame)).squareRoot())
        }
    }

    private func analyzeFrame(_ u: Utterance, rms: Float) {
        u.frameRMS.append(rms)
        // Adaptive noise floor: drops instantly, rises slowly.
        u.noiseFloor = rms < u.noiseFloor ? rms : u.noiseFloor + (rms - u.noiseFloor) * 0.002
        u.noiseFloor = max(u.noiseFloor, 0.0004)
        let speech = rms > max(u.noiseFloor * 3.2, 0.006)
        if speech {
            u.silentRun = 0
            u.speechSinceCommit += 1
            u.speechTotal += 1
            u.run += 1
            u.longestRun = max(u.longestRun, u.run)
            u.longestRunSinceCommit = max(u.longestRunSinceCommit, u.run)
        } else {
            u.silentRun += 1
            u.run = 0
        }
        guard chunking else { return }
        let end = u.frameRMS.count * Self.frame
        let pending = end - u.committed
        if u.silentRun == Self.pauseFrames, pending >= Self.minChunkSamples, u.speechSinceCommit >= 25 {
            // Cut in the middle of the pause.
            cut(u, at: end - (Self.pauseFrames / 2) * Self.frame)
        } else if pending >= Self.forceCutSamples {
            // No pause: cut at the quietest frame of the last 3 s.
            let lastFrames = 150
            let startF = max(u.committed / Self.frame, u.frameRMS.count - lastFrames)
            var best = startF, bestV = Float.greatestFiniteMagnitude
            for i in startF..<u.frameRMS.count where u.frameRMS[i] < bestV { bestV = u.frameRMS[i]; best = i }
            cut(u, at: best * Self.frame + Self.frame / 2)
        }
    }

    private func cut(_ u: Utterance, at idx: Int) {
        let idx = min(max(idx, u.committed), u.samples.count)
        guard idx > u.committed else { return }
        let chunk = Array(u.samples[u.committed..<idx])
        u.committed = idx
        u.speechSinceCommit = 0
        u.longestRunSinceCommit = 0
        u.onChunk(chunk)
    }

    /// Starts an utterance seeded with the pre-roll. `onChunk` runs on the recorder queue.
    func begin(onChunk: @escaping ([Float]) -> Void) {
        queue.async {
            let u = Utterance(onChunk: onChunk)
            let n = min(self.preRollSamples, self.ringFilled)
            if n > 0 {
                var pre = [Float](repeating: 0, count: n)
                let start = (self.ringPos - n + self.ring.count) % self.ring.count
                for i in 0..<n { pre[i] = self.ring[(start + i) % self.ring.count] }
                u.samples = pre
                // Run VAD over the pre-roll too so speech in it counts.
                u.pendingFrame = pre
                while u.pendingFrame.count >= Self.frame {
                    let f = u.pendingFrame.prefix(Self.frame)
                    u.pendingFrame.removeFirst(Self.frame)
                    var fs: Float = 0
                    for x in f { fs += x * x }
                    self.analyzeFrame(u, rms: (fs / Float(Self.frame)).squareRoot())
                }
            }
            self.utterance = u
        }
    }

    struct Ending {
        let finalChunk: [Float]
        let finalHasSpeech: Bool
        let allAudio: [Float]
        let anySpeech: Bool
        let speechMs: Int       // total voiced time
    }

    /// Real speech is sustained: at least 5 consecutive voiced frames (100 ms). Clicks, breaths and
    /// headset hiss are one or two frames, so a silent hold never reaches the model.
    static let minSpeechRun = 5

    /// Ends the utterance after `tailMs` more audio and returns what's left to transcribe.
    func end(tailMs: Int, completion: @escaping (Ending) -> Void) {
        queue.asyncAfter(deadline: .now() + .milliseconds(max(0, tailMs))) {
            guard let u = self.utterance else { return }
            self.utterance = nil
            let rest = Array(u.samples[u.committed...])
            completion(Ending(finalChunk: rest, finalHasSpeech: u.longestRunSinceCommit >= Self.minSpeechRun,
                              allAudio: u.samples, anySpeech: u.longestRun >= Self.minSpeechRun,
                              speechMs: u.speechTotal * 20))
        }
    }

    func cancel() {
        queue.async { self.utterance = nil }
    }
}

/// Transcribes chunks strictly in order, each with the text so far as context,
/// while recording continues.
final class ChunkPipeline {
    private let lock = NSLock()
    private var tail: Task<Void, Never>?
    private var text = ""
    private var lastAudio: [Float] = []
    private(set) var engineMs: Double = 0
    private(set) var error: String?
    private(set) var chunkCount = 0
    let transcribe: ([Float], String) async throws -> TranscribeResult
    var onPartial: ((String) -> Void)?

    /// Audio each side of a cut that the seam check hears.
    private static let seamSamples = 2 * Recorder.rate

    init(transcribe: @escaping ([Float], String) async throws -> TranscribeResult) {
        self.transcribe = transcribe
    }

    func submit(_ audio: [Float]) {
        lock.lock()
        let prev = tail
        chunkCount += 1
        tail = Task { [weak self] in
            await prev?.value
            guard let self else { return }
            let (context, before) = self.lock.withLock { (self.text, self.lastAudio) }
            do {
                let r = try await self.transcribe(audio, context)
                var heard: Bool?
                if TextPipeline.seamNeedsAudio(context, r.text), !before.isEmpty {
                    // The model closed a sentence at the cut. Hear the audio across it to tell a real
                    // sentence end from a pause mid-sentence.
                    let window = Array(before.suffix(Self.seamSamples)) + Array(audio.prefix(Self.seamSamples))
                    if let w = try? await self.transcribe(window, "") {
                        heard = TextPipeline.heardContinuous(w.text, context, r.text)
                    }
                }
                self.lock.withLock {
                    if !r.text.isEmpty { self.text = TextPipeline.seam(self.text, r.text, heardContinuous: heard) }
                    self.lastAudio = audio
                    self.engineMs = r.engineMs  // the last chunk's time is what you wait for
                }
                self.onPartial?(self.lock.withLock { self.text })
            } catch {
                self.lock.withLock { self.error = error.localizedDescription }
            }
        }
        lock.unlock()
    }

    func finish() async -> String {
        let t = lock.withLock { tail }
        await t?.value
        return lock.withLock { text }
    }
}
