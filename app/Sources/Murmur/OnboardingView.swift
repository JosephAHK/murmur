import SwiftUI

struct OnboardingView: View {
    @EnvironmentObject var c: Controller
    @EnvironmentObject var prefs: Prefs
    @EnvironmentObject var engines: EngineManager

    var body: some View {
        VStack(alignment: .leading, spacing: 18) {
            HStack(spacing: 12) {
                Image(systemName: "waveform").font(.system(size: 34, weight: .semibold)).foregroundStyle(Color.accentColor)
                VStack(alignment: .leading) {
                    Text("Murmur").font(.largeTitle.weight(.bold))
                    Text("Local, instant dictation. Nothing leaves this Mac.").foregroundStyle(.secondary)
                }
            }
            step(1, "Microphone", done: c.micAuthorized,
                 detail: "To hear you. The mic stays warm so recording starts the moment you press.") {
                Button("Allow") { c.requestMic() }
            }
            step(2, "Accessibility", done: c.axTrusted,
                 detail: "For the hotkey, reading the text around your cursor, and pasting. Turn Murmur on in the list that opens.") {
                HStack {
                    Button("Open") {
                        c.requestAccessibility()
                        NSWorkspace.shared.open(URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_Accessibility")!)
                    }
                }
            }
            step(3, "Model", done: engines.state(prefs.engineID) == .ready,
                 detail: modelDetail) {
                switch engines.state(prefs.engineID) {
                case .notInstalled, .failed:
                    Button("Install") { engines.install(prefs.engineID) }
                case .installing, .starting:
                    ProgressView().controlSize(.small)
                default:
                    EmptyView()
                }
            }
            DisclosureGroup {
                VStack(alignment: .leading, spacing: 8) {
                    Text("Optional. Apps you set to the Prompt style (like your terminal) get your words rewritten into an engineered prompt by Gemini or Claude. Everything else stays on this Mac.")
                        .font(.callout).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
                    AISetupView(compact: true)
                }
                .padding(.top, 8)
            } label: {
                HStack(spacing: 12) {
                    Image(systemName: "sparkles").font(.title2).foregroundStyle(Theme.accent)
                    VStack(alignment: .leading, spacing: 2) {
                        Text("Prompt rewriting (optional)").font(.headline)
                        Text("Add a Gemini or Claude API key").font(.callout).foregroundStyle(.secondary)
                    }
                }
            }
            Divider()
            Text("Hold **\(prefs.hotkey.label)** and talk; let go and the text appears where your cursor is. Double-tap to go hands-free. Esc cancels.")
                .fixedSize(horizontal: false, vertical: true)
        }
        .padding(28)
        .frame(width: 560)
        // No Done button: once all three are ticked, it moves on to Home by itself after a beat to see the ticks.
        // (Opened again from Settings with everything already set, it stays until you close it.)
        .onChange(of: allSet) { _, ok in
            guard ok else { return }
            DispatchQueue.main.asyncAfter(deadline: .now() + 1.2) {
                guard allSet else { return }
                Windows.closeOnboarding()
                Windows.show(.home(.home))
            }
        }
    }

    private var allSet: Bool { c.micAuthorized && c.axTrusted && engines.state(prefs.engineID) == .ready }

    private var modelDetail: String {
        let e = engineSpec(prefs.engineID)
        switch engines.state(prefs.engineID) {
        case .notInstalled: return "\(e.name) runs on this Mac. Installing downloads it once (about \(String(format: "%.1f", e.memoryGB)) GB) into its own folder. Others install from the menu bar."
        case .installing(let s): return s
        case .failed(let m): return m
        default: return "\(e.name) is \(engines.state(prefs.engineID).label.lowercased()). Switch any time from the menu bar."
        }
    }

    private func step<A: View>(_ n: Int, _ title: String, done: Bool, detail: String, @ViewBuilder action: () -> A) -> some View {
        HStack(alignment: .top, spacing: 12) {
            Image(systemName: done ? "checkmark.circle.fill" : "\(n).circle")
                .font(.title2).foregroundStyle(done ? .green : .secondary)
            VStack(alignment: .leading, spacing: 3) {
                Text(title).font(.headline)
                Text(detail).font(.callout).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            }
            Spacer()
            if !done { action() }
        }
    }
}
