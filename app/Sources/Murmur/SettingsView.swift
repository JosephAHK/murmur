import SwiftUI

struct SettingsView: View {
    var body: some View {
        TabView {
            GeneralTab().tabItem { Label("General", systemImage: "gearshape") }
            AudioTab().tabItem { Label("Audio", systemImage: "mic") }
            TextTab().tabItem { Label("Text", systemImage: "textformat") }
            EnginesTab().tabItem { Label("Engines", systemImage: "cpu") }
        }
        .padding(16)
        .frame(minWidth: 640, minHeight: 520)
    }
}

struct GeneralTab: View {
    @EnvironmentObject var c: Controller
    @EnvironmentObject var prefs: Prefs

    var body: some View {
        Form {
            Section("Hotkey") {
                LabeledContent("Hold to talk") { HotkeyRecorder() }
                Toggle("Double-tap to lock (hands-free); press again to stop", isOn: $prefs.doubleTapLock)
                Text("Esc cancels. Pressing another key while holding cancels too, so shortcuts like ⌘⇧4 or ⌥E still work. If you pick Fn, set System Settings › Keyboard › “Press 🌐 key to” to “Do Nothing”. If another dictation app is running, give it a different key.")
                    .font(.caption).foregroundStyle(.secondary)
            }
            Section("Model") {
                Picker("Engine", selection: $prefs.engineID) {
                    ForEach(allEngines) { Text($0.name).tag($0.id) }
                }
                Picker("Language", selection: $prefs.language) {
                    ForEach(["en", "auto", "es", "fr", "de", "it", "pt", "nl", "pl", "el", "ja", "ko", "zh", "vi", "ar"], id: \.self) { Text($0).tag($0) }
                }
                Toggle("Verbatim (keep ums, repetitions)", isOn: $prefs.verbatim)
            }
            Section("Inserting text") {
                Picker("Method", selection: $prefs.insertMethod) {
                    ForEach(InsertMethod.allCases) { Text($0.label).tag($0) }
                }
                Toggle("Restore my clipboard after pasting", isOn: $prefs.restoreClipboard)
                Toggle("Sounds on start/stop", isOn: $prefs.sounds)
                Toggle("Show live text while I talk", isOn: $prefs.showPartial)
            }
            Section("System") {
                Toggle("Launch at login", isOn: Binding(get: { c.launchAtLogin }, set: { c.launchAtLogin = $0 }))
                Toggle("Save audio in history (needed for Compare)", isOn: $prefs.saveAudio)
                Toggle("Open Home when Murmur starts", isOn: $prefs.openHomeAtLaunch)
                Stepper("My typing speed: \(prefs.typingWPM) wpm (for “time saved”)", value: $prefs.typingWPM, in: 10...200, step: 5)
            }
        }
        .formStyle(.grouped)
    }
}

struct AudioTab: View {
    @EnvironmentObject var c: Controller
    @EnvironmentObject var prefs: Prefs
    @State private var devices: [InputDevice] = AudioDevices.inputs()

    var body: some View {
        Form {
            Section("Microphone") {
                Picker("Input", selection: $prefs.inputDeviceUID) {
                    Text("System default").tag("")
                    ForEach(devices) { d in Text(d.name + (d.isBluetooth ? "  (Bluetooth)" : "")).tag(d.uid) }
                }
                Text("Using: \(c.micDeviceName)").font(.caption).foregroundStyle(.secondary)
                Toggle("Keep the mic warm (zero wake-up delay)", isOn: $prefs.warmMic)
                Text("Warm: the mic stays open, so recording starts the instant you press and includes the \(prefs.preRollMs) ms before. macOS shows the orange mic dot the whole time. With AirPods as the input, a warm mic holds them in low-quality call mode; pick the built-in mic here instead.")
                    .font(.caption).foregroundStyle(.secondary)
                Button("Refresh devices") { devices = AudioDevices.inputs() }
            }
            Section("Timing") {
                Stepper("Pre-roll: \(prefs.preRollMs) ms (audio kept from before you pressed)", value: $prefs.preRollMs, in: 0...1000, step: 50)
                Stepper("Tail: \(prefs.tailMs) ms (audio kept after you release)", value: $prefs.tailMs, in: 0...400, step: 20)
                Toggle("Transcribe at pauses while I'm still talking", isOn: $prefs.chunking)
                Text("Pauses of ⅓ s after at least 4 s of speech are sent to the model right away, so on release only the last stretch is left. Long dictations come back as fast as short ones.")
                    .font(.caption).foregroundStyle(.secondary)
            }
        }
        .formStyle(.grouped)
    }
}

struct TextTab: View {
    @EnvironmentObject var prefs: Prefs

    var body: some View {
        Form {
            Section("Cleanup") {
                Toggle("Fit to cursor: spacing and capitalization from the text around it", isOn: $prefs.smartSpacing)
                Toggle("Remove um / uh", isOn: $prefs.removeFillers)
                Toggle("Numbers as digits (“twenty five percent” → “25%”)", isOn: $prefs.numbersAsDigits)
                Toggle("Spoken “new line” and “new paragraph”", isOn: $prefs.spokenCommands)
            }
            Section("Vocabulary hint (Whisper uses it as a prompt)") {
                TextField("Names and terms, comma-separated", text: $prefs.vocabulary, axis: .vertical)
                    .lineLimit(2...4)
            }
            Section("Replacements (whole words, any case)") {
                ForEach($prefs.replacements) { $r in
                    HStack {
                        TextField("", text: $r.from, prompt: Text("heard")).labelsHidden()
                        Image(systemName: "arrow.right").foregroundStyle(.secondary)
                        TextField("", text: $r.to, prompt: Text("write")).labelsHidden()
                        Button(role: .destructive) {
                            prefs.replacements.removeAll { $0.id == r.id }
                        } label: { Image(systemName: "minus.circle") }
                        .buttonStyle(.borderless)
                    }
                }
                Button("Add replacement") { prefs.replacements.append(Replacement(from: "", to: "")) }
            }
        }
        .formStyle(.grouped)
    }
}

struct EnginesTab: View {
    @EnvironmentObject var prefs: Prefs
    @EnvironmentObject var engines: EngineManager
    @EnvironmentObject var history: HistoryStore

    var body: some View {
        Form {
            Section {
                ForEach(allEngines) { e in
                    let st = engines.states[e.id] ?? .offline
                    HStack(alignment: .top) {
                        StateDot(state: st).padding(.top, 5)
                        VStack(alignment: .leading, spacing: 2) {
                            Text(e.name).font(.body.weight(.medium))
                            Text("\(e.detail) · ~\(String(format: "%.1f", e.memoryGB)) GB · port \(String(e.port))")
                                .font(.caption).foregroundStyle(.secondary)
                            if let s = history.stats(engine: e.id) {
                                Text("Your dictations: p50 \(Int(s.p50)) ms · p95 \(Int(s.p95)) ms · \(s.count) runs")
                                    .font(.caption).foregroundStyle(.secondary)
                            }
                            if case .failed(let m) = st { Text(m).font(.caption).foregroundStyle(.red) }
                        }
                        Spacer()
                        if st == .notInstalled || (st.isFailed && !engines.isInstalled(e.id)) {
                            Button("Install") { engines.install(e.id) }
                        } else if case .installing(let step) = st {
                            ProgressView().controlSize(.small)
                            Text(step).font(.caption).foregroundStyle(.secondary).lineLimit(1).frame(maxWidth: 180)
                        } else if st == .offline || st.isFailed {
                            Button("Start") { engines.start(e.id) }
                        } else {
                            Button("Stop") { engines.stop(e.id) }.disabled(prefs.engineID == e.id)
                        }
                        Button {
                            NSWorkspace.shared.open(engines.root.appendingPathComponent("logs/\(e.id).log"))
                        } label: { Image(systemName: "doc.text") }.help("Open log")
                        Button {
                            NSWorkspace.shared.activateFileViewerSelecting([engines.root.appendingPathComponent("engines/\(e.id)")])
                        } label: { Image(systemName: "folder") }.help("Show folder")
                    }
                }
            } footer: {
                Text("Each engine is its own folder in \((Paths.engines.path as NSString).abbreviatingWithTildeInPath) with its own Python environment, a run.sh and an install.sh step. Benchmark them all with bench/bench.py.")
                    .font(.caption).foregroundStyle(.secondary)
            }
        }
        .formStyle(.grouped)
    }
}

extension EngineState {
    var isFailed: Bool { if case .failed = self { return true } else { return false } }
}
