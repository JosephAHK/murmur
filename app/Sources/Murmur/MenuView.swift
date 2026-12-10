import SwiftUI

struct StateDot: View {
    let state: EngineState
    var body: some View {
        Circle().fill(color).frame(width: 7, height: 7)
    }
    private var color: Color {
        switch state {
        case .ready: return .green
        case .starting, .installing: return .yellow
        case .offline: return .gray.opacity(0.5)
        case .notInstalled: return .clear
        case .failed: return .red
        }
    }
}

/// The menu-bar panel, built like the main window: one white panel holding tinted #f8f8f8 blocks,
/// near-black ink and the purple accent.
struct MenuView: View {
    @EnvironmentObject var c: Controller
    @EnvironmentObject var prefs: Prefs
    @EnvironmentObject var engines: EngineManager
    @EnvironmentObject var history: HistoryStore
    @State private var copied = false

    var body: some View {
        VStack(spacing: 10) {
            header
            if !c.axTrusted || !c.micAuthorized { setupBanner }
            statusSection
            modelsSection
            footer
        }
        .padding(14)
        .frame(width: 410)
        .background(Theme.panel)   // one white panel, like the main window; sections are tinted blocks inside it
        .environment(\.colorScheme, .light)
        .tint(Theme.accent)
    }

    // MARK: parts

    private var header: some View {
        HStack(spacing: 8) {
            IconView().frame(width: 1024, height: 1024).scaleEffect(22.0 / 1024).frame(width: 22, height: 22)
            Text("Murmur").font(.system(size: 15, weight: .bold, design: .rounded)).foregroundStyle(Theme.ink)
            Spacer()
            iconButton("house", help: "Open Murmur") { Windows.show(.home(.home)) }
            iconButton("gearshape", help: "Settings") { Windows.show(.home(.settings)) }
        }
        .padding(.horizontal, 4).padding(.top, 2)
    }

    private var setupBanner: some View {
        Button { Windows.show(.onboarding) } label: {
            HStack(spacing: 8) {
                Image(systemName: "exclamationmark.circle.fill").foregroundStyle(Theme.accent)
                Text("Finish setup to start dictating").font(.system(size: 12.5, weight: .medium)).foregroundStyle(Theme.ink)
                Spacer()
                Image(systemName: "chevron.right").font(.system(size: 10, weight: .semibold)).foregroundStyle(Theme.faint)
            }
            .padding(12)
            .background(RoundedRectangle(cornerRadius: 12, style: .continuous).fill(Theme.accentSoft))
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
    }

    private var statusSection: some View {
        let e = engineSpec(prefs.engineID)
        let st = engines.states[e.id] ?? .offline
        return panel {
            VStack(alignment: .leading, spacing: 12) {
                HStack(spacing: 8) {
                    StateDot(state: st)
                    Text(e.name).font(.system(size: 13, weight: .semibold)).foregroundStyle(Theme.ink).lineLimit(1)
                    Spacer()
                    Text(statusText(st, e)).font(.system(size: 11.5)).foregroundStyle(Theme.sub).lineLimit(1)
                }
                VStack(alignment: .leading, spacing: 4) {
                    HStack(spacing: 6) {
                        Text("Hold").font(.system(size: 12.5)).foregroundStyle(Theme.sub)
                        KeyCap(prefs.hotkey, size: 10.5)
                        Text("to talk").font(.system(size: 12.5)).foregroundStyle(Theme.sub)
                    }
                }
                if prefs.appStyles.contains(where: { $0.style == .prompt }) {
                    HStack {
                        Image(systemName: "sparkles").font(.system(size: 11, weight: .semibold)).foregroundStyle(Theme.accent)
                        Text("Prompt rewriting").font(.system(size: 12.5)).foregroundStyle(Theme.ink)
                        Spacer()
                        Toggle("", isOn: $prefs.promptEnabled).labelsHidden().toggleStyle(.switch).controlSize(.mini)
                    }
                }
                if let last = history.entries.first {
                    HStack(alignment: .top, spacing: 10) {
                        AppIconView(bundleID: last.bundleID, name: last.appName, size: 18).padding(.top, 1)
                        VStack(alignment: .leading, spacing: 3) {
                            Text(last.text).font(.system(size: 12.5)).foregroundStyle(Theme.ink).lineLimit(2)
                            Text("\(Int(last.latencyMs)) ms · \(last.date.formatted(date: .omitted, time: .shortened))")
                                .font(.system(size: 11)).foregroundStyle(Theme.faint)
                        }
                        Spacer(minLength: 0)
                        iconButton(copied ? "checkmark" : "doc.on.doc", help: "Copy") {
                            NSPasteboard.general.clearContents()
                            NSPasteboard.general.setString(last.text, forType: .string)
                            copied = true
                            DispatchQueue.main.asyncAfter(deadline: .now() + 1.2) { copied = false }
                        }
                    }
                    .padding(10)
                    .background(RoundedRectangle(cornerRadius: 10, style: .continuous).fill(Theme.panel))
                }
                if let err = c.lastError {
                    Text(err).font(.system(size: 11.5)).foregroundStyle(.red).lineLimit(2)
                }
            }
        }
    }

    private var modelsSection: some View {
        panel(title: "Model", padding: 6) {
            VStack(spacing: 2) {
                ForEach(allEngines) { e in modelRow(e) }
                Divider().padding(.horizontal, 8).padding(.vertical, 4)
                HStack {
                    Text("Keep every model loaded").font(.system(size: 12.5)).foregroundStyle(Theme.ink)
                    Spacer()
                    Toggle("", isOn: $prefs.keepAllWarm).labelsHidden().toggleStyle(.switch).controlSize(.mini)
                }
                .padding(.horizontal, 8).padding(.bottom, 4)
            }
        }
    }

    private func modelRow(_ e: EngineSpec) -> some View {
        let selected = prefs.engineID == e.id
        let st = engines.states[e.id] ?? .offline
        return Button {
            if engines.isInstalled(e.id) { prefs.engineID = e.id } else { engines.install(e.id) }
        } label: {
            HStack(spacing: 10) {
                Image(systemName: selected ? "checkmark.circle.fill" : "circle")
                    .font(.system(size: 15)).foregroundStyle(selected ? Theme.accent : Theme.line)
                VStack(alignment: .leading, spacing: 1) {
                    Text(e.name).font(.system(size: 12.5, weight: selected ? .semibold : .regular)).foregroundStyle(Theme.ink)
                    Text(e.detail).font(.system(size: 10.5)).foregroundStyle(Theme.faint).lineLimit(1)
                }
                Spacer(minLength: 6)
                switch st {
                case .notInstalled:
                    Text("Install").font(.system(size: 11, weight: .semibold)).foregroundStyle(Theme.accent)
                        .padding(.horizontal, 9).frame(height: 22).background(Capsule().fill(Theme.accentSoft))
                case .installing(let step):
                    ProgressView().controlSize(.mini)
                    Text(step).font(.system(size: 10.5)).foregroundStyle(Theme.sub).lineLimit(1).frame(maxWidth: 80)
                default:
                    if let s = history.stats(engine: e.id) {
                        Text("\(Int(s.p50)) ms").font(.system(size: 11).monospacedDigit()).foregroundStyle(Theme.sub)
                    }
                    StateDot(state: st)
                }
            }
            .padding(.horizontal, 8).padding(.vertical, 7)
            .background(RoundedRectangle(cornerRadius: 8).fill(selected ? Theme.panel : .clear))
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
    }

    private var footer: some View {
        VStack(spacing: 10) {
            HStack(spacing: 14) {
                Button { Windows.show(.home(.home)) } label: {
                    Text("Open Murmur").font(.system(size: 12.5, weight: .semibold)).foregroundStyle(.white)
                        .frame(maxWidth: .infinity).frame(height: 30)
                        .background(Capsule().fill(Theme.accent))
                }
                .buttonStyle(.plain)
                Button { NSApp.terminate(nil) } label: {
                    Text("Quit").font(.system(size: 12.5, weight: .medium)).foregroundStyle(Theme.sub).padding(.horizontal, 6)
                }
                .buttonStyle(.plain)
            }
        }
    }

    // MARK: helpers

    private func statusText(_ st: EngineState, _ e: EngineSpec) -> String {
        switch st {
        case .ready:
            if let ms = c.lastLatencyMs { return "Ready · \(ms) ms" }
            return history.stats(engine: e.id).map { "usually \(Int($0.p50)) ms" } ?? "Ready"
        default: return st.label
        }
    }

    /// A white panel outlined like the main window's: Throughline's 22% hairline.
    private func panel<Content: View>(title: String? = nil, padding: CGFloat = 14, @ViewBuilder _ content: () -> Content) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            if let title {
                Text(title).font(.system(size: 11.5, weight: .semibold)).foregroundStyle(Theme.sub).padding(.leading, 6).padding(.top, 4)
            }
            content()
        }
        .padding(padding)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(RoundedRectangle(cornerRadius: 12, style: .continuous).fill(Theme.card))
    }

    private func iconButton(_ name: String, help: String, _ action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Image(systemName: name).font(.system(size: 12, weight: .semibold)).foregroundStyle(Theme.sub)
                .frame(width: 26, height: 26).background(Circle().fill(Theme.card))
        }
        .buttonStyle(.plain).help(help)
    }
}
