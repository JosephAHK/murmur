import Foundation
import Security

/// Optional cloud rewrite for the Prompt style: turns rambling dictation into an engineered prompt.
/// Off unless the user adds their own key. Keys live in the macOS Keychain, never in settings files.
enum AIProvider: String, CaseIterable, Identifiable, Codable {
    case gemini, claude
    var id: String { rawValue }
    var label: String { self == .gemini ? "Google Gemini" : "Anthropic Claude" }
    var keyHint: String { self == .gemini ? "AIza…" : "sk-ant-…" }
    var keyURL: URL {
        URL(string: self == .gemini ? "https://aistudio.google.com/apikey" : "https://platform.claude.com/settings/keys")!
    }
}

enum Keychain {
    private static let service = "io.github.josephahk.murmur.ai"

    static func get(_ account: String) -> String? {
        var out: CFTypeRef?
        let q: [String: Any] = [kSecClass as String: kSecClassGenericPassword, kSecAttrService as String: service,
                                kSecAttrAccount as String: account, kSecReturnData as String: true,
                                kSecMatchLimit as String: kSecMatchLimitOne]
        guard SecItemCopyMatching(q as CFDictionary, &out) == errSecSuccess, let d = out as? Data else { return nil }
        return String(data: d, encoding: .utf8)
    }

    static func set(_ account: String, _ value: String?) {
        let base: [String: Any] = [kSecClass as String: kSecClassGenericPassword, kSecAttrService as String: service,
                                   kSecAttrAccount as String: account]
        SecItemDelete(base as CFDictionary)
        guard let value, !value.isEmpty else { return }
        var add = base
        add[kSecValueData as String] = Data(value.utf8)
        add[kSecAttrAccessible as String] = kSecAttrAccessibleAfterFirstUnlock
        SecItemAdd(add as CFDictionary, nil)
    }
}

enum RewriteError: LocalizedError {
    case noKey, http(Int, String), empty, refused
    var errorDescription: String? {
        switch self {
        case .noKey: return "No API key"
        case .http(let code, let msg): return "\(code): \(msg)"
        case .empty: return "Empty reply"
        case .refused: return "The model declined"
        }
    }
}

final class AIRewriter: ObservableObject {
    static let shared = AIRewriter()

    @Published private(set) var hasKey: [AIProvider: Bool] = [:]

    private let session: URLSession = {
        let c = URLSessionConfiguration.ephemeral
        c.timeoutIntervalForRequest = 20
        return URLSession(configuration: c)
    }()

    init() { refreshKeys() }

    func key(_ p: AIProvider) -> String? { Keychain.get(p.rawValue) }
    func setKey(_ p: AIProvider, _ v: String?) {
        Keychain.set(p.rawValue, v?.trimmingCharacters(in: .whitespacesAndNewlines))
        refreshKeys()
    }
    private func refreshKeys() {
        var h: [AIProvider: Bool] = [:]
        for p in AIProvider.allCases { h[p] = !(key(p) ?? "").isEmpty }
        DispatchQueue.main.async { self.hasKey = h }
    }

    var isReady: Bool { hasKey[Prefs.shared.aiProvider] == true }

    static let defaultInstructions = """
    You are an expert prompt engineer. The user dictated a request to an AI coding agent by voice. Rewrite it into the prompt they meant to write.

    Rules:
    - Keep every requirement, constraint, name, file, number and detail they said. Never invent facts, features or context.
    - Remove filler, repetition and false starts. Keep their intent and their voice.
    - Structure it: a one-line goal, then the relevant context, then the requirements as short bullets, then constraints, then what "done" means and how to verify it.
    - Write directly to the agent, in the imperative.
    - If the dictation is a short reply, an answer, or a quick question rather than a task, return it cleaned up but not expanded.
    - Output only the prompt: no preamble, no quotes, no code fences around it.
    """

    /// Rewrites `text`. Throws on any failure; the caller falls back to the plain transcription.
    func rewrite(_ text: String) async throws -> String {
        let prefs = Prefs.shared
        let provider = prefs.aiProvider
        guard let key = key(provider), !key.isEmpty else { throw RewriteError.noKey }
        var system = prefs.promptInstructions.isEmpty ? Self.defaultInstructions : prefs.promptInstructions
        let rules = prefs.promptRules.trimmingCharacters(in: .whitespacesAndNewlines)
        if !rules.isEmpty { system += "\n\nAlways fold these standing instructions into the prompt:\n" + rules }
        switch provider {
        case .gemini: return try await gemini(text, system: system, key: key, model: prefs.geminiModel)
        case .claude: return try await claude(text, system: system, key: key, model: prefs.claudeModel)
        }
    }

    // MARK: Gemini (REST)

    private func gemini(_ text: String, system: String, key: String, model: String, thinkingOff: Bool = true) async throws -> String {
        var req = URLRequest(url: URL(string: "https://generativelanguage.googleapis.com/v1beta/models/\(model):generateContent")!)
        req.httpMethod = "POST"
        req.setValue(key, forHTTPHeaderField: "x-goog-api-key")
        req.setValue("application/json", forHTTPHeaderField: "Content-Type")
        var gen: [String: Any] = ["maxOutputTokens": 4096]
        if thinkingOff { gen["thinkingConfig"] = ["thinkingBudget": 0] }   // speed: no hidden reasoning pass
        let body: [String: Any] = [
            "systemInstruction": ["parts": [["text": system]]],
            "contents": [["role": "user", "parts": [["text": text]]]],
            "generationConfig": gen,
        ]
        req.httpBody = try JSONSerialization.data(withJSONObject: body)
        let (data, resp) = try await session.data(for: req)
        let code = (resp as? HTTPURLResponse)?.statusCode ?? 0
        let json = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any]
        if code == 400, thinkingOff {   // a model that can't turn thinking off: retry without the setting
            return try await gemini(text, system: system, key: key, model: model, thinkingOff: false)
        }
        guard code == 200 else {
            throw RewriteError.http(code, ((json?["error"] as? [String: Any])?["message"] as? String) ?? "request failed")
        }
        let parts = (((json?["candidates"] as? [[String: Any]])?.first?["content"] as? [String: Any])?["parts"] as? [[String: Any]]) ?? []
        let out = parts.compactMap { $0["text"] as? String }.joined().trimmingCharacters(in: .whitespacesAndNewlines)
        guard !out.isEmpty else { throw RewriteError.empty }
        return out
    }

    /// Lists the models this key can use and picks the newest general "flash" model (fast, cheap).
    func detectGeminiModel(key: String) async throws -> String {
        var req = URLRequest(url: URL(string: "https://generativelanguage.googleapis.com/v1beta/models?pageSize=200")!)
        req.setValue(key, forHTTPHeaderField: "x-goog-api-key")
        let (data, resp) = try await session.data(for: req)
        let code = (resp as? HTTPURLResponse)?.statusCode ?? 0
        let json = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any]
        guard code == 200 else {
            throw RewriteError.http(code, ((json?["error"] as? [String: Any])?["message"] as? String) ?? "key rejected")
        }
        let names = ((json?["models"] as? [[String: Any]]) ?? []).compactMap { m -> String? in
            guard let n = m["name"] as? String, let methods = m["supportedGenerationMethods"] as? [String],
                  methods.contains("generateContent") else { return nil }
            return n.replacingOccurrences(of: "models/", with: "")
        }
        let skip = ["lite", "image", "tts", "audio", "live", "embedding", "exp", "preview", "thinking", "8b", "vision"]
        let flash = names.filter { n in n.hasPrefix("gemini-") && n.contains("flash") && !skip.contains { n.contains($0) } }
        func version(_ n: String) -> Double { Double(n.split(separator: "-").dropFirst().first ?? "0") ?? 0 }
        if let best = flash.max(by: { (version($0), $1.count) < (version($1), $0.count) }) { return best }
        if let any = names.first(where: { $0.contains("flash") }) ?? names.first { return any }
        throw RewriteError.empty
    }

    // MARK: Claude (Messages API, raw HTTP: there is no official Swift SDK)

    private func claude(_ text: String, system: String, key: String, model: String) async throws -> String {
        var req = URLRequest(url: URL(string: "https://api.anthropic.com/v1/messages")!)
        req.httpMethod = "POST"
        req.setValue(key, forHTTPHeaderField: "x-api-key")
        req.setValue("2023-06-01", forHTTPHeaderField: "anthropic-version")
        req.setValue("application/json", forHTTPHeaderField: "content-type")
        let body: [String: Any] = [
            "model": model,
            "max_tokens": 4096,
            "system": system,
            "output_config": ["effort": "low"],   // a rewrite needs little reasoning; keeps it quick
            "messages": [["role": "user", "content": text]],
        ]
        req.httpBody = try JSONSerialization.data(withJSONObject: body)
        let (data, resp) = try await session.data(for: req)
        let code = (resp as? HTTPURLResponse)?.statusCode ?? 0
        let json = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any]
        guard code == 200 else {
            throw RewriteError.http(code, ((json?["error"] as? [String: Any])?["message"] as? String) ?? "request failed")
        }
        if json?["stop_reason"] as? String == "refusal" { throw RewriteError.refused }
        let out = ((json?["content"] as? [[String: Any]]) ?? []).filter { $0["type"] as? String == "text" }
            .compactMap { $0["text"] as? String }.joined().trimmingCharacters(in: .whitespacesAndNewlines)
        guard !out.isEmpty else { throw RewriteError.empty }
        return out
    }

    /// Checks a Claude key with a free metadata call.
    func testClaude(key: String) async throws {
        var req = URLRequest(url: URL(string: "https://api.anthropic.com/v1/models")!)
        req.setValue(key, forHTTPHeaderField: "x-api-key")
        req.setValue("2023-06-01", forHTTPHeaderField: "anthropic-version")
        let (data, resp) = try await session.data(for: req)
        let code = (resp as? HTTPURLResponse)?.statusCode ?? 0
        guard code == 200 else {
            let json = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any]
            throw RewriteError.http(code, ((json?["error"] as? [String: Any])?["message"] as? String) ?? "key rejected")
        }
    }
}
