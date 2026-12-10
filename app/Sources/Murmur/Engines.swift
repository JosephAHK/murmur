import Foundation

/// Where engines, models, logs and history live.
///  - MURMUR_HOME, if set
///  - a source checkout, for builds made with build.sh (Info.plist MurmurDevRoot)
///  - ~/Library/Application Support/Murmur for the released app, seeded from the bundle
enum Paths {
    static let root: URL = {
        if let env = ProcessInfo.processInfo.environment["MURMUR_HOME"], !env.isEmpty { return URL(fileURLWithPath: env) }
        if let dev = Bundle.main.object(forInfoDictionaryKey: "MurmurDevRoot") as? String, !dev.isEmpty {
            return URL(fileURLWithPath: dev)
        }
        return FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0].appendingPathComponent("Murmur")
    }()
    static var engines: URL { root.appendingPathComponent("engines") }
    static var logs: URL { root.appendingPathComponent("logs") }
    static var history: URL { root.appendingPathComponent("history") }
    static var bench: URL { root.appendingPathComponent("bench") }

    /// Copies the engine sources shipped inside the app into `root/engines`, keeping installed venvs.
    /// If an engine's requirements changed, it's marked for reinstall.
    static func prepare() {
        let fm = FileManager.default
        for d in [root, engines, logs, history] { try? fm.createDirectory(at: d, withIntermediateDirectories: true) }
        guard let bundled = Bundle.main.resourceURL?.appendingPathComponent("engines"),
              fm.fileExists(atPath: bundled.path), bundled.standardizedFileURL != engines.standardizedFileURL else { return }
        let items = (try? fm.contentsOfDirectory(atPath: bundled.path)) ?? []
        for item in items {
            let src = bundled.appendingPathComponent(item), dst = engines.appendingPathComponent(item)
            var isDir: ObjCBool = false
            fm.fileExists(atPath: src.path, isDirectory: &isDir)
            if isDir.boolValue {
                try? fm.createDirectory(at: dst, withIntermediateDirectories: true)
                for f in (try? fm.contentsOfDirectory(atPath: src.path)) ?? [] {
                    let s = src.appendingPathComponent(f), t = dst.appendingPathComponent(f)
                    let old = try? Data(contentsOf: t), new = try? Data(contentsOf: s)
                    if old == new { continue }
                    if f == "requirements.txt" || f == "models.txt" { try? fm.removeItem(at: dst.appendingPathComponent(".installed")) }
                    try? fm.removeItem(at: t)
                    try? fm.copyItem(at: s, to: t)
                }
            } else if (try? Data(contentsOf: dst)) != (try? Data(contentsOf: src)) {
                try? fm.removeItem(at: dst)
                try? fm.copyItem(at: src, to: dst)
            }
        }
    }
}

/// MURMUR_PORT_OFFSET shifts every engine's port, so a test copy never collides with a running Murmur.
let enginePortOffset = Int(ProcessInfo.processInfo.environment["MURMUR_PORT_OFFSET"] ?? "") ?? 0

struct EngineSpec: Identifiable, Hashable {
    let id: String       // folder name under <root>/engines
    let name: String
    let detail: String
    private let basePort: Int
    var port: Int { basePort + enginePortOffset }
    let memoryGB: Double
    init(id: String, name: String, detail: String, port: Int, memoryGB: Double) {
        self.id = id; self.name = name; self.detail = detail; self.basePort = port; self.memoryGB = memoryGB
    }
}

let allEngines: [EngineSpec] = [
    EngineSpec(id: "cohere-nano", name: "Cohere Transcribe 2 Nano", detail: "450M · bf16 · MLX · 14 languages", port: 8713, memoryGB: 1.3),
    EngineSpec(id: "parakeet", name: "NVIDIA Parakeet TDT v2", detail: "600M · fp32 · MLX · English", port: 8712, memoryGB: 2.8),
    EngineSpec(id: "cohere-2", name: "Cohere Transcribe 2", detail: "full size · bf16 · MLX · 14 languages", port: 8714, memoryGB: 5.0),
    EngineSpec(id: "whisper", name: "Whisper large-v3-turbo", detail: "809M · fp16 · MLX · 99 languages", port: 8711, memoryGB: 2.0),
]

func engineSpec(_ id: String) -> EngineSpec { allEngines.first { $0.id == id } ?? allEngines[0] }

enum EngineState: Equatable {
    case notInstalled, installing(String), offline, starting, ready, failed(String)
    var label: String {
        switch self {
        case .notInstalled: return "Not installed"
        case .installing(let step): return step
        case .offline: return "Off"
        case .starting: return "Loading…"
        case .ready: return "Ready"
        case .failed(let e): return "Failed: \(e)"
        }
    }
}

struct TranscribeResult {
    let text: String
    let engineMs: Double
}

enum EngineError: LocalizedError {
    case notReady(String), server(String)
    var errorDescription: String? {
        switch self {
        case .notReady(let n): return "\(n) didn't finish loading"
        case .server(let m): return m
        }
    }
}

/// Starts, stops and talks to the engine servers in <root>/engines/<id>/run.sh.
/// An engine already listening on its port (started by bench.py or by hand) is adopted.
final class EngineManager: ObservableObject {
    @Published private(set) var states: [String: EngineState] = [:]
    private var procs: [String: Process] = [:]
    private var timer: Timer?
    let root = Paths.root
    private let session: URLSession = {
        let c = URLSessionConfiguration.ephemeral
        c.timeoutIntervalForRequest = 180
        c.httpMaximumConnectionsPerHost = 4
        c.requestCachePolicy = .reloadIgnoringLocalCacheData
        return URLSession(configuration: c)
    }()
    private let healthSession: URLSession = {
        let c = URLSessionConfiguration.ephemeral
        c.timeoutIntervalForRequest = 0.6
        return URLSession(configuration: c)
    }()

    init() {
        for e in allEngines { states[e.id] = .offline }
        for e in allEngines where !isInstalled(e.id) { states[e.id] = .notInstalled }
        timer = Timer.scheduledTimer(withTimeInterval: 1.0, repeats: true) { [weak self] _ in self?.pollAll() }
        pollAll()
    }

    func state(_ id: String) -> EngineState { states[id] ?? .offline }

    /// Fixed states for rendered screenshots; stops live polling.
    func setDemo(_ s: [String: EngineState]) {
        timer?.invalidate()
        timer = nil
        demo = true
        states = s
    }
    private var demo = false

    func pollAll() { if demo { return }; for e in allEngines { poll(e) } }

    private func poll(_ e: EngineSpec, done: ((EngineState) -> Void)? = nil) {
        let url = URL(string: "http://127.0.0.1:\(e.port)/health")!
        healthSession.dataTask(with: url) { [weak self] data, _, _ in
            guard let self else { return }
            var health: EngineState? = nil
            if let data, let j = try? JSONSerialization.jsonObject(with: data) as? [String: Any] {
                if j["ready"] as? Bool == true { health = .ready }
                else if let err = j["error"] as? String { health = .failed(err) }
                else { health = .starting }
            }
            DispatchQueue.main.async {
                if self.demo { return }
                let s: EngineState
                if case .installing = self.state(e.id) { done?(self.state(e.id)); return }
                if let health { s = health }
                else if !self.isInstalled(e.id) { s = .notInstalled }
                else if self.procs[e.id]?.isRunning == true { s = .starting }
                else if case .failed = self.state(e.id) { s = self.state(e.id) }
                else { s = .offline }
                if self.states[e.id] != s { self.states[e.id] = s }
                done?(s)
            }
        }.resume()
    }

    func isInstalled(_ id: String) -> Bool {
        FileManager.default.fileExists(atPath: root.appendingPathComponent("engines/\(id)/.installed").path)
    }

    /// Runs engines/install.sh <id> (venv + pinned packages + model download), then starts it.
    func install(_ id: String, thenStart: Bool = true) {
        dispatchPrecondition(condition: .onQueue(.main))
        if case .installing = state(id) { return }
        states[id] = .installing("Preparing…")
        let p = Process()
        p.executableURL = URL(fileURLWithPath: "/bin/bash")
        p.arguments = [root.appendingPathComponent("engines/install.sh").path, id]
        let pipe = Pipe()
        p.standardOutput = pipe
        p.standardError = pipe
        let logURL = root.appendingPathComponent("logs/install-\(id).log")
        FileManager.default.createFile(atPath: logURL.path, contents: nil)
        let log = try? FileHandle(forWritingTo: logURL)
        pipe.fileHandleForReading.readabilityHandler = { [weak self] h in
            let data = h.availableData
            guard !data.isEmpty else { return }
            log?.write(data)
            let lines = String(decoding: data, as: UTF8.self).split(whereSeparator: \.isNewline)
            if let step = lines.last(where: { $0.hasPrefix("STEP ") }) {
                let text = String(step.dropFirst(5))
                DispatchQueue.main.async { self?.states[id] = .installing(text) }
            }
        }
        p.terminationHandler = { [weak self] proc in
            pipe.fileHandleForReading.readabilityHandler = nil
            try? log?.close()
            DispatchQueue.main.async {
                guard let self else { return }
                if proc.terminationStatus == 0 {
                    self.states[id] = .offline
                    if thenStart { self.start(id) }
                } else {
                    self.states[id] = .failed("install failed (see logs/install-\(id).log)")
                }
            }
        }
        do { try p.run() } catch { states[id] = .failed("couldn't run install.sh") }
    }

    func start(_ id: String) {
        dispatchPrecondition(condition: .onQueue(.main))
        let s = state(id)
        if s == .ready || s == .starting { return }
        if case .installing = s { return }
        guard isInstalled(id) else { states[id] = .notInstalled; return }
        let script = root.appendingPathComponent("engines/\(id)/run.sh")
        let logURL = root.appendingPathComponent("logs/\(id).log")
        FileManager.default.createFile(atPath: logURL.path, contents: nil)
        let log = try? FileHandle(forWritingTo: logURL)
        log?.seekToEndOfFile()
        let p = Process()
        p.executableURL = URL(fileURLWithPath: "/bin/bash")
        p.arguments = [script.path]
        var env = ProcessInfo.processInfo.environment
        env["PORT"] = String(engineSpec(id).port)
        p.environment = env
        p.standardOutput = log
        p.standardError = log
        p.terminationHandler = { [weak self] _ in DispatchQueue.main.async { self?.pollAll() } }
        do {
            try p.run()
            procs[id] = p
            states[id] = .starting
        } catch {
            states[id] = .failed("couldn't launch run.sh: \(error.localizedDescription)")
        }
    }

    func stop(_ id: String) {
        dispatchPrecondition(condition: .onQueue(.main))
        if let p = procs[id], p.isRunning { p.terminate() }
        procs[id] = nil
        // Also stop an adopted server we didn't launch.
        let port = engineSpec(id).port
        let lsof = Process()
        lsof.executableURL = URL(fileURLWithPath: "/usr/sbin/lsof")
        lsof.arguments = ["-ti", "tcp:\(port)", "-sTCP:LISTEN"]
        let pipe = Pipe()
        lsof.standardOutput = pipe
        try? lsof.run()
        lsof.waitUntilExit()
        let pids = String(data: pipe.fileHandleForReading.readDataToEndOfFile(), encoding: .utf8)?
            .split(whereSeparator: \.isNewline).compactMap { Int32($0) } ?? []
        for pid in pids { kill(pid, SIGTERM) }
        states[id] = isInstalled(id) ? .offline : .notInstalled
    }

    /// On quit, models are left running so the next launch picks them up instantly;
    /// each one exits by itself after 15 minutes without the app checking in.
    func stopOwned() {}

    /// Wakes the GPU and the model's caches while you're still talking, so the real request
    /// at release doesn't pay for an idle GPU. Fire-and-forget.
    func prime(_ id: String) {
        guard state(id) == .ready else { return }
        let spec = engineSpec(id)
        var req = URLRequest(url: URL(string: "http://127.0.0.1:\(spec.port)/transcribe")!)
        req.httpMethod = "POST"
        req.setValue("en", forHTTPHeaderField: "X-Language")
        var rng = SystemRandomNumberGenerator()
        let noise = (0..<8000).map { _ in Float(Int(rng.next() % 2001) - 1000) / 100_000 }
        let body = noise.withUnsafeBufferPointer { Data(buffer: $0) }
        session.uploadTask(with: req, from: body).resume()
    }

    /// Waits until the engine reports ready (starting it if needed).
    func waitReady(_ id: String, timeout: TimeInterval = 180) async -> Bool {
        if state(id) == .ready { return true }
        await MainActor.run { self.start(id) }
        let deadline = Date().addingTimeInterval(timeout)
        while Date() < deadline {
            let s: EngineState = await withCheckedContinuation { cont in
                DispatchQueue.main.async { self.poll(engineSpec(id)) { cont.resume(returning: $0) } }
            }
            if s == .ready { return true }
            if case .failed = s { return false }
            if s == .notInstalled { return false }
            try? await Task.sleep(nanoseconds: 150_000_000)
        }
        return false
    }

    func transcribe(_ id: String, samples: [Float], language: String, verbatim: Bool, prompt: String) async throws -> TranscribeResult {
        let spec = engineSpec(id)
        if state(id) != .ready {
            guard await waitReady(id) else { throw EngineError.notReady(spec.name) }
        }
        var req = URLRequest(url: URL(string: "http://127.0.0.1:\(spec.port)/transcribe")!)
        req.httpMethod = "POST"
        req.setValue(language, forHTTPHeaderField: "X-Language")
        req.setValue(verbatim ? "verbatim" : "clean", forHTTPHeaderField: "X-Mode")
        let enc = prompt.addingPercentEncoding(withAllowedCharacters: .alphanumerics) ?? ""
        if !enc.isEmpty { req.setValue(enc, forHTTPHeaderField: "X-Prompt") }
        let body = samples.withUnsafeBufferPointer { Data(buffer: $0) }
        let (data, resp) = try await session.upload(for: req, from: body)
        guard let j = try JSONSerialization.jsonObject(with: data) as? [String: Any] else {
            throw EngineError.server("bad response from \(spec.name)")
        }
        if (resp as? HTTPURLResponse)?.statusCode != 200 {
            throw EngineError.server("\(spec.name): \(j["error"] as? String ?? "error")")
        }
        return TranscribeResult(text: j["text"] as? String ?? "", engineMs: j["ms"] as? Double ?? 0)
    }
}
