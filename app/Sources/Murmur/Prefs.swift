import Foundation

enum HotkeyChoice: String, CaseIterable, Identifiable {
    case commandShift, rightOption, rightCommand, rightControl, fn, controlOption
    var id: String { rawValue }
    var label: String {
        switch self {
        case .commandShift: return "Command + Shift ⌘⇧"
        case .rightOption: return "Right Option ⌥"
        case .rightCommand: return "Right Command ⌘"
        case .rightControl: return "Right Control ⌃"
        case .fn: return "Fn / Globe 🌐"
        case .controlOption: return "Control + Option ⌃⌥"
        }
    }
}

enum InsertMethod: String, CaseIterable, Identifiable {
    case paste, type
    var id: String { rawValue }
    var label: String { self == .paste ? "Paste (fastest, works everywhere)" : "Type keystrokes (for fields that block paste)" }
}

struct Replacement: Codable, Identifiable, Hashable {
    var id = UUID()
    var from: String
    var to: String
}

/// All user settings, persisted to UserDefaults on every change.
final class Prefs: ObservableObject {
    static let shared = Prefs()
    private let d = UserDefaults.standard

    @Published var engineID: String { didSet { d.set(engineID, forKey: "engineID") } }
    @Published var hotkey: HotkeyChoice { didSet { d.set(hotkey.rawValue, forKey: "hotkey") } }
    @Published var doubleTapLock: Bool { didSet { d.set(doubleTapLock, forKey: "doubleTapLock") } }
    @Published var warmMic: Bool { didSet { d.set(warmMic, forKey: "warmMic") } }
    @Published var inputDeviceUID: String { didSet { d.set(inputDeviceUID, forKey: "inputDeviceUID") } }
    @Published var preRollMs: Int { didSet { d.set(preRollMs, forKey: "preRollMs") } }
    @Published var tailMs: Int { didSet { d.set(tailMs, forKey: "tailMs") } }
    @Published var chunking: Bool { didSet { d.set(chunking, forKey: "chunking") } }
    @Published var language: String { didSet { d.set(language, forKey: "language") } }
    @Published var verbatim: Bool { didSet { d.set(verbatim, forKey: "verbatim") } }
    @Published var removeFillers: Bool { didSet { d.set(removeFillers, forKey: "removeFillers") } }
    @Published var smartSpacing: Bool { didSet { d.set(smartSpacing, forKey: "smartSpacing") } }
    @Published var spokenCommands: Bool { didSet { d.set(spokenCommands, forKey: "spokenCommands") } }
    @Published var insertMethod: InsertMethod { didSet { d.set(insertMethod.rawValue, forKey: "insertMethod") } }
    @Published var restoreClipboard: Bool { didSet { d.set(restoreClipboard, forKey: "restoreClipboard") } }
    @Published var sounds: Bool { didSet { d.set(sounds, forKey: "sounds") } }
    @Published var keepAllWarm: Bool { didSet { d.set(keepAllWarm, forKey: "keepAllWarm") } }
    @Published var saveAudio: Bool { didSet { d.set(saveAudio, forKey: "saveAudio") } }
    @Published var showPartial: Bool { didSet { d.set(showPartial, forKey: "showPartial") } }
    @Published var vocabulary: String { didSet { d.set(vocabulary, forKey: "vocabulary") } }
    @Published var replacements: [Replacement] {
        didSet { d.set(try? JSONEncoder().encode(replacements), forKey: "replacements") }
    }

    private init() {
        d.register(defaults: [
            "engineID": "cohere-nano", "hotkey": HotkeyChoice.rightOption.rawValue, "doubleTapLock": true,
            "warmMic": true, "inputDeviceUID": "", "preRollMs": 300, "tailMs": 60, "chunking": true,
            "language": "en", "verbatim": false, "removeFillers": true, "smartSpacing": true,
            "spokenCommands": true, "insertMethod": InsertMethod.paste.rawValue, "restoreClipboard": true,
            "sounds": true, "keepAllWarm": false, "saveAudio": true, "showPartial": true,
            "vocabulary": "",
        ])
        engineID = d.string(forKey: "engineID")!
        hotkey = HotkeyChoice(rawValue: d.string(forKey: "hotkey")!) ?? .rightOption
        doubleTapLock = d.bool(forKey: "doubleTapLock")
        warmMic = d.bool(forKey: "warmMic")
        inputDeviceUID = d.string(forKey: "inputDeviceUID")!
        preRollMs = d.integer(forKey: "preRollMs")
        tailMs = d.integer(forKey: "tailMs")
        chunking = d.bool(forKey: "chunking")
        language = d.string(forKey: "language")!
        verbatim = d.bool(forKey: "verbatim")
        removeFillers = d.bool(forKey: "removeFillers")
        smartSpacing = d.bool(forKey: "smartSpacing")
        spokenCommands = d.bool(forKey: "spokenCommands")
        insertMethod = InsertMethod(rawValue: d.string(forKey: "insertMethod")!) ?? .paste
        restoreClipboard = d.bool(forKey: "restoreClipboard")
        sounds = d.bool(forKey: "sounds")
        keepAllWarm = d.bool(forKey: "keepAllWarm")
        saveAudio = d.bool(forKey: "saveAudio")
        showPartial = d.bool(forKey: "showPartial")
        vocabulary = d.string(forKey: "vocabulary")!
        if let data = d.data(forKey: "replacements"), let r = try? JSONDecoder().decode([Replacement].self, from: data) {
            replacements = r
        } else {
            replacements = [
                Replacement(from: "git hub", to: "GitHub"),
                Replacement(from: "mac book", to: "MacBook"),
                Replacement(from: "java script", to: "JavaScript"),
            ]
        }
    }
}
