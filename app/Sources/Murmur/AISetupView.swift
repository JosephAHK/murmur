import AppKit
import SwiftUI

/// Key entry + test for the Prompt style's rewrite provider. Used in Settings › AI and in the welcome window.
struct AISetupView: View {
    @EnvironmentObject var prefs: Prefs
    @ObservedObject var ai = AIRewriter.shared
    var compact = false
    @State private var draft = ""
    @State private var status: Status = .idle

    enum Status: Equatable { case idle, testing, ok(String), failed(String) }

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            HStack(spacing: 4) {
                ForEach(AIProvider.allCases) { p in
                    Button { prefs.aiProvider = p; draft = ""; status = .idle } label: {
                        HStack(spacing: 6) {
                            Text(p.label).font(.system(size: 13 * Theme.scale, weight: prefs.aiProvider == p ? .semibold : .regular))
                            if ai.hasKey[p] == true { Image(systemName: "checkmark.circle.fill").font(.system(size: 11)).foregroundStyle(Theme.good) }
                        }
                        .foregroundStyle(prefs.aiProvider == p ? Theme.ink : Theme.sub)
                        .padding(.horizontal, 14).frame(height: 30)
                        .background(Capsule().fill(prefs.aiProvider == p ? Color.white : .clear).shadow(color: .black.opacity(prefs.aiProvider == p ? 0.08 : 0), radius: 2, y: 1))
                        .contentShape(Capsule())
                    }
                    .buttonStyle(.plain)
                }
            }
            .padding(4).background(Capsule().fill(Theme.well))

            let p = prefs.aiProvider
            if ai.hasKey[p] == true, draft.isEmpty {
                HStack(spacing: 10) {
                    Image(systemName: "key.fill").foregroundStyle(Theme.good)
                    Text("Key saved in your Keychain").font(.system(size: 13.5 * Theme.scale)).foregroundStyle(Theme.ink)
                    Spacer()
                    Button("Test") { test(existing: true) }.controlSize(.regular)
                    Button("Remove", role: .destructive) { ai.setKey(p, nil); status = .idle }.controlSize(.regular)
                }
                .padding(12).background(RoundedRectangle(cornerRadius: 10).fill(Theme.panel))
            } else {
                HStack(spacing: 10) {
                    SecureField("", text: $draft, prompt: Text("Paste your \(p == .gemini ? "Gemini" : "Claude") API key (\(p.keyHint))"))
                        .textFieldStyle(.plain).font(.system(size: 14 * Theme.scale, design: .monospaced))
                        .padding(.horizontal, 12).frame(height: 36)
                        .background(RoundedRectangle(cornerRadius: 9).fill(Theme.panel))
                        .onSubmit { test(existing: false) }
                    Button("Save & test") { test(existing: false) }.controlSize(.large).buttonStyle(.borderedProminent)
                        .disabled(draft.trimmingCharacters(in: .whitespaces).isEmpty || status == .testing)
                }
                Link(destination: p.keyURL) {
                    Label("Get a \(p == .gemini ? "Gemini" : "Claude") API key", systemImage: "arrow.up.right").font(.system(size: 12.5 * Theme.scale, weight: .medium))
                }
            }

            switch status {
            case .idle: EmptyView()
            case .testing: HStack(spacing: 8) { ProgressView().controlSize(.small); Text("Checking the key…").font(.system(size: 12.5 * Theme.scale)).foregroundStyle(Theme.sub) }
            case .ok(let m): Label(m, systemImage: "checkmark.circle.fill").font(.system(size: 12.5 * Theme.scale)).foregroundStyle(Theme.good)
            case .failed(let m): Label(m, systemImage: "exclamationmark.triangle.fill").font(.system(size: 12.5 * Theme.scale)).foregroundStyle(.orange)
            }

            if !compact {
                if p == .gemini {
                    row("Model") { Text(prefs.geminiModel).font(.system(size: 13 * Theme.scale, design: .monospaced)).foregroundStyle(Theme.sub) }
                } else {
                    row("Model") {
                        DropdownField(selection: $prefs.claudeModel, options: [("Claude Opus 5.5 (best)", "claude-opus-5-5"),
                                                                               ("Claude Sonnet 5.5", "claude-sonnet-5-5"),
                                                                               ("Claude Haiku 5.5 (fastest)", "claude-haiku-5-5")])
                    }
                }
            }
        }
    }

    private func row<C: View>(_ title: String, @ViewBuilder _ c: () -> C) -> some View {
        HStack { Text(title).font(.system(size: 13.5 * Theme.scale)).foregroundStyle(Theme.ink); Spacer(); c() }
    }

    private func test(existing: Bool) {
        let p = prefs.aiProvider
        let key = existing ? (ai.key(p) ?? "") : draft.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !key.isEmpty else { return }
        status = .testing
        Task {
            do {
                if p == .gemini {
                    let model = try await ai.detectGeminiModel(key: key)
                    await MainActor.run { prefs.geminiModel = model; ai.setKey(p, key); draft = ""; status = .ok("Works. Using \(model).") }
                } else {
                    try await ai.testClaude(key: key)
                    await MainActor.run { ai.setKey(p, key); draft = ""; status = .ok("Works. Using \(prefs.claudeModel).") }
                }
            } catch {
                await MainActor.run { status = .failed("That key didn't work: \(error.localizedDescription)") }
            }
        }
    }
}

/// Settings › AI: provider + key, what gets rewritten, and the instructions used.
struct AISettingsTab: View {
    @EnvironmentObject var prefs: Prefs
    @ObservedObject var ai = AIRewriter.shared

    @EnvironmentObject var history: HistoryStore

    /// Running apps plus apps you've dictated into, minus ones already rewritten.
    private var candidateApps: [(name: String, bundleID: String)] {
        var seen = Set(prefs.appStyles.filter { $0.style == .prompt }.map(\.bundleID))
        var out: [(String, String)] = []
        for e in history.entries { if let b = e.bundleID, let n = e.appName, !seen.contains(b) { seen.insert(b); out.append((n, b)) } }
        for a in NSWorkspace.shared.runningApplications where a.activationPolicy == .regular {
            if let b = a.bundleIdentifier, let n = a.localizedName, !seen.contains(b) { seen.insert(b); out.append((n, b)) }
        }
        return out.sorted { $0.0.localizedCaseInsensitiveCompare($1.0) == .orderedAscending }.map { (name: $0.0, bundleID: $0.1) }
    }

    var body: some View {
        SettingsCard(title: "Prompt rewriting") {
            VStack(alignment: .leading, spacing: 10) {
                Text("Apps set to the Prompt style send your words to the provider below and get back an engineered prompt. Everything else stays on this Mac. Off until you add a key.")
                    .font(.system(size: 12.5 * Theme.scale)).foregroundStyle(Theme.sub).fixedSize(horizontal: false, vertical: true)
                AISetupView()
            }
            .padding(20)
        }
        SettingsCard(title: "Where it's used") {
            let apps = prefs.appStyles.filter { $0.style == .prompt }
            SettingRow(title: "Prompt rewriting", detail: "Turn off to type plain text everywhere. For one dictation, start with “plain”, or press Esc while it's writing.") {
                Toggle("", isOn: $prefs.promptEnabled).labelsHidden().toggleStyle(.switch)
            }
            ForEach(Array(apps.enumerated()), id: \.element.id) { _, a in
                HStack(spacing: 12) {
                    AppIconView(bundleID: a.bundleID, name: a.appName, size: 24)
                    Text(a.appName).font(.system(size: 14.5 * Theme.scale)).foregroundStyle(Theme.ink)
                    Spacer()
                    Button { prefs.appStyles.removeAll { $0.id == a.id } } label: {
                        Image(systemName: "minus.circle").font(.system(size: 14 * Theme.scale))
                    }
                    .buttonStyle(.plain).foregroundStyle(Theme.faint).help("Stop rewriting in \(a.appName)")
                }
                .padding(.horizontal, 20).padding(.vertical, 11)
                Divider().padding(.leading, 20)
            }
            HStack {
                Menu {
                    ForEach(candidateApps, id: \.bundleID) { app in
                        Button(app.name) {
                            prefs.appStyles.removeAll { $0.bundleID == app.bundleID }
                            prefs.appStyles.append(AppStyle(bundleID: app.bundleID, appName: app.name, style: .prompt))
                        }
                    }
                } label: { Label("Add an app", systemImage: "plus").font(.system(size: 13.5 * Theme.scale, weight: .medium)) }
                    .menuStyle(.borderlessButton).fixedSize()
                Spacer()
                Text(apps.isEmpty ? "No apps yet" : "Short replies under six words are typed as-is")
                    .font(.system(size: 12 * Theme.scale)).foregroundStyle(Theme.faint)
            }
            .padding(.horizontal, 20).padding(.vertical, 12)
        }
        SettingsCard(title: "Always include") {
            VStack(alignment: .leading, spacing: 8) {
                Text("Standing instructions folded into every prompt, like how ambitious to be or how to verify.")
                    .font(.system(size: 12.5 * Theme.scale)).foregroundStyle(Theme.sub)
                TextEditor(text: $prefs.promptRules)
                    .font(.system(size: 13.5 * Theme.scale)).scrollContentBackground(.hidden).scrollIndicators(.never)
                    .padding(8).frame(height: 110)
                    .background(RoundedRectangle(cornerRadius: 10).fill(Theme.panel))
            }
            .padding(20)
        }
        SettingsCard(title: "Rewrite instructions") {
            VStack(alignment: .leading, spacing: 8) {
                HStack {
                    Text("How the rewrite is done. Leave it as is unless you want a different shape.")
                        .font(.system(size: 12.5 * Theme.scale)).foregroundStyle(Theme.sub)
                    Spacer()
                    if !prefs.promptInstructions.isEmpty { Button("Reset") { prefs.promptInstructions = "" }.buttonStyle(.link) }
                }
                TextEditor(text: Binding(get: { prefs.promptInstructions.isEmpty ? AIRewriter.defaultInstructions : prefs.promptInstructions },
                                         set: { prefs.promptInstructions = $0 == AIRewriter.defaultInstructions ? "" : $0 }))
                    .font(.system(size: 12.5 * Theme.scale, design: .monospaced)).scrollContentBackground(.hidden).scrollIndicators(.never)
                    .padding(8).frame(height: 220)
                    .background(RoundedRectangle(cornerRadius: 10).fill(Theme.panel))
            }
            .padding(20)
        }
    }
}
