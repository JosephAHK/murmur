import AppKit
import Foundation

struct HistoryEntry: Codable, Identifiable, Hashable {
    var id = UUID()
    var date = Date()
    var engineID: String
    var text: String
    var rawText: String
    var audioSeconds: Double
    var engineMs: Double      // inference time of the last chunk (what you waited on)
    var latencyMs: Double     // key release → text inserted
    var chunks: Int
    var appName: String?
    var hasAudio: Bool
}

struct LatencyStats {
    let count: Int
    let p50: Double
    let p95: Double
}

/// Dictation history in <root>/history (history.json + audio/<id>.f32).
final class HistoryStore: ObservableObject {
    @Published private(set) var entries: [HistoryEntry] = []
    let dir = Paths.history
    private var file: URL { dir.appendingPathComponent("history.json") }
    private let io = DispatchQueue(label: "murmur.history", qos: .utility)
    private let maxEntries = 5000

    init() {
        try? FileManager.default.createDirectory(at: dir.appendingPathComponent("audio"), withIntermediateDirectories: true)
        if let data = try? Data(contentsOf: file) {
            let dec = JSONDecoder()
            dec.dateDecodingStrategy = .iso8601
            entries = (try? dec.decode([HistoryEntry].self, from: data)) ?? []
        }
    }

    func audioURL(_ id: UUID) -> URL { dir.appendingPathComponent("audio/\(id.uuidString).f32") }

    func add(_ e: HistoryEntry, audio: [Float]?) {
        entries.insert(e, at: 0)
        var dropped: [HistoryEntry] = []
        if entries.count > maxEntries { dropped = Array(entries[maxEntries...]); entries.removeLast(entries.count - maxEntries) }
        let snapshot = entries
        io.async {
            if let audio { try? audio.withUnsafeBufferPointer { Data(buffer: $0) }.write(to: self.audioURL(e.id)) }
            for d in dropped { try? FileManager.default.removeItem(at: self.audioURL(d.id)) }
            self.save(snapshot)
        }
    }

    func addDemo(_ e: HistoryEntry) { entries.insert(e, at: 0) }

    func delete(_ id: UUID) {
        entries.removeAll { $0.id == id }
        let snapshot = entries
        io.async {
            try? FileManager.default.removeItem(at: self.audioURL(id))
            self.save(snapshot)
        }
    }

    func clear() {
        let ids = entries.map(\.id)
        entries = []
        io.async {
            for id in ids { try? FileManager.default.removeItem(at: self.audioURL(id)) }
            self.save([])
        }
    }

    private func save(_ list: [HistoryEntry]) {
        let enc = JSONEncoder()
        enc.dateEncodingStrategy = .iso8601
        if let data = try? enc.encode(list) { try? data.write(to: file, options: .atomic) }
    }

    func loadAudio(_ id: UUID) -> [Float]? {
        guard let data = try? Data(contentsOf: audioURL(id)) else { return nil }
        return data.withUnsafeBytes { Array($0.bindMemory(to: Float.self)) }
    }

    func stats(engine: String, last n: Int = 200) -> LatencyStats? {
        let xs = entries.lazy.filter { $0.engineID == engine }.prefix(n).map(\.latencyMs).sorted()
        guard !xs.isEmpty else { return nil }
        func pct(_ p: Double) -> Double { xs[min(xs.count - 1, Int(Double(xs.count - 1) * p + 0.5))] }
        return LatencyStats(count: xs.count, p50: pct(0.5), p95: pct(0.95))
    }

    // MARK: playback

    private var sound: NSSound?

    func play(_ id: UUID) {
        guard let samples = loadAudio(id) else { return }
        let wav = Self.wav(samples)
        sound?.stop()
        sound = NSSound(data: wav)
        sound?.play()
    }

    static func wav(_ s: [Float], rate: Int = 16000) -> Data {
        var d = Data()
        func u32(_ v: UInt32) { var x = v.littleEndian; d.append(Data(bytes: &x, count: 4)) }
        func u16(_ v: UInt16) { var x = v.littleEndian; d.append(Data(bytes: &x, count: 2)) }
        let dataLen = UInt32(s.count * 2)
        d.append("RIFF".data(using: .ascii)!); u32(36 + dataLen)
        d.append("WAVEfmt ".data(using: .ascii)!); u32(16); u16(1); u16(1); u32(UInt32(rate)); u32(UInt32(rate * 2)); u16(2); u16(16)
        d.append("data".data(using: .ascii)!); u32(dataLen)
        var pcm = [Int16](repeating: 0, count: s.count)
        for i in s.indices { pcm[i] = Int16(max(-1, min(1, s[i])) * 32767) }
        pcm.withUnsafeBufferPointer { d.append(Data(buffer: $0)) }
        return d
    }
}
