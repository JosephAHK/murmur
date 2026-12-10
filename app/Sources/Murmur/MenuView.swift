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

struct MenuView: View {
    @EnvironmentObject var c: Controller
    @EnvironmentObject var prefs: Prefs
    @EnvironmentObject var engines: EngineManager
    @EnvironmentObject var history: HistoryStore

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            header
            if !c.axTrusted || !c.micAuthorized {
                Button {
                    Windows.show(.onboarding)
                } label: {
                    Label("Finish setup: grant permissions", systemImage: "exclamationmark.triangle.fill")
                        .foregroundStyle(.orange)
                }
                .buttonStyle(.plain)
            }
            Divider()
            Text("MODEL").font(.caption2.weight(.semibold)).foregroundStyle(.secondary)
            ForEach(allEngines) { e in engineRow(e) }
            Divider()
            Toggle("Keep every model loaded (instant switching)", isOn: $prefs.keepAllWarm)
                .font(.callout)
            HStack {
                Text("Hotkey").font(.callout)
                Spacer()
                Text(prefs.hotkey.label).font(.callout.weight(.medium))
                Button("Change…") { Windows.show(.home(.settings)) }.buttonStyle(.borderless)
            }
            if !c.lastText.isEmpty {
                Divider()
                Text("LAST").font(.caption2.weight(.semibold)).foregroundStyle(.secondary)
                Text(c.lastText).font(.callout).lineLimit(3).textSelection(.enabled)
            }
            if let err = c.lastError {
                Text(err).font(.caption).foregroundStyle(.red).lineLimit(3)
            }
            Divider()
            Button {
                Windows.show(.home(.home))
            } label: {
                Label("Open Murmur", systemImage: "house").frame(maxWidth: .infinity)
            }
            .buttonStyle(.borderedProminent)
            HStack {
                Button("History & Compare") { Windows.show(.history) }
                Button("Settings…") { Windows.show(.settings) }
                Spacer()
                Button("Quit") { NSApp.terminate(nil) }
            }
            .buttonStyle(.borderless)
        }
        .padding(14)
        .frame(width: 360)
    }

    private var header: some View {
        HStack(alignment: .firstTextBaseline) {
            VStack(alignment: .leading, spacing: 2) {
                Text("Murmur").font(.headline)
                Text("Hold \(prefs.hotkey.label) to talk\(prefs.doubleTapLock ? " · double-tap to lock" : "")")
                    .font(.caption).foregroundStyle(.secondary)
            }
            Spacer()
            if let ms = c.lastLatencyMs {
                VStack(alignment: .trailing, spacing: 0) {
                    Text("\(ms) ms").font(.system(.title3, design: .rounded).weight(.semibold)).monospacedDigit()
                    Text("last release → text").font(.caption2).foregroundStyle(.secondary)
                }
            }
        }
    }

    private func engineRow(_ e: EngineSpec) -> some View {
        let selected = prefs.engineID == e.id
        let st = engines.states[e.id] ?? .offline
        return Button {
            prefs.engineID = e.id
        } label: {
            HStack(spacing: 8) {
                Image(systemName: selected ? "largecircle.fill.circle" : "circle")
                    .foregroundStyle(selected ? Color.accentColor : .secondary)
                VStack(alignment: .leading, spacing: 1) {
                    Text(e.name).font(.callout.weight(selected ? .semibold : .regular))
                    Text(e.detail).font(.caption2).foregroundStyle(.secondary)
                }
                Spacer()
                if let s = history.stats(engine: e.id) {
                    Text("p50 \(Int(s.p50)) ms").font(.caption2.monospacedDigit()).foregroundStyle(.secondary)
                }
                switch st {
                case .notInstalled:
                    Button("Install") { engines.install(e.id) }.controlSize(.small)
                case .installing(let step):
                    ProgressView().controlSize(.mini)
                    Text(step).font(.caption2).foregroundStyle(.secondary).lineLimit(1).frame(maxWidth: 90)
                default:
                    StateDot(state: st).help(st.label)
                }
            }
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
    }
}
