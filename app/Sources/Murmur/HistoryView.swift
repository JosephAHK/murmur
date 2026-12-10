import SwiftUI

struct HistoryView: View {
    static var demoCompare: [String: (String, Double)]?
    @EnvironmentObject var c: Controller
    @EnvironmentObject var history: HistoryStore
    @State private var selection: UUID?
    @State private var search = ""

    private var filtered: [HistoryEntry] {
        search.isEmpty ? history.entries : history.entries.filter { $0.text.localizedCaseInsensitiveContains(search) }
    }

    var body: some View {
        NavigationSplitView {
            VStack(spacing: 0) {
                StatsStrip().padding(10)
                Divider()
                List(filtered, selection: $selection) { e in
                    VStack(alignment: .leading, spacing: 3) {
                        Text(e.text).lineLimit(2).font(.callout)
                        HStack(spacing: 6) {
                            Text(e.date, style: .time)
                            Text("·")
                            Text(engineSpec(e.engineID).name)
                            Text("·")
                            Text("\(Int(e.latencyMs)) ms").monospacedDigit()
                            if let a = e.appName { Text("· \(a)") }
                        }
                        .font(.caption2).foregroundStyle(.secondary)
                    }
                    .padding(.vertical, 2)
                    .tag(e.id)
                }
                .searchable(text: $search, placement: .sidebar)
            }
            .navigationSplitViewColumnWidth(min: 320, ideal: 380)
        } detail: {
            if let id = selection, let e = history.entries.first(where: { $0.id == id }) {
                EntryDetail(entry: e).id(e.id)
            } else {
                Text("Pick a dictation to replay it or compare engines on it.")
                    .foregroundStyle(.secondary)
            }
        }
        .onAppear { selection = selection ?? history.entries.first?.id }
    }
}

struct StatsStrip: View {
    @EnvironmentObject var history: HistoryStore
    var body: some View {
        VStack(alignment: .leading, spacing: 4) {
            Text("Release → text, your last 200 per model").font(.caption2.weight(.semibold)).foregroundStyle(.secondary)
            ForEach(allEngines) { e in
                HStack {
                    Text(e.name).font(.caption)
                    Spacer()
                    if let s = history.stats(engine: e.id) {
                        Text("p50 \(Int(s.p50)) · p95 \(Int(s.p95)) ms · n=\(s.count)").font(.caption.monospacedDigit())
                    } else {
                        Text("no runs yet").font(.caption).foregroundStyle(.tertiary)
                    }
                }
            }
        }
    }
}

struct CompareRow: Identifiable {
    let id: String
    var text: String?
    var ms: Double?
    var running = false
    var failed = false
}

struct EntryDetail: View {
    @EnvironmentObject var c: Controller
    @EnvironmentObject var history: HistoryStore
    let entry: HistoryEntry
    @State private var rows: [CompareRow] = allEngines.map { e in
        let d = HistoryView.demoCompare?[e.id]
        return CompareRow(id: e.id, text: d?.0, ms: d?.1)
    }
    @State private var comparing = false

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 14) {
                Text(entry.text).font(.title3).textSelection(.enabled)
                if entry.rawText != entry.text {
                    Text("Model output: \(entry.rawText)").font(.caption).foregroundStyle(.secondary).textSelection(.enabled)
                }
                Grid(alignment: .leading, horizontalSpacing: 16, verticalSpacing: 4) {
                    GridRow { Text("Model").foregroundStyle(.secondary); Text(engineSpec(entry.engineID).name) }
                    GridRow { Text("Release → text").foregroundStyle(.secondary); Text("\(Int(entry.latencyMs)) ms") }
                    GridRow { Text("Last chunk inference").foregroundStyle(.secondary); Text("\(Int(entry.engineMs)) ms") }
                    GridRow { Text("Audio").foregroundStyle(.secondary); Text(String(format: "%.1f s in %d chunk%@", entry.audioSeconds, entry.chunks, entry.chunks == 1 ? "" : "s")) }
                    if let a = entry.appName { GridRow { Text("App").foregroundStyle(.secondary); Text(a) } }
                    GridRow { Text("When").foregroundStyle(.secondary); Text(entry.date.formatted(date: .abbreviated, time: .standard)) }
                }
                .font(.callout)
                HStack {
                    Button { history.play(entry.id) } label: { Label("Play", systemImage: "play.fill") }
                        .disabled(!entry.hasAudio)
                    Button { copy(entry.text) } label: { Label("Copy", systemImage: "doc.on.doc") }
                    Button { compareAll() } label: { Label("Compare all models", systemImage: "square.split.2x2") }
                        .disabled(!entry.hasAudio || comparing)
                    Spacer()
                    Button(role: .destructive) { history.delete(entry.id) } label: { Label("Delete", systemImage: "trash") }
                }
                if !entry.hasAudio {
                    Text("Audio wasn't saved for this one (Settings › General).").font(.caption).foregroundStyle(.secondary)
                }
                Divider()
                Text("SAME AUDIO, EVERY MODEL").font(.caption2.weight(.semibold)).foregroundStyle(.secondary)
                Text("Whole clip in one pass. Models that aren't loaded start for the run (a few seconds) and stop after, one at a time.")
                    .font(.caption).foregroundStyle(.secondary)
                ForEach($rows) { $r in
                    VStack(alignment: .leading, spacing: 4) {
                        HStack {
                            Text(engineSpec(r.id).name).font(.callout.weight(.semibold))
                            Spacer()
                            if r.running { ProgressView().controlSize(.small) }
                            if let ms = r.ms { Text("\(Int(ms)) ms").font(.callout.monospacedDigit()) }
                            Button("Run") { run(r.id) }.disabled(!entry.hasAudio || r.running || comparing)
                        }
                        if let t = r.text {
                            Text(t).font(.callout).textSelection(.enabled)
                                .foregroundStyle(t == entry.text ? .secondary : .primary)
                            HStack {
                                if t == entry.text { Text("same as inserted").font(.caption2).foregroundStyle(.secondary) }
                                Spacer()
                                Button("Copy") { copy(t) }.buttonStyle(.borderless).font(.caption)
                            }
                        } else if r.failed {
                            Text("Failed. See its log in Settings › Engines.").font(.caption).foregroundStyle(.red)
                        }
                    }
                    .padding(10)
                    .background(RoundedRectangle(cornerRadius: 8).fill(Color.secondary.opacity(0.07)))
                }
            }
            .padding(20)
        }
    }

    private func copy(_ s: String) {
        NSPasteboard.general.clearContents()
        NSPasteboard.general.setString(s, forType: .string)
    }

    private func index(_ id: String) -> Int { rows.firstIndex { $0.id == id }! }

    private func runOne(_ id: String) async {
        await MainActor.run { rows[index(id)].running = true; rows[index(id)].failed = false }
        let r = await c.retranscribe(entry, engine: id)
        await MainActor.run {
            let i = index(id)
            rows[i].running = false
            if let r { rows[i].text = r.0; rows[i].ms = r.1 } else { rows[i].failed = true }
        }
    }

    private func run(_ id: String) { Task { await runOne(id) } }

    private func compareAll() {
        comparing = true
        Task {
            // Loaded models first, so results appear right away.
            let order = allEngines.map(\.id).sorted { (c.engines.state($0) == .ready ? 0 : 1) < (c.engines.state($1) == .ready ? 0 : 1) }
            for id in order { await runOne(id) }
            await MainActor.run { comparing = false }
        }
    }
}
