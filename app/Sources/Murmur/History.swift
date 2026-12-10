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
    var bundleID: String? = nil

    var words: Int { text.split(whereSeparator: { $0.isWhitespace }).count }
}

struct UsageStats {
    var words = 0, dictations = 0, wordsToday = 0, dictationsToday = 0, wordsThisWeek = 0, streakDays = 0
    var audioSeconds = 0.0
    var wpm: Double { audioSeconds > 0 ? Double(words) / (audioSeconds / 60) : 0 }
    func minutesSaved(typingWPM: Int) -> Double { max(0, Double(words) / Double(max(1, typingWPM)) - audioSeconds / 60) }
}

struct DayCount: Identifiable { let day: Date; let words: Int; var id: Date { day } }
struct AppCount: Identifiable { let name: String; let bundleID: String?; let words: Int; var id: String { name } }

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
    func setDemoEntries(_ e: [HistoryEntry]) { entries = e }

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

    func usage(now: Date = Date()) -> UsageStats {
        var u = UsageStats()
        let cal = Calendar.current
        let today = cal.startOfDay(for: now)
        let weekAgo = cal.date(byAdding: .day, value: -6, to: today)!
        var days = Set<Date>()
        for e in entries {
            let w = e.words
            u.words += w; u.dictations += 1; u.audioSeconds += e.audioSeconds
            let d = cal.startOfDay(for: e.date)
            days.insert(d)
            if d == today { u.wordsToday += w; u.dictationsToday += 1 }
            if d >= weekAgo { u.wordsThisWeek += w }
        }
        var d = days.contains(today) ? today : cal.date(byAdding: .day, value: -1, to: today)!
        while days.contains(d) { u.streakDays += 1; d = cal.date(byAdding: .day, value: -1, to: d)! }
        return u
    }

    func wordsPerDay(days n: Int, now: Date = Date()) -> [DayCount] {
        let cal = Calendar.current
        let today = cal.startOfDay(for: now)
        var by: [Date: Int] = [:]
        for e in entries { by[cal.startOfDay(for: e.date), default: 0] += e.words }
        return (0..<n).reversed().map { i in
            let d = cal.date(byAdding: .day, value: -i, to: today)!
            return DayCount(day: d, words: by[d] ?? 0)
        }
    }

    func topApps(_ n: Int = 5) -> [AppCount] {
        var by: [String: (String?, Int)] = [:]
        for e in entries { let k = e.appName ?? "Unknown"; by[k] = (e.bundleID ?? by[k]?.0, (by[k]?.1 ?? 0) + e.words) }
        return by.map { AppCount(name: $0.key, bundleID: $0.value.0, words: $0.value.1) }.sorted { $0.words > $1.words }.prefix(n).map { $0 }
    }

    /// Names you say that aren't in your vocabulary yet: capitalized mid-sentence, seen at least twice.
    func vocabularySuggestions(excluding known: Set<String>, limit: Int = 12) -> [String] {
        var count: [String: Int] = [:]
        var common: Set<String> = ["I", "I'm", "I'll", "I've", "I'd", "OK", "Okay"]
        common.formUnion(Calendar.current.weekdaySymbols)
        common.formUnion(Calendar.current.monthSymbols)
        for e in entries.prefix(1000) {
            let words = e.text.split(whereSeparator: { $0.isWhitespace })
            for (i, raw) in words.enumerated() where i > 0 {
                let prev = words[i - 1]
                if let last = prev.last, ".!?".contains(last) { continue }
                let w = raw.trimmingCharacters(in: .punctuationCharacters)
                guard let f = w.first, f.isUppercase, w.count > 2, !common.contains(w), !known.contains(w.lowercased()) else { continue }
                count[w, default: 0] += 1
            }
        }
        return count.filter { $0.value >= 2 }.sorted { $0.value > $1.value }.prefix(limit).map(\.key)
    }

    func stats(engine: String, last n: Int = 200) -> LatencyStats? {
        let xs = entries.lazy.filter { $0.engineID == engine }.prefix(n).map(\.latencyMs).sorted()
        guard !xs.isEmpty else { return nil }
        func pct(_ p: Double) -> Double { xs[min(xs.count - 1, Int(Double(xs.count - 1) * p + 0.5))] }
        return LatencyStats(count: xs.count, p50: pct(0.5), p95: pct(0.95))
    }

    // MARK: playback

    private var sound: NSSound?
    private lazy var soundDelegate = SoundDone { [weak self] in DispatchQueue.main.async { self?.playingID = nil } }
    /// The entry whose recording is playing right now, if any.
    @Published private(set) var playingID: UUID?

    func play(_ id: UUID) {
        guard let samples = loadAudio(id) else { return }
        let wav = Self.wav(samples)
        sound?.stop()
        sound = NSSound(data: wav)
        sound?.delegate = soundDelegate
        playingID = sound?.play() == true ? id : nil
    }

    func stopPlayback() {
        sound?.stop()
        sound = nil
        playingID = nil
    }

    private final class SoundDone: NSObject, NSSoundDelegate {
        let done: () -> Void
        init(_ done: @escaping () -> Void) { self.done = done }
        func sound(_ sound: NSSound, didFinishPlaying flag: Bool) { done() }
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
