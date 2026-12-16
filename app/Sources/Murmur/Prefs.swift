import Foundation

enum InsertMethod: String, CaseIterable, Identifiable {
    case paste, type
    var id: String { rawValue }
    var label: String { self == .paste ? "Paste (fastest, works everywhere)" : "Type keystrokes (for fields that block paste)" }
}

struct Snippet: Codable, Identifiable, Hashable {
    var id = UUID()
    var trigger: String
    var text: String
}

enum WritingStyle: String, Codable, CaseIterable, Identifiable {
    case standard, casual, formal, raw, prompt
    var id: String { rawValue }
    var label: String {
        switch self {
        case .standard: return "Standard"
        case .casual: return "Casual"
        case .formal: return "Formal"
        case .raw: return "Raw"
        case .prompt: return "Prompt engineer"
        }
    }
    var detail: String {
        switch self {
        case .standard: return "Cleaned up, fitted to the cursor"
        case .casual: return "lowercase start, no final period"
        case .formal: return "Capitalized, always ends with punctuation"
        case .raw: return "Exactly what the model wrote, for code and terminals"
        case .prompt: return "Rewritten into an engineered prompt by Gemini or Claude (your key)"
        }
    }
    var example: String {
        switch self {
        case .standard: return "Sounds good, see you at two."
        case .casual: return "sounds good, see you at two"
        case .formal: return "Sounds good. See you at two."
        case .raw: return "um sounds good see you at two"
        case .prompt: return "Goal: … Requirements: … Done when: …"
        }
    }
}

struct AppStyle: Codable, Identifiable, Hashable {
    var id = UUID()
    var bundleID: String
    var appName: String
    var style: WritingStyle
}

struct Replacement: Codable, Identifiable, Hashable {
    var id = UUID()
    var from: String
    var to: String
}

/// All user settings, persisted to UserDefaults on every change.
final class Prefs: ObservableObject {
    static let shared = Prefs()
    /// Demo renders (MURMUR_DEMO=1) use a throwaway store so they never touch real settings.
    private let d: UserDefaults = {
        guard ProcessInfo.processInfo.environment["MURMUR_DEMO"] != nil else { return .standard }
        let name = "murmur.demo.\(getpid())"
        let u = UserDefaults(suiteName: name)!
        u.removePersistentDomain(forName: name)
        return u
    }()

    @Published var engineID: String { didSet { d.set(engineID, forKey: "engineID") } }
    @Published var hotkey: HotkeySpec { didSet { d.set(try? JSONEncoder().encode(hotkey), forKey: "hotkeySpec") } }
    @Published var doubleTapLock: Bool { didSet { d.set(doubleTapLock, forKey: "doubleTapLock") } }
    @Published var warmMic: Bool { didSet { d.set(warmMic, forKey: "warmMic") } }
    @Published var inputDeviceUID: String { didSet { d.set(inputDeviceUID, forKey: "inputDeviceUID") } }
    @Published var preRollMs: Int { didSet { d.set(preRollMs, forKey: "preRollMs") } }
    @Published var tailMs: Int { didSet { d.set(tailMs, forKey: "tailMs") } }
    @Published var chunking: Bool { didSet { d.set(chunking, forKey: "chunking") } }
    @Published var language: String { didSet { d.set(language, forKey: "language") } }
    @Published var verbatim: Bool { didSet { d.set(verbatim, forKey: "verbatim") } }
    @Published var removeFillers: Bool { didSet { d.set(removeFillers, forKey: "removeFillers") } }
    @Published var fewerCommas: Bool { didSet { d.set(fewerCommas, forKey: "fewerCommas") } }
    @Published var numbersAsDigits: Bool { didSet { d.set(numbersAsDigits, forKey: "numbersAsDigits") } }
    @Published var smartSpacing: Bool { didSet { d.set(smartSpacing, forKey: "smartSpacing") } }
    @Published var spokenCommands: Bool { didSet { d.set(spokenCommands, forKey: "spokenCommands") } }
    @Published var insertMethod: InsertMethod { didSet { d.set(insertMethod.rawValue, forKey: "insertMethod") } }
    @Published var restoreClipboard: Bool { didSet { d.set(restoreClipboard, forKey: "restoreClipboard") } }
    @Published var sounds: Bool { didSet { d.set(sounds, forKey: "sounds") } }
    @Published var keepAllWarm: Bool { didSet { d.set(keepAllWarm, forKey: "keepAllWarm") } }
    @Published var saveAudio: Bool { didSet { d.set(saveAudio, forKey: "saveAudio") } }
    @Published var showPartial: Bool { didSet { d.set(showPartial, forKey: "showPartial") } }
    @Published var vocabulary: String { didSet { d.set(vocabulary, forKey: "vocabulary") } }
    @Published var snippets: [Snippet] {
        didSet { d.set(try? JSONEncoder().encode(snippets), forKey: "snippets") }
    }
    @Published var appStyles: [AppStyle] {
        didSet { d.set(try? JSONEncoder().encode(appStyles), forKey: "appStyles") }
    }
    @Published var defaultStyle: WritingStyle { didSet { d.set(defaultStyle.rawValue, forKey: "defaultStyle") } }
    @Published var promptEnabled: Bool { didSet { d.set(promptEnabled, forKey: "promptEnabled") } }
    @Published var aiProvider: AIProvider { didSet { d.set(aiProvider.rawValue, forKey: "aiProvider") } }
    @Published var geminiModel: String { didSet { d.set(geminiModel, forKey: "geminiModel") } }
    @Published var claudeModel: String { didSet { d.set(claudeModel, forKey: "claudeModel") } }
    @Published var promptInstructions: String { didSet { d.set(promptInstructions, forKey: "promptInstructions") } }
    @Published var promptRules: String { didSet { d.set(promptRules, forKey: "promptRules") } }
    @Published var typingWPM: Int { didSet { d.set(typingWPM, forKey: "typingWPM") } }
    @Published var openHomeAtLaunch: Bool { didSet { d.set(openHomeAtLaunch, forKey: "openHomeAtLaunch") } }
    @Published var replacements: [Replacement] {
        didSet { d.set(try? JSONEncoder().encode(replacements), forKey: "replacements") }
    }

    private init() {
        d.register(defaults: [
            "engineID": "cohere-nano", "doubleTapLock": true,
            "warmMic": true, "inputDeviceUID": "", "preRollMs": 300, "tailMs": 60, "chunking": true,
            "language": "en", "verbatim": false, "removeFillers": true, "fewerCommas": true, "numbersAsDigits": true, "smartSpacing": true,
            "spokenCommands": true, "insertMethod": InsertMethod.paste.rawValue, "restoreClipboard": true,
            "sounds": true, "keepAllWarm": false, "saveAudio": true, "showPartial": true,
            "vocabulary": "", "typingWPM": 40, "promptEnabled": true, "openHomeAtLaunch": true,
        ])
        engineID = d.string(forKey: "engineID")!
        if let data = d.data(forKey: "hotkeySpec"), let h = try? JSONDecoder().decode(HotkeySpec.self, from: data) { hotkey = h }
        else { hotkey = d.string(forKey: "hotkey").flatMap(HotkeySpec.legacy) ?? .rightOption }
        doubleTapLock = d.bool(forKey: "doubleTapLock")
        warmMic = d.bool(forKey: "warmMic")
        inputDeviceUID = d.string(forKey: "inputDeviceUID")!
        preRollMs = d.integer(forKey: "preRollMs")
        tailMs = d.integer(forKey: "tailMs")
        chunking = d.bool(forKey: "chunking")
        language = d.string(forKey: "language")!
        verbatim = d.bool(forKey: "verbatim")
        removeFillers = d.bool(forKey: "removeFillers")
        fewerCommas = d.bool(forKey: "fewerCommas")
        numbersAsDigits = d.bool(forKey: "numbersAsDigits")
        smartSpacing = d.bool(forKey: "smartSpacing")
        spokenCommands = d.bool(forKey: "spokenCommands")
        insertMethod = InsertMethod(rawValue: d.string(forKey: "insertMethod")!) ?? .paste
        restoreClipboard = d.bool(forKey: "restoreClipboard")
        sounds = d.bool(forKey: "sounds")
        keepAllWarm = d.bool(forKey: "keepAllWarm")
        saveAudio = d.bool(forKey: "saveAudio")
        showPartial = d.bool(forKey: "showPartial")
        vocabulary = d.string(forKey: "vocabulary")!
        typingWPM = d.integer(forKey: "typingWPM")
        promptEnabled = d.bool(forKey: "promptEnabled")
        aiProvider = d.string(forKey: "aiProvider").flatMap(AIProvider.init(rawValue:)) ?? .gemini
        geminiModel = d.string(forKey: "geminiModel") ?? "gemini-2.5-flash"
        claudeModel = d.string(forKey: "claudeModel") ?? "claude-opus-5-5"
        promptInstructions = d.string(forKey: "promptInstructions") ?? ""
        promptRules = d.string(forKey: "promptRules") ?? ""
        // "Prompt engineer" by default: plain cleanup until an AI key is added.
        // The Style page offers four defaults (Casual, Formal, Raw, Prompt engineer); the old default (Standard)
        // moves to the new one, which cleans up the same way until an AI key is added.
        // (Worked out in a local first: a stored property can't be read before init has set them all.)
        var style = d.string(forKey: "defaultStyle").flatMap(WritingStyle.init(rawValue:)) ?? .prompt
        if style == .standard { style = .prompt }
        defaultStyle = style
        openHomeAtLaunch = d.bool(forKey: "openHomeAtLaunch")
        snippets = (d.data(forKey: "snippets")).flatMap { try? JSONDecoder().decode([Snippet].self, from: $0) } ?? [
            Snippet(trigger: "my email signature", text: "Thanks,\nSam"),
            Snippet(trigger: "meeting link", text: "https://meet.example.com/your-room"),
        ]
        appStyles = (d.data(forKey: "appStyles")).flatMap { try? JSONDecoder().decode([AppStyle].self, from: $0) } ?? [
            AppStyle(bundleID: "com.tinyspeck.slackmacgap", appName: "Slack", style: .casual),
            AppStyle(bundleID: "com.apple.mail", appName: "Mail", style: .formal),
            AppStyle(bundleID: "com.apple.Terminal", appName: "Terminal", style: .raw),
        ]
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
