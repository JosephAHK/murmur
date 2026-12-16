import AppKit
import Charts
import SwiftUI

// MARK: design system

extension View {
    /// An editable field: white with a hairline border, so it reads as something you can type in (a grey fill
    /// with no edge looks disabled).
    func inputField(_ radius: CGFloat = 9) -> some View {
        background(RoundedRectangle(cornerRadius: radius, style: .continuous).fill(Color.white))
            .overlay(RoundedRectangle(cornerRadius: radius, style: .continuous).strokeBorder(Theme.inputLine, lineWidth: 1))
    }
}

enum Theme {
    /// One knob for the whole window's type size.
    static let scale: CGFloat = 0.9
    // Throughline's "Claude" light theme: a pale page, one raised white panel, hairlines, near-black ink.
    static let page = Color(red: 0.980, green: 0.980, blue: 0.980)      // #fafafa: Throughline's sidebar colour; the panel sits on it
    static let panel = Color.white
    static let bg = Color.white                                         // page content inside the panel
    static let field = Color.white                                      // inputs and wells inside a tinted card
    static let well = Color(red: 0.961, green: 0.961, blue: 0.961)      // #f5f5f5 inputs sitting directly on the panel
    static let sidebar = page
    static let selected = Color(red: 0.925, green: 0.925, blue: 0.925)  // #ececec
    static let card = Color(red: 0.973, green: 0.973, blue: 0.973)      // #f8f8f8: rounded tinted blocks inside the panel
    static let line = Color(red: 0.898, green: 0.898, blue: 0.898)      // #e5e5e5
    static let shell = Color(red: 0.078, green: 0.078, blue: 0.078).opacity(0.16)
    static let ink = Color(red: 0.078, green: 0.078, blue: 0.078)       // #141414
    static let sub = Color(red: 0.392, green: 0.392, blue: 0.392)       // #646464
    static let faint = Color(red: 0.541, green: 0.541, blue: 0.541)     // #8a8a8a
    // Throughline's "Claude lavender" accent: the same light theme, with purple doing the highlighting.
    static let accent = Color(red: 0.427, green: 0.290, blue: 0.847)    // #6d4ad8
    static let accentSoft = Color(red: 0.427, green: 0.290, blue: 0.847).opacity(0.12)
    static let brand = Color(red: 0.31, green: 0.23, blue: 0.91)        // logo only
    static let good = Color(red: 0.184, green: 0.490, blue: 0.310)      // #2f7d4f
    static let inputLine = Color(red: 0.835, green: 0.835, blue: 0.835) // #d5d5d5: the hairline around editable fields

    static let title = Font.system(size: 30 * Theme.scale, weight: .semibold, design: .serif)
    static let h2 = Font.system(size: 17 * Theme.scale, weight: .semibold)
    static let body = Font.system(size: 15 * Theme.scale)
    static let bodyStrong = Font.system(size: 15 * Theme.scale, weight: .medium)
    static let meta = Font.system(size: 12.5 * Theme.scale)
    static let bigNumber = Font.system(size: 34 * Theme.scale, weight: .semibold, design: .rounded)
}

struct Card<Content: View>: View {
    var padding: CGFloat = 24
    var border: Color = .clear
    var borderWidth: CGFloat = 1
    var fill: Color = Theme.card
    @ViewBuilder let content: () -> Content
    var body: some View {
        content()
            .padding(padding)
            .frame(maxWidth: .infinity, alignment: .leading)
            .background(
                RoundedRectangle(cornerRadius: 12, style: .continuous).fill(fill)
            )
            .overlay(RoundedRectangle(cornerRadius: 12, style: .continuous).strokeBorder(border, lineWidth: borderWidth))
    }
}

/// Real app icon by bundle id, or by name in /Applications.
enum AppIcons {
    private static var cache: [String: NSImage] = [:]
    static func icon(bundleID: String?, name: String?) -> NSImage? {
        let key = bundleID ?? name ?? ""
        if let c = cache[key] { return c }
        var url: URL?
        if let b = bundleID { url = NSWorkspace.shared.urlForApplication(withBundleIdentifier: b) }
        if url == nil, let n = name {
            for dir in ["/Applications", "/System/Applications", "/System/Applications/Utilities"] {
                let u = URL(fileURLWithPath: "\(dir)/\(n).app")
                if FileManager.default.fileExists(atPath: u.path) { url = u; break }
            }
        }
        guard let url else { return nil }
        let img = NSWorkspace.shared.icon(forFile: url.path)
        cache[key] = img
        return img
    }
}

struct AppIconView: View {
    let bundleID: String?
    let name: String?
    var size: CGFloat = 20
    var body: some View {
        if let img = AppIcons.icon(bundleID: bundleID, name: name) {
            Image(nsImage: img).resizable().frame(width: size, height: size)
        } else {
            RoundedRectangle(cornerRadius: size * 0.25).fill(Theme.sidebar)
                .overlay(Text(String((name ?? "?").prefix(1))).font(.system(size: size * 0.5, weight: .semibold)).foregroundStyle(Theme.sub))
                .frame(width: size, height: size)
        }
    }
}

struct KeyCap: View {
    let keys: [String]
    var size: CGFloat = 12
    init(_ h: HotkeySpec, size: CGFloat = 12) { keys = h.displayKeys; self.size = size }
    init(keys: [String], size: CGFloat = 12) { self.keys = keys; self.size = size }
    var body: some View {
        HStack(spacing: 4) {
            ForEach(Array(keys.enumerated()), id: \.offset) { _, k in
                Text(k).font(.system(size: size, weight: .semibold, design: .rounded)).foregroundStyle(Theme.ink)
                    .padding(.horizontal, size * 0.55).frame(minWidth: size * 1.9, minHeight: size * 1.85)
                    .background(RoundedRectangle(cornerRadius: 6).fill(Color.white))
                    .overlay(RoundedRectangle(cornerRadius: 6).strokeBorder(Color.black.opacity(0.14)))
            }
        }
    }
}

/// Click, then press any shortcut: modifiers alone (⌘⇧), modifiers + key (⌥Space) or a special key (F13).
struct HotkeyRecorder: View {
    @EnvironmentObject var prefs: Prefs
    @State private var recording = false
    @State private var held: [String] = []
    @State private var note: String?
    @State private var monitor: Any?

    var body: some View {
        VStack(alignment: .trailing, spacing: 6) {
            HStack(spacing: 0) {
                Button(action: toggle) {
                    HStack {
                        Spacer(minLength: 0)
                        if recording {
                            if held.isEmpty {
                                Text("Press a shortcut").font(.system(size: 13 * Theme.scale, weight: .medium)).foregroundStyle(Theme.accent)
                            } else { KeyCap(keys: held, size: 11) }
                        } else {
                            KeyCap(prefs.hotkey, size: 11)
                        }
                        Spacer(minLength: 0)
                    }
                    .padding(.leading, 28).frame(maxWidth: .infinity, minHeight: 30)
                    .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                Menu {
                    ForEach(HotkeySpec.presets, id: \.0) { p in Button(p.0) { prefs.hotkey = p.1 } }
                } label: {
                    Image(systemName: "chevron.up.chevron.down").font(.system(size: 10, weight: .semibold)).foregroundStyle(Theme.sub)
                        .frame(width: 28, height: 30).contentShape(Rectangle())
                }
                .menuStyle(.button).buttonStyle(.plain).menuIndicator(.hidden).fixedSize().help("Presets")
            }
            .frame(width: settingsControlWidth)
            .background(RoundedRectangle(cornerRadius: 7).fill(recording ? Theme.accentSoft : Theme.field))
            .overlay(RoundedRectangle(cornerRadius: 7).strokeBorder(recording ? Theme.accent.opacity(0.45) : .clear, lineWidth: 1))
            if let note { Text(note).font(.system(size: 11.5 * Theme.scale)).foregroundStyle(.orange) }
        }
        .onDisappear(perform: stop)
    }

    private func toggle() { recording ? stop() : start() }

    private func start() {
        note = nil; held = []; recording = true
        Controller.shared.hotkey.suspended = true
        var maxMods: UInt64 = 0, sideSeen: UInt64 = 0
        monitor = NSEvent.addLocalMonitorForEvents(matching: [.flagsChanged, .keyDown]) { ev in
            let raw = UInt64(ev.modifierFlags.rawValue)
            let mods = raw & HotkeySpec.relevant
            if ev.type == .keyDown {
                if ev.keyCode == 53, mods == 0 { stop(); return nil }   // Esc alone: cancel
                let spec = HotkeySpec(mods: mods, side: 0, keyCode: Int64(ev.keyCode))
                if spec.isUsable { prefs.hotkey = spec; stop() }
                else { note = "Add a modifier, or use a key like F5"; held = spec.displayKeys }
                return nil
            }
            // flagsChanged: grow while held; finish when everything is released
            if mods != 0 {
                maxMods |= mods
                sideSeen |= raw & 0x207F
                held = HotkeySpec(mods: maxMods, side: maxMods.nonzeroBitCount == 1 ? sideSeen : 0).displayKeys
            } else if maxMods != 0 {
                let single = maxMods.nonzeroBitCount == 1 && maxMods != HotkeySpec.fn
                prefs.hotkey = HotkeySpec(mods: maxMods, side: single ? sideSeen : 0)
                stop()
            }
            return nil
        }
    }

    private func stop() {
        if let m = monitor { NSEvent.removeMonitor(m) }
        monitor = nil; recording = false; held = []
        Controller.shared.hotkey.suspended = false
    }
}

/// Human wording for latency, no percentiles on screen.
func latencyPhrase(_ ms: Double?) -> String {
    guard let ms else { return "No dictations yet" }
    return "Usually \(Int(ms.rounded())) ms"
}

// MARK: navigation

enum HomePage: String, CaseIterable, Identifiable {
    case home, models, history, dictionary, snippets, style, settings
    var id: String { rawValue }
    var title: String {
        switch self {
        case .home: return "Home"
        case .history: return "History"
        case .dictionary: return "Dictionary"
        case .snippets: return "Snippets"
        case .style: return "Style"
        case .models: return "Models"
        case .settings: return "Settings"
        }
    }
    var icon: String {
        switch self {
        case .home: return "house"
        case .history: return "clock.arrow.circlepath"
        case .dictionary: return "character.book.closed"
        case .snippets: return "text.badge.plus"
        case .style: return "paintbrush.pointed"
        case .models: return "cpu"
        case .settings: return "gearshape"
        }
    }
}

final class HomeNav: ObservableObject {
    static let shared = HomeNav()
    @Published var page: HomePage = .home
}

struct HomeView: View {
    @ObservedObject var nav = HomeNav.shared

    var body: some View {
        HStack(spacing: 0) {
            Sidebar(nav: nav)
            Group {
                switch nav.page {
                case .home: HomeDashboard()
                case .history: HistoryPage()
                case .dictionary: DictionaryPage()
                case .snippets: SnippetsPage()
                case .style: StylePage()
                case .models: ModelsPage()
                case .settings: SettingsPage()
                }
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
            .background(Theme.panel)
            .clipShape(RoundedRectangle(cornerRadius: 16, style: .continuous))
            // Throughline's --line-shell: the text colour at 22%, so the panel is defined by its hairline
            .overlay(RoundedRectangle(cornerRadius: 16, style: .continuous).strokeBorder(Theme.ink.opacity(0.22), lineWidth: 1))
            .padding(.vertical, 10).padding(.trailing, 10)
        }
        .background(Theme.page)
        .frame(minWidth: 1080, minHeight: 700)
        .ignoresSafeArea()   // sidebar and page backgrounds run under the transparent title bar
        .scrollIndicators(.never)   // no legacy scroll bars cutting into the panel
        .environment(\.colorScheme, .light)
        .tint(Theme.accent)
    }
}

private struct Sidebar: View {
    @EnvironmentObject var prefs: Prefs
    @EnvironmentObject var engines: EngineManager
    @EnvironmentObject var c: Controller
    @ObservedObject var nav: HomeNav

    var body: some View {
        VStack(alignment: .leading, spacing: 4) {
            HStack(spacing: 10) {
                IconView().frame(width: 1024, height: 1024).scaleEffect(26.0 / 1024).frame(width: 26, height: 26)
                Text("Murmur").font(.system(size: 19 * Theme.scale, weight: .bold, design: .rounded)).foregroundStyle(Theme.ink)
            }
            .padding(.horizontal, 12).padding(.top, 46).padding(.bottom, 20)

            ForEach(HomePage.allCases) { p in
                let on = nav.page == p
                Button { nav.page = p } label: {
                    HStack(spacing: 12) {
                        Image(systemName: p.icon).font(.system(size: 15 * Theme.scale, weight: .medium)).frame(width: 20)
                        Text(p.title).font(.system(size: 14.5 * Theme.scale, weight: on ? .semibold : .regular))
                        Spacer()
                    }
                    .foregroundStyle(on ? Theme.ink : Theme.sub)
                    .padding(.horizontal, 12).frame(height: 34)
                    .background(RoundedRectangle(cornerRadius: 8, style: .continuous).fill(on ? Color.white : .clear)
                        .shadow(color: .black.opacity(on ? 0.05 : 0), radius: 2, y: 1))
                    .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
            }
            Spacer()
            status
        }
        .padding(.horizontal, 14).padding(.bottom, 18)
        .frame(width: 220)
    }

    private var status: some View {
        let e = engineSpec(prefs.engineID)
        let st = engines.states[e.id] ?? .offline
        return VStack(alignment: .leading, spacing: 10) {
            if !c.axTrusted || !c.micAuthorized {
                Button { Windows.show(.onboarding) } label: {
                    Label("Finish setup", systemImage: "exclamationmark.circle.fill").font(.system(size: 13 * Theme.scale, weight: .semibold))
                }
                .buttonStyle(.plain).foregroundStyle(.orange)
            }
            Button { nav.page = .models } label: {
                HStack(spacing: 7) {
                    StateDot(state: st)
                    Text(e.name).font(.system(size: 13 * Theme.scale, weight: .medium)).foregroundStyle(Theme.ink)
                        .lineLimit(1).minimumScaleFactor(0.8)
                    Spacer(minLength: 0)
                }
                .contentShape(Rectangle())
            }
            .buttonStyle(.plain).help("Models")
            Button { nav.page = .settings } label: {
                HStack(spacing: 6) {
                    Text("Hold").font(.system(size: 13 * Theme.scale)).foregroundStyle(Theme.sub)
                    KeyCap(prefs.hotkey, size: 11)
                    Text("to talk").font(.system(size: 13 * Theme.scale)).foregroundStyle(Theme.sub)
                    Spacer(minLength: 0)
                }
                .contentShape(Rectangle())
            }
            .buttonStyle(.plain).help("Change shortcut")
        }
        .padding(.horizontal, 12)
    }
}

// MARK: page scaffolding

struct PageHeader: View {
    let title: String
    let subtitle: String?
    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            Text(title).font(Theme.title).foregroundStyle(Theme.ink)
            if let subtitle { Text(subtitle).font(Theme.body).foregroundStyle(Theme.sub) }
        }
    }
}

struct PageScroll<Content: View>: View {
    let title: String
    var subtitle: String? = nil
    @ViewBuilder let content: () -> Content
    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 20) {
                PageHeader(title: title, subtitle: subtitle).padding(.bottom, 8)
                content()
            }
            .padding(.horizontal, 48).padding(.top, 46).padding(.bottom, 40)
            .frame(maxWidth: .infinity, alignment: .leading)
            .frame(maxWidth: .infinity, alignment: .leading)
        }
    }
}

struct SectionHeader: View {
    let title: String
    var detail: String? = nil
    var body: some View {
        VStack(alignment: .leading, spacing: 4) {
            Text(title).font(Theme.h2).foregroundStyle(Theme.ink)
            if let detail { Text(detail).font(.system(size: 13.5 * Theme.scale)).foregroundStyle(Theme.sub).fixedSize(horizontal: false, vertical: true) }
        }
    }
}

// MARK: Home

struct HomeDashboard: View {
    @EnvironmentObject var prefs: Prefs
    @EnvironmentObject var history: HistoryStore
    @State private var practice = ""

    private var greeting: String {
        let h = Calendar.current.component(.hour, from: Date())
        return h < 5 ? "Working late" : h < 12 ? "Good morning" : h < 18 ? "Good afternoon" : "Good evening"
    }

    var body: some View {
        let u = history.usage()
        ScrollView {
            VStack(alignment: .leading, spacing: 28) {
                VStack(alignment: .leading, spacing: 12) {
                    Text(greeting).font(.system(size: 34 * Theme.scale, weight: .semibold, design: .serif)).foregroundStyle(Theme.ink)
                    HStack(spacing: 8) {
                        Text("Hold").foregroundStyle(Theme.sub)
                        KeyCap(prefs.hotkey, size: 13)
                        Text("in any app and talk. Let go, and it's typed.").foregroundStyle(Theme.sub)
                    }
                    .font(.system(size: 16 * Theme.scale))
                }

                if history.entries.count < 5 { GettingStarted(practice: $practice) }
                if !history.entries.isEmpty {
                    HStack(spacing: 16) {
                        stat(u.words.formatted(), "words dictated",
                             u.wordsThisWeek > 0 ? "\(u.wordsThisWeek.formatted()) this week" : nil)
                        stat(u.wpm > 0 ? "\(Int(u.wpm))" : "—", "words per minute",
                             u.wpm > 0 ? String(format: "%.1f× faster than typing", u.wpm / Double(max(1, prefs.typingWPM))) : nil)
                        stat(timeSaved(u.minutesSaved(typingWPM: prefs.typingWPM)), "saved vs typing",
                             u.streakDays > 1 ? "\(u.streakDays)-day streak" : nil)
                    }
                    ActivityCard(days: history.wordsPerDay(days: 30))
                    RecentCard()
                }
            }
            .padding(.horizontal, 48).padding(.top, 46).padding(.bottom, 40)
            .frame(maxWidth: .infinity, alignment: .leading)
            .frame(maxWidth: .infinity, alignment: .leading)
        }
    }

    private func timeSaved(_ min: Double) -> String {
        if min <= 0 { return "—" }
        if min < 1 { return "<1 min" }
        if min < 60 { return "\(Int(min.rounded())) min" }
        return String(format: "%.1f h", min / 60)
    }

    private func stat(_ value: String, _ label: String, _ foot: String?) -> some View {
        Card {
            VStack(alignment: .leading, spacing: 4) {
                Text(value).font(Theme.bigNumber).foregroundStyle(Theme.ink).monospacedDigit().lineLimit(1).minimumScaleFactor(0.6)
                Text(label).font(.system(size: 14 * Theme.scale)).foregroundStyle(Theme.sub)
                Text(foot ?? " ").font(.system(size: 12.5 * Theme.scale, weight: .medium)).foregroundStyle(foot == nil ? .clear : Theme.accent).padding(.top, 6)
            }
        }
    }

    private var unusedFirstRun: some View {
        Card(padding: 32) {
            VStack(alignment: .leading, spacing: 18) {
                SectionHeader(title: "Try your first dictation",
                              detail: "Click in the box, hold the keys, and say a sentence. Let go and watch it appear.")
                ZStack(alignment: .topLeading) {
                    TextEditor(text: $practice)
                        .font(.system(size: 16 * Theme.scale)).scrollContentBackground(.hidden).padding(10)
                        .frame(height: 140)
                        .inputField(12)
                        .overlay(RoundedRectangle(cornerRadius: 12).strokeBorder(Theme.line))
                    if practice.isEmpty {
                        Text("Click here, then hold the keys and talk").font(.system(size: 16 * Theme.scale)).foregroundStyle(Theme.faint)
                            .padding(.horizontal, 15).padding(.vertical, 12).allowsHitTesting(false)
                    }
                }
            }
        }
    }
}

/// The start page: practice, a getting-started checklist that tracks real state, and things to try.
private struct GettingStarted: View {
    @EnvironmentObject var c: Controller
    @EnvironmentObject var prefs: Prefs
    @EnvironmentObject var engines: EngineManager
    @EnvironmentObject var history: HistoryStore
    @Binding var practice: String

    var body: some View {
        let modelReady = engines.state(prefs.engineID) == .ready
        VStack(spacing: 16) {
        HStack(alignment: .top, spacing: 16) {
            Card(padding: 26) {
                VStack(alignment: .leading, spacing: 16) {
                    HStack {
                        SectionHeader(title: "Practice", detail: "Click in the box, hold the keys and say a sentence.")
                        Spacer()
                        if !practice.isEmpty {
                            Label("It works", systemImage: "checkmark.circle.fill").font(.system(size: 13 * Theme.scale, weight: .semibold)).foregroundStyle(Theme.good)
                        }
                    }
                    ZStack(alignment: .topLeading) {
                        TextField("", text: $practice, axis: .vertical)
                            .textFieldStyle(.plain).font(.system(size: 16 * Theme.scale)).lineLimit(6...10)
                            .padding(14)
                            .frame(maxWidth: .infinity, minHeight: 150, alignment: .topLeading)
                            .inputField(12)
                        if practice.isEmpty {
                            HStack(spacing: 6) {
                                Text("Click here, hold").foregroundStyle(Theme.faint)
                                KeyCap(prefs.hotkey, size: 11)
                                Text("and talk").foregroundStyle(Theme.faint)
                            }
                            .font(.system(size: 16 * Theme.scale)).padding(14).allowsHitTesting(false)
                        }
                    }
                    if !practice.isEmpty {
                        Button("Clear") { practice = "" }.buttonStyle(.plain).font(.system(size: 13 * Theme.scale, weight: .medium)).foregroundStyle(Theme.accent)
                    }
                }
                .frame(maxHeight: .infinity, alignment: .top)
            }
            Card(padding: 0) {
                VStack(alignment: .leading, spacing: 0) {
                    SectionHeader(title: "Get set up").padding(.horizontal, 22).padding(.top, 22).padding(.bottom, 8)
                    step("Allow microphone and accessibility", done: c.micAuthorized && c.axTrusted) { Windows.show(.onboarding) }
                    step(modelReady ? "\(engineSpec(prefs.engineID).name) is ready" : "Install a model", done: modelReady) { HomeNav.shared.page = .models }
                    step("Dictate your first sentence", done: !history.entries.isEmpty || !practice.isEmpty) {}
                    step("Add names you use", done: !prefs.vocabulary.isEmpty) { HomeNav.shared.page = .dictionary }
                    step("Pick a style for your apps", done: prefs.defaultStyle != .prompt || prefs.appStyles.count > 3) { HomeNav.shared.page = .style }
                    step("Choose your shortcut", done: prefs.hotkey != .rightOption, last: true) { HomeNav.shared.page = .settings }
                }
                .padding(.bottom, 10)
                .frame(maxHeight: .infinity, alignment: .top)
            }
            .frame(width: 320)
        }
        .fixedSize(horizontal: false, vertical: true)
        Card(padding: 26) {
            VStack(alignment: .leading, spacing: 16) {
                SectionHeader(title: "Things to try")
                HStack(alignment: .top, spacing: 14) {
                    tip("Hands-free", "Tap the keys once, then press and hold again to keep talking. Press once more to finish.")
                    tip("New paragraph", "Say “new paragraph” or “new line” while you talk.")
                    tip("Snippets", prefs.snippets.first.map { "Say “\($0.trigger)” on its own to paste it." } ?? "Save text you type often on the Snippets page.")
                    tip("Cancel", "Press Esc while recording and nothing is typed.")
                }
            }
        }
        }
    }

    private func step(_ title: String, done: Bool, last: Bool = false, _ action: @escaping () -> Void) -> some View {
        Button(action: action) {
            VStack(spacing: 0) {
                HStack(spacing: 12) {
                    Image(systemName: done ? "checkmark.circle.fill" : "circle")
                        .font(.system(size: 17 * Theme.scale)).foregroundStyle(done ? Theme.good : Theme.line)
                    Text(title).font(.system(size: 14 * Theme.scale)).foregroundStyle(done ? Theme.sub : Theme.ink)
                        .strikethrough(false)
                    Spacer()
                    if !done { Image(systemName: "chevron.right").font(.system(size: 11 * Theme.scale, weight: .semibold)).foregroundStyle(Theme.faint) }
                }
                .padding(.horizontal, 22).padding(.vertical, 12)
                if !last { Divider().padding(.leading, 52) }
            }
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
    }

    private func tip(_ title: String, _ text: String) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            Text(title).font(.system(size: 14 * Theme.scale, weight: .semibold)).foregroundStyle(Theme.ink)
            Text(text).font(.system(size: 13 * Theme.scale)).foregroundStyle(Theme.sub).fixedSize(horizontal: false, vertical: true)
        }
        .padding(16).frame(maxWidth: .infinity, minHeight: 110, alignment: .topLeading)
        .background(RoundedRectangle(cornerRadius: 10).fill(Theme.field))
    }
}

private struct ActivityCard: View {
    let days: [DayCount]
    @State private var hover: Date?

    var body: some View {
        let total = days.reduce(0) { $0 + $1.words }
        Card {
            VStack(alignment: .leading, spacing: 18) {
                HStack(alignment: .firstTextBaseline) {
                    SectionHeader(title: "Last 30 days")
                    Spacer()
                    Group {
                        if let h = hover, let d = days.first(where: { $0.day == h }) {
                            Text("\(d.words.formatted()) words on \(d.day.formatted(.dateTime.month(.abbreviated).day()))")
                        } else {
                            Text("\(total.formatted()) words")
                        }
                    }
                    .font(.system(size: 14 * Theme.scale, weight: .medium)).foregroundStyle(Theme.sub).monospacedDigit()
                }
                Chart(days) { d in
                    BarMark(x: .value("Day", d.day, unit: .day), y: .value("Words", d.words), width: .ratio(0.58))
                        .clipShape(UnevenRoundedRectangle(topLeadingRadius: 4, topTrailingRadius: 4))
                        .foregroundStyle(hover == nil || hover == d.day ? Theme.accent : Theme.accent.opacity(0.3))
                }
                .chartXAxis {
                    AxisMarks(values: .stride(by: .day, count: 7)) { _ in
                        AxisValueLabel(format: .dateTime.month(.abbreviated).day()).font(.system(size: 11.5 * Theme.scale)).foregroundStyle(Theme.faint)
                    }
                }
                .chartYAxis {
                    AxisMarks(position: .leading, values: .automatic(desiredCount: 3)) { _ in
                        AxisGridLine().foregroundStyle(Theme.line)
                        AxisValueLabel().font(.system(size: 11.5 * Theme.scale)).foregroundStyle(Theme.faint)
                    }
                }
                .chartOverlay { proxy in
                    GeometryReader { g in
                        Rectangle().fill(.clear).contentShape(Rectangle())
                            .onContinuousHover { phase in
                                switch phase {
                                case .active(let p):
                                    guard let plot = proxy.plotFrame else { return }
                                    if let date: Date = proxy.value(atX: p.x - g[plot].origin.x) {
                                        hover = Calendar.current.startOfDay(for: date.addingTimeInterval(43200))
                                    }
                                case .ended: hover = nil
                                }
                            }
                    }
                }
                .frame(height: 170)
            }
        }
    }
}

private struct RecentCard: View {
    @EnvironmentObject var history: HistoryStore

    var body: some View {
        Card(padding: 0) {
            VStack(alignment: .leading, spacing: 0) {
                HStack {
                    SectionHeader(title: "Recent")
                    Spacer()
                    Button { HomeNav.shared.page = .history } label: {
                        HStack(spacing: 4) { Text("View all"); Image(systemName: "chevron.right").font(.system(size: 11 * Theme.scale, weight: .semibold)) }
                            .font(.system(size: 13.5 * Theme.scale, weight: .medium))
                    }
                    .buttonStyle(.plain).foregroundStyle(Theme.accent)
                }
                .padding(.horizontal, 24).padding(.top, 22).padding(.bottom, 8)
                ForEach(Array(history.entries.prefix(6).enumerated()), id: \.element.id) { i, e in
                    if i > 0 { Divider().padding(.leading, 24) }
                    EntryRow(entry: e)
                }
                Spacer(minLength: 10)
            }
        }
    }
}

private struct EntryRow: View {
    @EnvironmentObject var history: HistoryStore
    let entry: HistoryEntry
    @State private var hovering = false
    @State private var copied = false

    var body: some View {
        HStack(alignment: .top, spacing: 14) {
            AppIconView(bundleID: entry.bundleID, name: entry.appName, size: 26).padding(.top, 1)
            VStack(alignment: .leading, spacing: 5) {
                Text(entry.text).font(Theme.body).foregroundStyle(Theme.ink).lineLimit(2).lineSpacing(2)
                Text([entry.appName, entry.date.formatted(date: .omitted, time: .shortened)].compactMap { $0 }.joined(separator: " · "))
                    .font(Theme.meta).foregroundStyle(Theme.faint)
            }
            Spacer(minLength: 12)
            Button {
                NSPasteboard.general.clearContents()
                NSPasteboard.general.setString(entry.text, forType: .string)
                copied = true
            } label: {
                Image(systemName: copied ? "checkmark" : "doc.on.doc").font(.system(size: 13 * Theme.scale))
                    .frame(width: 30, height: 30)
                    .background(Circle().fill(Theme.field))
            }
            .buttonStyle(.plain).foregroundStyle(Theme.sub).help("Copy")
            .opacity(hovering || copied ? 1 : 0)
            DeleteX { history.delete(entry.id) }.opacity(hovering ? 1 : 0)
        }
        .padding(.horizontal, 24).padding(.vertical, 14)
        .contentShape(Rectangle())
        .onHover { hovering = $0; if !$0 { copied = false } }
    }
}

// MARK: History

struct HistoryPage: View {
    @EnvironmentObject var history: HistoryStore
    @State private var selection: UUID?
    @State private var search = ""
    @State private var confirmClear = false
    @AppStorage("historyListWidth") private var listWidth: Double = 420

    private var filtered: [HistoryEntry] {
        search.isEmpty ? history.entries : history.entries.filter { $0.text.localizedCaseInsensitiveContains(search) || ($0.appName ?? "").localizedCaseInsensitiveContains(search) }
    }

    private var groups: [(String, [HistoryEntry])] {
        let cal = Calendar.current
        var out: [(String, [HistoryEntry])] = []
        for e in filtered.prefix(500) {
            let label = cal.isDateInToday(e.date) ? "Today" : cal.isDateInYesterday(e.date) ? "Yesterday"
                : e.date.formatted(.dateTime.weekday(.wide).month(.wide).day())
            if out.last?.0 == label { out[out.count - 1].1.append(e) } else { out.append((label, [e])) }
        }
        return out
    }

    /// The detail pane always keeps this much room; the list gives way first.
    private let minDetail: Double = 460

    var body: some View {
        GeometryReader { geo in
        let maxList = max(300, min(640, geo.size.width - minDetail - 1))
        let shown = min(listWidth, maxList)
        HStack(spacing: 0) {
            VStack(alignment: .leading, spacing: 0) {
                VStack(alignment: .leading, spacing: 16) {
                    HStack(alignment: .firstTextBaseline) {
                        PageHeader(title: "History", subtitle: nil)
                        Spacer()
                        if !history.entries.isEmpty {
                            Button("Clear all") { confirmClear = true }
                                .buttonStyle(.plain).font(.system(size: 13 * Theme.scale, weight: .medium)).foregroundStyle(Theme.sub)
                        }
                    }
                    HStack(spacing: 8) {
                        Image(systemName: "magnifyingglass").foregroundStyle(Theme.faint)
                        TextField("Search what you said", text: $search).textFieldStyle(.plain).font(.system(size: 14.5 * Theme.scale))
                    }
                    .padding(.horizontal, 12).frame(height: 34)
                    .inputField(10)
                }
                .padding(.horizontal, 48).padding(.top, 46).padding(.bottom, 12)
                ScrollView {
                    LazyVStack(alignment: .leading, spacing: 2, pinnedViews: []) {
                        if filtered.isEmpty {
                            Text(search.isEmpty ? "Your dictations will appear here." : "Nothing matches “\(search)”.")
                                .font(Theme.body).foregroundStyle(Theme.faint).padding(.vertical, 30).padding(.horizontal, 12)
                        }
                        ForEach(groups, id: \.0) { g in
                            Text(g.0).font(.system(size: 12 * Theme.scale, weight: .semibold)).foregroundStyle(Theme.faint)
                                .padding(.horizontal, 12).padding(.top, 18).padding(.bottom, 6)
                            ForEach(g.1) { e in listRow(e) }
                        }
                    }
                    .padding(.leading, 36).padding(.trailing, 20).padding(.bottom, 24)
                }
            }
            .frame(width: shown)
            .background(Theme.panel)

            SplitHandle(width: $listWidth, range: 300...maxList)

            Group {
                if let id = selection, let e = history.entries.first(where: { $0.id == id }) {
                    HistoryDetail(entry: e).id(e.id)
                } else {
                    VStack(spacing: 10) {
                        Image(systemName: "text.quote").font(.system(size: 30 * Theme.scale)).foregroundStyle(Theme.faint)
                        Text("Select a dictation").font(Theme.body).foregroundStyle(Theme.faint)
                    }
                    .frame(maxWidth: .infinity, maxHeight: .infinity)
                }
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
            .background(Theme.panel)

        }
        }
        .onAppear { selection = selection ?? history.entries.first?.id }
        .confirmationDialog("Delete all \(history.entries.count) dictations and their recordings?", isPresented: $confirmClear) {
            Button("Delete everything", role: .destructive) { history.clear(); selection = nil }
            Button("Cancel", role: .cancel) {}
        } message: { Text("This can't be undone.") }
    }

    private func listRow(_ e: HistoryEntry) -> some View {
        HistoryListRow(entry: e, selected: selection == e.id, select: { selection = e.id }) {
            if selection == e.id {
                let list = filtered
                if let i = list.firstIndex(where: { $0.id == e.id }) {
                    selection = i + 1 < list.count ? list[i + 1].id : (i > 0 ? list[i - 1].id : nil)
                }
            }
            history.delete(e.id)
        }
    }
}

/// The hairline between two panes; drag it to resize the left one. Wider invisible grab area, resize cursor.
struct SplitHandle: View {
    @Binding var width: Double
    let range: ClosedRange<Double>
    @State private var start: Double?
    @State private var hover = false
    var body: some View {
        let active = hover || start != nil
        Rectangle()
            .fill(active ? Theme.accent.opacity(0.6) : Color.black.opacity(0.12))
            .frame(width: 1)
            .frame(maxHeight: .infinity)
            .overlay {
                // odd width over a 1 pt line so it sits exactly centred; only while hovering or dragging
                Capsule().fill(Theme.accent).frame(width: 5, height: 40).opacity(active ? 1 : 0)
                    .animation(.easeOut(duration: 0.12), value: active)
            }
            .overlay {
                // wider invisible grab area centred on the line
                Color.clear.frame(width: 12).contentShape(Rectangle())
                    .onHover { h in
                        hover = h
                        if h { NSCursor.resizeLeftRight.push() } else { NSCursor.pop() }
                    }
                    .gesture(
                        DragGesture(minimumDistance: 1, coordinateSpace: .global)
                            .onChanged { g in
                                if start == nil { start = width }
                                width = min(range.upperBound, max(range.lowerBound, (start ?? width) + g.translation.width))
                            }
                            .onEnded { _ in start = nil }
                    )
            }
            .zIndex(1)
    }
}

/// Small round ✕ that deletes straight away (no confirmation).
struct DeleteX: View {
    let action: () -> Void
    @State private var hover = false
    var body: some View {
        Button(action: action) {
            Image(systemName: "xmark").font(.system(size: 10 * Theme.scale, weight: .bold))
                .foregroundStyle(hover ? Color.white : Theme.sub)
                .frame(width: 22, height: 22)
                .background(Circle().fill(hover ? Color.red.opacity(0.85) : Theme.field))
        }
        .buttonStyle(.plain).help("Delete").onHover { hover = $0 }
    }
}

private struct HistoryListRow: View {
    let entry: HistoryEntry
    let selected: Bool
    let select: () -> Void
    let delete: () -> Void
    @State private var hovering = false
    var body: some View {
        let e = entry, on = selected
        return Button(action: select) {
            HStack(alignment: .top, spacing: 12) {
                AppIconView(bundleID: e.bundleID, name: e.appName, size: 22).padding(.top, 1)
                VStack(alignment: .leading, spacing: 4) {
                    Text(e.text).font(.system(size: 14.5 * Theme.scale)).foregroundStyle(Theme.ink).lineLimit(2).multilineTextAlignment(.leading)
                    Text(e.date.formatted(date: .omitted, time: .shortened)).font(Theme.meta).foregroundStyle(Theme.faint)
                }
                Spacer(minLength: 0)
                DeleteX(action: delete).opacity(hovering ? 1 : 0).padding(.top, 1)
            }
            .padding(.horizontal, 12).padding(.vertical, 11)
            .background(RoundedRectangle(cornerRadius: 10, style: .continuous).fill(on ? Theme.card : (hovering ? Theme.card.opacity(0.6) : .clear)))
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .onHover { hovering = $0 }
    }
}

struct CompareResult { var text: String?; var ms: Double?; var running = false; var failed = false }

struct HistoryDetail: View {
    @EnvironmentObject var c: Controller
    @EnvironmentObject var history: HistoryStore
    let entry: HistoryEntry
    @State private var results: [String: CompareResult] = HistoryView.demoCompare.map { d in
        Dictionary(uniqueKeysWithValues: d.map { ($0.key, CompareResult(text: $0.value.0, ms: $0.value.1)) })
    } ?? [:]
    @State private var copied = false

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 28) {
                VStack(alignment: .leading, spacing: 14) {
                    HStack(spacing: 8) {
                        AppIconView(bundleID: entry.bundleID, name: entry.appName, size: 20)
                        Text([entry.appName, entry.date.formatted(.dateTime.weekday(.wide).month(.wide).day().hour().minute())]
                            .compactMap { $0 }.joined(separator: " · "))
                            .font(.system(size: 13.5 * Theme.scale)).foregroundStyle(Theme.sub)
                    }
                    Text(entry.text).font(.system(size: 22 * Theme.scale, weight: .regular, design: .serif)).foregroundStyle(Theme.ink)
                        .lineSpacing(5).textSelection(.enabled).fixedSize(horizontal: false, vertical: true)
                    HStack(spacing: 8) {
                        chip(engineSpec(entry.engineID).name)
                        chip("Typed in \(Int(entry.latencyMs)) ms")
                        chip(String(format: "%.1f s of audio", entry.audioSeconds))
                    }
                }
                HStack(spacing: 10) {
                    actionButton(copied ? "Copied" : "Copy", copied ? "checkmark" : "doc.on.doc") {
                        NSPasteboard.general.clearContents()
                        NSPasteboard.general.setString(entry.text, forType: .string)
                        copied = true
                    }
                    if history.playingID == entry.id {
                        actionButton("Stop", "stop.fill") { history.stopPlayback() }
                    } else {
                        actionButton("Play", "play.fill") { history.play(entry.id) }.disabled(!entry.hasAudio)
                    }
                    Spacer()
                    actionButton("Delete", "trash", role: .destructive) { history.delete(entry.id) }
                }

                // The model's own words, before cleanup, replacements and style: shown when they differ.
                if entry.rawText.trimmingCharacters(in: .whitespacesAndNewlines) != entry.text.trimmingCharacters(in: .whitespacesAndNewlines) {
                    VStack(alignment: .leading, spacing: 4) {
                        Text("What the model heard").font(.system(size: 12.5 * Theme.scale, weight: .semibold)).foregroundStyle(Theme.sub)
                        Text(entry.rawText).font(.system(size: 13.5 * Theme.scale)).foregroundStyle(Theme.sub)
                            .textSelection(.enabled).fixedSize(horizontal: false, vertical: true)
                    }
                }

                if entry.hasAudio {
                    VStack(alignment: .leading, spacing: 14) {
                        HStack(alignment: .bottom) {
                            SectionHeader(title: "Benchmark other models", detail: "Each model warms up on this recording first, then is timed, one model at a time.")
                            Spacer()
                            Button("Run all") { runAll() }.controlSize(.large).disabled(results.values.contains { $0.running })
                        }
                        VStack(spacing: 0) {
                            ForEach(Array(allEngines.enumerated()), id: \.element.id) { i, e in
                                if i > 0 { Divider() }
                                compareRow(e)
                            }
                        }
                        .background(RoundedRectangle(cornerRadius: 14).fill(Theme.card))
                    }
                }
            }
            .padding(.horizontal, 48).padding(.top, 46).padding(.bottom, 40)
            .frame(maxWidth: .infinity, alignment: .leading)
        }
    }

    private func chip(_ s: String) -> some View {
        Text(s).font(.system(size: 12.5 * Theme.scale, weight: .medium)).foregroundStyle(Theme.sub)
            .padding(.horizontal, 10).frame(height: 26)
            .background(Capsule().fill(Theme.well))
    }

    private func actionButton(_ title: String, _ icon: String, role: ButtonRole? = nil, _ action: @escaping () -> Void) -> some View {
        Button(role: role, action: action) {
            Label(title, systemImage: icon).font(.system(size: 13.5 * Theme.scale, weight: .medium)).padding(.horizontal, 4)
        }
        .controlSize(.large)
    }

    private func compareRow(_ e: EngineSpec) -> some View {
        let r = results[e.id] ?? CompareResult()
        return HStack(alignment: .center, spacing: 16) {
            VStack(alignment: .leading, spacing: 6) {
                Text(e.name).font(.system(size: 14 * Theme.scale, weight: .semibold)).foregroundStyle(Theme.ink)
                if let t = r.text {
                    Text(t).font(.system(size: 14.5 * Theme.scale)).foregroundStyle(t == entry.text ? Theme.sub : Theme.ink).textSelection(.enabled)
                } else if r.failed {
                    Text("Couldn't run this model. Check it on the Models page.").font(.system(size: 13 * Theme.scale)).foregroundStyle(.red)
                }
            }
            .frame(maxWidth: .infinity, alignment: .leading)
            if r.running { ProgressView().controlSize(.small).padding(.top, 2) }
            else if r.text == nil { Button("Run") { Task { await run(e.id) } } }
            else if let ms = r.ms {
                // Who won: 1 is the fastest, with its time underneath.
                VStack(alignment: .trailing, spacing: 4) {
                    let place = rank(of: e.id)
                    Text("\(place)").font(.system(size: 12 * Theme.scale, weight: .bold).monospacedDigit())
                        .foregroundStyle(place == 1 ? Color.white : Theme.sub)
                        .frame(width: 24, height: 24)
                        .background(Circle().fill(place == 1 ? Theme.accent : Theme.well))
                    Text("\(Int(ms)) ms").font(.system(size: 12.5 * Theme.scale).monospacedDigit()).foregroundStyle(Theme.faint)
                }
                .frame(minWidth: 56, alignment: .trailing)
            }
        }
        .padding(.horizontal, 18).padding(.vertical, 14)
    }

    /// 1 = fastest among the models that have finished.
    private func rank(of id: String) -> Int {
        let times = results.compactMap { e in e.value.ms.map { (e.key, $0) } }.sorted { $0.1 < $1.1 }
        return (times.firstIndex { $0.0 == id } ?? 0) + 1
    }

    private func run(_ id: String) async {
        await MainActor.run { results[id] = CompareResult(running: true) }
        let r = await c.benchmark(entry, engine: id)
        await MainActor.run { results[id] = r.map { CompareResult(text: $0.0, ms: $0.1) } ?? CompareResult(failed: true) }
    }

    private func runAll() {
        Task {
            let order = allEngines.map(\.id).sorted { (c.engines.state($0) == .ready ? 0 : 1) < (c.engines.state($1) == .ready ? 0 : 1) }
            for id in order where results[id]?.text == nil { await run(id) }
        }
    }
}

// MARK: Dictionary

struct DictionaryPage: View {
    @EnvironmentObject var prefs: Prefs
    @EnvironmentObject var history: HistoryStore
    @State private var newWord = ""

    private var words: [String] {
        prefs.vocabulary.split(separator: ",").map { $0.trimmingCharacters(in: .whitespaces) }.filter { !$0.isEmpty }
    }
    private func setWords(_ w: [String]) { prefs.vocabulary = w.joined(separator: ", ") }

    var body: some View {
        PageScroll(title: "Dictionary", subtitle: "Names and terms Murmur should always get right.") {
            Card {
                VStack(alignment: .leading, spacing: 18) {
                    SectionHeader(title: "Your words", detail: "Kept capitalized as written, and given to Whisper as a hint.")
                    FlowLayout(spacing: 8) {
                        ForEach(words, id: \.self) { w in
                            HStack(spacing: 7) {
                                Text(w).font(.system(size: 14 * Theme.scale, weight: .medium)).foregroundStyle(Theme.ink)
                                Button { setWords(words.filter { $0 != w }) } label: {
                                    Image(systemName: "xmark").font(.system(size: 9 * Theme.scale, weight: .bold))
                                }
                                .buttonStyle(.plain).foregroundStyle(Theme.faint)
                            }
                            .padding(.horizontal, 14).frame(height: 34)
                            .background(Capsule().fill(Theme.accentSoft))
                        }
                    }
                    HStack(spacing: 10) {
                        TextField("Add a word or name", text: $newWord)
                            .textFieldStyle(.plain).font(.system(size: 14.5 * Theme.scale))
                            .padding(.horizontal, 12).frame(width: 300, height: 36)
                            .inputField(9)
                            .overlay(RoundedRectangle(cornerRadius: 9).strokeBorder(Theme.line))
                            .onSubmit(add)
                        Button("Add", action: add).controlSize(.large).disabled(newWord.trimmingCharacters(in: .whitespaces).isEmpty)
                    }
                    let suggestions = history.vocabularySuggestions(excluding: Set(words.map { $0.lowercased() }), limit: 8)
                    if !suggestions.isEmpty {
                        VStack(alignment: .leading, spacing: 10) {
                            Text("Suggested from what you've said").font(.system(size: 13 * Theme.scale, weight: .medium)).foregroundStyle(Theme.sub)
                            FlowLayout(spacing: 8) {
                                ForEach(suggestions, id: \.self) { s in
                                    Button { setWords(words + [s]) } label: {
                                        HStack(spacing: 6) { Image(systemName: "plus").font(.system(size: 10 * Theme.scale, weight: .bold)); Text(s) }
                                            .font(.system(size: 14 * Theme.scale)).padding(.horizontal, 14).frame(height: 34)
                                            .overlay(Capsule().strokeBorder(Theme.line, lineWidth: 1.2))
                                    }
                                    .buttonStyle(.plain).foregroundStyle(Theme.sub)
                                }
                            }
                        }
                        .padding(.top, 4)
                    }
                }
            }
            Card {
                VStack(alignment: .leading, spacing: 18) {
                    SectionHeader(title: "Replacements", detail: "When a model hears the left side, Murmur writes the right side.")
                    VStack(spacing: 10) {
                        ForEach($prefs.replacements) { $r in
                            HStack(spacing: 12) {
                                field($r.from, "When I say")
                                Image(systemName: "arrow.right").foregroundStyle(Theme.faint)
                                field($r.to, "Write")
                                Button { prefs.replacements.removeAll { $0.id == r.id } } label: { Image(systemName: "trash").font(.system(size: 13 * Theme.scale)) }
                                    .buttonStyle(.plain).foregroundStyle(Theme.faint)
                            }
                        }
                    }
                    Button { prefs.replacements.append(Replacement(from: "", to: "")) } label: {
                        Label("Add replacement", systemImage: "plus").font(.system(size: 14 * Theme.scale, weight: .medium))
                    }
                    .buttonStyle(.plain).foregroundStyle(Theme.accent)
                }
            }
        }
    }

    private func field(_ b: Binding<String>, _ prompt: String) -> some View {
        TextField("", text: b, prompt: Text(prompt)).textFieldStyle(.plain).font(.system(size: 14.5 * Theme.scale))
            .padding(.horizontal, 12).frame(height: 36)
            .inputField(9)
            .overlay(RoundedRectangle(cornerRadius: 9).strokeBorder(Theme.line))
    }

    private func add() {
        let w = newWord.trimmingCharacters(in: .whitespaces)
        guard !w.isEmpty, !words.contains(w) else { return }
        setWords(words + [w])
        newWord = ""
    }
}

// MARK: Snippets

struct SnippetsPage: View {
    @EnvironmentObject var prefs: Prefs
    @EnvironmentObject var history: HistoryStore
    @State private var editing: Snippet?
    @State private var isNew = false
    @State private var undo: (snippet: Snippet, index: Int)?
    @State private var undoToken = UUID()

    private func remove(_ sn: Snippet) {
        guard let i = prefs.snippets.firstIndex(where: { $0.id == sn.id }) else { return }
        prefs.snippets.remove(at: i)
        undo = (sn, i)
        let token = UUID(); undoToken = token
        DispatchQueue.main.asyncAfter(deadline: .now() + 6) { if undoToken == token { withAnimation { undo = nil } } }
    }

    /// How often each trigger was actually said (from History).
    private var uses: [String: Int] {
        var out: [String: Int] = [:]
        let triggers = prefs.snippets.map { TextPipeline.normalize($0.trigger) }
        for e in history.entries {
            let n = TextPipeline.normalize(e.rawText)
            for t in triggers where !t.isEmpty && (n == t || n == "insert " + t || n == "snippet " + t) { out[t, default: 0] += 1 }
        }
        return out
    }

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 22) {
                HStack(alignment: .top) {
                    PageHeader(title: "Snippets", subtitle: "Say a phrase on its own and Murmur types the saved text instead.")
                    Spacer()
                    Button { isNew = true; editing = Snippet(trigger: "", text: "") } label: {
                        Label("New snippet", systemImage: "plus").font(.system(size: 13.5 * Theme.scale, weight: .semibold))
                            .padding(.horizontal, 14).frame(height: 34)
                            .background(Capsule().fill(Theme.accent)).foregroundStyle(.white)
                    }
                    .buttonStyle(.plain).padding(.top, 6)
                }
                if prefs.snippets.isEmpty {
                    emptyState
                } else {
                    let u = uses
                    VStack(spacing: 0) {
                        HStack(spacing: 16) {
                            Text("PHRASE").frame(width: 220, alignment: .leading)
                            Text("TYPES").frame(maxWidth: .infinity, alignment: .leading)
                            Text("USES").frame(width: 56, alignment: .trailing)
                            Color.clear.frame(width: 60)
                        }
                        .font(.system(size: 11 * Theme.scale, weight: .semibold)).foregroundStyle(Theme.faint)
                        .padding(.horizontal, 20).frame(height: 38)
                        Divider()
                        ForEach(Array(prefs.snippets.enumerated()), id: \.element.id) { i, sn in
                            if i > 0 { Divider().padding(.horizontal, 20) }
                            SnippetRow(snippet: sn, uses: u[TextPipeline.normalize(sn.trigger)] ?? 0,
                                       edit: { isNew = false; editing = sn },
                                       delete: { remove(sn) })
                        }
                    }
                    .background(RoundedRectangle(cornerRadius: 12, style: .continuous).fill(Theme.card))
                }
            }
            .padding(.horizontal, 48).padding(.top, 46).padding(.bottom, 40)
            .frame(maxWidth: .infinity, alignment: .leading)
        }
        .overlay(alignment: .bottom) {
            if let u = undo {
                HStack(spacing: 14) {
                    Text("Deleted “\(u.snippet.trigger)”").font(.system(size: 13.5 * Theme.scale)).foregroundStyle(.white)
                    Button("Undo") {
                        prefs.snippets.insert(u.snippet, at: min(u.index, prefs.snippets.count))
                        withAnimation { undo = nil }
                    }
                    .buttonStyle(.plain).font(.system(size: 13.5 * Theme.scale, weight: .semibold)).foregroundStyle(Color(red: 0.75, green: 0.68, blue: 1))
                }
                .padding(.horizontal, 18).frame(height: 40)
                .background(Capsule().fill(Color.black.opacity(0.86)))
                .padding(.bottom, 24)
                .transition(.move(edge: .bottom).combined(with: .opacity))
            }
        }
        .animation(.spring(response: 0.3, dampingFraction: 0.9), value: undo?.snippet.id)
        .sheet(item: $editing) { sn in
            SnippetEditor(snippet: sn, isNew: isNew,
                          taken: Set(prefs.snippets.filter { $0.id != sn.id }.map { TextPipeline.normalize($0.trigger) })) { result in
                switch result {
                case .save(let updated):
                    if let i = prefs.snippets.firstIndex(where: { $0.id == updated.id }) { prefs.snippets[i] = updated }
                    else { prefs.snippets.append(updated) }
                case .delete:
                    remove(sn)
                case .cancel: break
                }
                editing = nil
            }
        }
    }

    private var emptyState: some View {
        Card(padding: 32) {
            VStack(alignment: .leading, spacing: 16) {
                Image(systemName: "text.badge.plus").font(.system(size: 26 * Theme.scale)).foregroundStyle(Theme.accent)
                SectionHeader(title: "Save the things you type over and over",
                              detail: "A signature, your address, a meeting link, a prompt you reuse. Say its phrase and it's typed for you.")
                HStack(spacing: 10) {
                    ForEach(["my address", "meeting link", "sign off"], id: \.self) { ex in
                        Button { isNew = true; editing = Snippet(trigger: ex, text: "") } label: {
                            Text("“\(ex)”").font(.system(size: 13.5 * Theme.scale, weight: .medium)).padding(.horizontal, 12).frame(height: 32)
                                .background(Capsule().fill(Theme.field))
                        }
                        .buttonStyle(.plain).foregroundStyle(Theme.ink)
                    }
                }
            }
        }
    }
}

private struct SnippetRow: View {
    let snippet: Snippet
    let uses: Int
    let edit: () -> Void
    let delete: () -> Void
    @State private var hover = false

    var body: some View {
        HStack(spacing: 16) {
            Text(snippet.trigger.isEmpty ? "No phrase" : "“\(snippet.trigger)”")
                .font(.system(size: 14 * Theme.scale, weight: .semibold))
                .foregroundStyle(snippet.trigger.isEmpty ? Theme.faint : Theme.ink)
                .lineLimit(1).frame(width: 220, alignment: .leading)
            Text(snippet.text.replacingOccurrences(of: "\n", with: " ⏎ "))
                .font(.system(size: 13.5 * Theme.scale)).foregroundStyle(Theme.sub)
                .lineLimit(1).truncationMode(.tail).frame(maxWidth: .infinity, alignment: .leading)
            Text("\(uses)").font(.system(size: 13.5 * Theme.scale).monospacedDigit()).foregroundStyle(uses == 0 ? Theme.faint : Theme.ink)
                .frame(width: 56, alignment: .trailing)
            HStack(spacing: 6) {
                Button(action: edit) { Image(systemName: "pencil").font(.system(size: 12 * Theme.scale, weight: .semibold)).frame(width: 24, height: 24) }
                    .buttonStyle(.plain).foregroundStyle(Theme.sub).help("Edit")
                DeleteX(action: delete)
            }
            .frame(width: 60, alignment: .trailing)
            .opacity(hover ? 1 : 0)
        }
        .padding(.horizontal, 20).frame(height: 48)
        .background(hover ? Color.black.opacity(0.025) : .clear)
        .contentShape(Rectangle())
        .onTapGesture(perform: edit)
        .onHover { hover = $0 }
    }
}

private struct SnippetEditor: View {
    enum Result { case save(Snippet), delete, cancel }
    @State var snippet: Snippet
    let isNew: Bool
    let taken: Set<String>
    let done: (Result) -> Void

    private var clash: Bool { taken.contains(TextPipeline.normalize(snippet.trigger)) }
    private var valid: Bool { !TextPipeline.normalize(snippet.trigger).isEmpty && !snippet.text.isEmpty && !clash }

    var body: some View {
        VStack(alignment: .leading, spacing: 18) {
            Text(isNew ? "New snippet" : "Edit snippet").font(.system(size: 20 * Theme.scale, weight: .semibold, design: .serif)).foregroundStyle(Theme.ink)
            VStack(alignment: .leading, spacing: 8) {
                Text("When I say").font(.system(size: 12.5 * Theme.scale, weight: .semibold)).foregroundStyle(Theme.sub)
                TextField("", text: $snippet.trigger, prompt: Text("e.g. meeting link"))
                    .textFieldStyle(.plain).font(.system(size: 16 * Theme.scale, weight: .medium))
                    .padding(.horizontal, 12).frame(height: 40)
                    .inputField(9)
                Text(clash ? "Another snippet already uses this phrase." : "Say it on its own, or as “insert …”.")
                    .font(.system(size: 12 * Theme.scale)).foregroundStyle(clash ? .orange : Theme.faint)
            }
            VStack(alignment: .leading, spacing: 8) {
                HStack {
                    Text("Murmur types").font(.system(size: 12.5 * Theme.scale, weight: .semibold)).foregroundStyle(Theme.sub)
                    Spacer()
                    Text("\(snippet.text.count) characters").font(.system(size: 12 * Theme.scale)).foregroundStyle(Theme.faint)
                }
                TextEditor(text: $snippet.text)
                    .font(.system(size: 14.5 * Theme.scale)).scrollContentBackground(.hidden).scrollIndicators(.never)
                    .padding(10).frame(height: 220)
                    .inputField(10)
            }
            HStack {
                if !isNew {
                    Button("Delete", role: .destructive) { done(.delete) }.controlSize(.large)
                }
                Spacer()
                Button("Cancel") { done(.cancel) }.controlSize(.large).keyboardShortcut(.cancelAction)
                Button("Save") { done(.save(snippet)) }.controlSize(.large).buttonStyle(.borderedProminent)
                    .disabled(!valid).keyboardShortcut(.defaultAction)
            }
        }
        .padding(28)
        .frame(width: 560)
        .background(Color.white)
        .environment(\.colorScheme, .light)
        .tint(Theme.accent)
    }
}

// MARK: Style

struct StylePage: View {
    @EnvironmentObject var prefs: Prefs
    @EnvironmentObject var history: HistoryStore

    var body: some View {
        PageScroll(title: "Style", subtitle: "Write differently in each app: relaxed in chat, polished in email, untouched in code.") {
            SectionHeader(title: "Default style", detail: "Used in every app that isn't listed below. Click to choose.")
            LazyVGrid(columns: [GridItem(.flexible(), spacing: 16), GridItem(.flexible(), spacing: 16)], spacing: 16) {
                // The default is one of four: Casual, Formal, Raw, Prompt.
                ForEach([WritingStyle.casual, .formal, .raw, .prompt]) { st in
                    let on = prefs.defaultStyle == st
                    Card(padding: 20, fill: on ? Color(red: 0.937, green: 0.918, blue: 0.992) : Theme.card) {
                        VStack(alignment: .leading, spacing: 8) {
                            HStack {
                                Text(st.label).font(Theme.h2).foregroundStyle(Theme.ink)
                                Spacer()
                                Image(systemName: on ? "checkmark.circle.fill" : "circle")
                                    .font(.system(size: 18 * Theme.scale)).foregroundStyle(on ? Theme.accent : Theme.line)
                            }
                            Text(st.detail).font(.system(size: 13.5 * Theme.scale)).foregroundStyle(Theme.sub)
                            Text(st.example).font(.system(size: 15 * Theme.scale, design: .serif)).foregroundStyle(Theme.ink)
                                .padding(12).frame(maxWidth: .infinity, alignment: .leading)
                                .background(RoundedRectangle(cornerRadius: 10).fill(Theme.field))
                                .padding(.top, 4)
                            if st == .prompt {
                                Button {
                                    SettingsPage.initialTab = .ai
                                    HomeNav.shared.page = .settings
                                } label: {
                                    HStack(spacing: 4) {
                                        Text("Edit the prompt")
                                        Image(systemName: "chevron.right").font(.system(size: 10 * Theme.scale, weight: .semibold))
                                    }
                                    .font(.system(size: 13 * Theme.scale, weight: .semibold)).foregroundStyle(Theme.accent)
                                }
                                .buttonStyle(.plain).padding(.top, 4)
                            }
                        }
                    }
                    .contentShape(Rectangle())
                    .onTapGesture { prefs.defaultStyle = st }
                }
            }
            Card {
                VStack(alignment: .leading, spacing: 16) {
                    SectionHeader(title: "Per-app styles", detail: "These apps override the default.")
                    VStack(spacing: 0) {
                        ForEach(Array($prefs.appStyles.enumerated()), id: \.element.id) { i, $a in
                            if i > 0 { Divider() }
                            HStack(spacing: 14) {
                                AppIconView(bundleID: a.bundleID, name: a.appName, size: 30)
                                Text(a.appName).font(Theme.bodyStrong).foregroundStyle(Theme.ink)
                                Spacer()
                                DropdownField(selection: $a.style, options: WritingStyle.allCases.map { ($0.label, $0) }, width: 150)
                                Button { prefs.appStyles.removeAll { $0.id == a.id } } label: { Image(systemName: "minus.circle").font(.system(size: 15 * Theme.scale)) }
                                    .buttonStyle(.plain).foregroundStyle(Theme.faint)
                            }
                            .padding(.vertical, 12)
                        }
                    }
                    Menu {
                        ForEach(candidateApps, id: \.bundleID) { app in
                            Button(app.name) { prefs.appStyles.append(AppStyle(bundleID: app.bundleID, appName: app.name, style: .casual)) }
                        }
                    } label: { Label("Add an app", systemImage: "plus").font(.system(size: 14 * Theme.scale, weight: .medium)) }
                        .menuStyle(.borderlessButton).fixedSize()
                }
            }
        }
    }

    private var candidateApps: [(name: String, bundleID: String)] {
        var seen = Set(prefs.appStyles.map(\.bundleID))
        var out: [(String, String)] = []
        for e in history.entries { if let b = e.bundleID, let n = e.appName, !seen.contains(b) { seen.insert(b); out.append((n, b)) } }
        for a in NSWorkspace.shared.runningApplications where a.activationPolicy == .regular {
            if let b = a.bundleIdentifier, let n = a.localizedName, !seen.contains(b) { seen.insert(b); out.append((n, b)) }
        }
        return out.sorted { $0.0.localizedCaseInsensitiveCompare($1.0) == .orderedAscending }.map { (name: $0.0, bundleID: $0.1) }
    }
}

// MARK: Models

struct ModelsPage: View {
    @EnvironmentObject var prefs: Prefs
    @EnvironmentObject var engines: EngineManager
    @EnvironmentObject var history: HistoryStore

    private func bestFor(_ id: String) -> String {
        switch id {
        case "cohere-nano": return "The fastest on short phrases. 14 languages."
        case "parakeet": return "The fastest on long English dictation."
        case "cohere-2": return "The most accurate Cohere model. Needs more memory."
        default: return "99 languages. Uses your Dictionary as a hint."
        }
    }

    var body: some View {
        PageScroll(title: "Models", subtitle: "Every model runs on this Mac. Nothing you say leaves it.") {
            VStack(spacing: 14) {
                ForEach(allEngines) { e in row(e) }
            }
            Card {
                HStack(spacing: 16) {
                    VStack(alignment: .leading, spacing: 4) {
                        Text("Keep every model loaded").font(Theme.bodyStrong).foregroundStyle(Theme.ink)
                        Text("Switch instantly, using about 11 GB of memory.").font(.system(size: 13.5 * Theme.scale)).foregroundStyle(Theme.sub)
                    }
                    Spacer()
                    Toggle("", isOn: $prefs.keepAllWarm).labelsHidden().toggleStyle(.switch).controlSize(.large)
                }
            }
        }
    }

    private func row(_ e: EngineSpec) -> some View {
        let st = engines.states[e.id] ?? .offline
        let selected = prefs.engineID == e.id
        return Card(padding: 22) {
            HStack(spacing: 18) {
                Image(systemName: selected ? "checkmark.circle.fill" : "circle")
                    .font(.system(size: 22 * Theme.scale)).foregroundStyle(selected ? Theme.accent : Theme.line)
                VStack(alignment: .leading, spacing: 5) {
                    HStack(spacing: 10) {
                        Text(e.name).font(Theme.h2).foregroundStyle(Theme.ink)
                        Text("In use").font(.system(size: 11.5 * Theme.scale, weight: .semibold)).foregroundStyle(Theme.accent)
                            .padding(.horizontal, 9).frame(height: 21).background(Capsule().fill(Theme.accentSoft))
                            .opacity(selected ? 1 : 0)
                    }
                    Text(bestFor(e.id)).font(.system(size: 14 * Theme.scale)).foregroundStyle(Theme.sub)
                    Text("\(latencyPhrase(history.stats(engine: e.id)?.p50)) · \(String(format: "%.1f", e.memoryGB)) GB")
                        .font(.system(size: 12.5 * Theme.scale)).foregroundStyle(Theme.faint)
                }
                Spacer()
                trailing(e, st, selected).frame(width: 150, alignment: .trailing)
            }
        }
        .onTapGesture { if engines.isInstalled(e.id) { prefs.engineID = e.id } }
    }

    @ViewBuilder private func trailing(_ e: EngineSpec, _ st: EngineState, _ selected: Bool) -> some View {
        switch st {
        case .notInstalled:
            Button("Install") { engines.install(e.id) }.controlSize(.large).buttonStyle(.borderedProminent)
        case .installing(let step):
            HStack(spacing: 8) { ProgressView().controlSize(.small); Text(step).font(.system(size: 12.5 * Theme.scale)).foregroundStyle(Theme.sub).lineLimit(1).frame(maxWidth: 200) }
        case .starting:
            HStack(spacing: 8) { ProgressView().controlSize(.small); Text("Loading").font(.system(size: 13 * Theme.scale)).foregroundStyle(Theme.sub) }
        case .failed:
            Button("Retry") { engines.isInstalled(e.id) ? engines.start(e.id) : engines.install(e.id) }.controlSize(.large)
        default:
            Button("Use") { prefs.engineID = e.id }.controlSize(.large).opacity(selected ? 0 : 1).disabled(selected)
        }
    }
}

// MARK: Settings

struct SettingsCard<Content: View>: View {
    let title: String
    @ViewBuilder let content: () -> Content
    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            Text(title).font(.system(size: 13 * Theme.scale, weight: .semibold)).foregroundStyle(Theme.sub).padding(.leading, 4)
            Card(padding: 0) {
                VStack(spacing: 0) { content() }
            }
        }
    }
}

/// A full-width dropdown: label on the left, arrows on the right, same shape as the shortcut field.
struct DropdownField<V: Hashable>: View {
    @Binding var selection: V
    let options: [(String, V)]
    var width: CGFloat = settingsControlWidth
    var body: some View {
        Menu {
            ForEach(Array(options.enumerated()), id: \.offset) { _, o in
                Button { selection = o.1 } label: {
                    if o.1 == selection { Label(o.0, systemImage: "checkmark") } else { Text(o.0) }
                }
            }
        } label: {
            HStack(spacing: 8) {
                Text(options.first { $0.1 == selection }?.0 ?? "—")
                    .font(.system(size: 13.5 * Theme.scale)).foregroundStyle(Theme.ink).lineLimit(1).minimumScaleFactor(0.8)
                Spacer(minLength: 0)
                Image(systemName: "chevron.up.chevron.down").font(.system(size: 10, weight: .semibold)).foregroundStyle(Theme.sub)
            }
            .padding(.horizontal, 11).frame(width: width, height: 30)
            .background(RoundedRectangle(cornerRadius: 7).fill(Theme.field))
            .contentShape(Rectangle())
        }
        .menuStyle(.button).buttonStyle(.plain).menuIndicator(.hidden).fixedSize()
    }
}

/// Every value control in Settings shares one width so their edges line up.
let settingsControlWidth: CGFloat = 240

struct SettingRow<Control: View>: View {
    let title: String
    var detail: String? = nil
    var divider = true
    @ViewBuilder let control: () -> Control
    var body: some View {
        VStack(spacing: 0) {
            HStack(alignment: .center, spacing: 20) {
                VStack(alignment: .leading, spacing: 3) {
                    Text(title).font(.system(size: 14.5 * Theme.scale)).foregroundStyle(Theme.ink)
                    if let detail { Text(detail).font(.system(size: 12.5 * Theme.scale)).foregroundStyle(Theme.faint).fixedSize(horizontal: false, vertical: true) }
                }
                Spacer(minLength: 12)
                control()
            }
            .padding(.horizontal, 20).padding(.vertical, 14)
            if divider { Divider().padding(.leading, 20) }
        }
    }
}

struct SettingsPage: View {
    enum Tab: String, CaseIterable, Identifiable { case general = "General", microphone = "Microphone", writing = "Writing", ai = "AI"; var id: String { rawValue } }
    static var initialTab: Tab = .general
    @State private var tab: Tab = SettingsPage.initialTab
    @EnvironmentObject var prefs: Prefs
    @EnvironmentObject var c: Controller
    @State private var devices: [InputDevice] = AudioDevices.inputs()
    @State private var confirmClear = false

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 24) {
                PageHeader(title: "Settings", subtitle: nil)
                HStack(spacing: 4) {
                    ForEach(Tab.allCases) { t in
                        Button { tab = t } label: {
                            Text(t.rawValue).font(.system(size: 13.5 * Theme.scale, weight: tab == t ? .semibold : .regular))
                                .foregroundStyle(tab == t ? Theme.ink : Theme.sub)
                                .padding(.horizontal, 16).frame(height: 32)
                                .background(Capsule().fill(tab == t ? Color.white : .clear).shadow(color: .black.opacity(tab == t ? 0.08 : 0), radius: 2, y: 1))
                                .contentShape(Capsule())
                        }
                        .buttonStyle(.plain)
                    }
                }
                .padding(4).background(Capsule().fill(Theme.well))
                switch tab {
                case .general: general
                case .microphone: microphone
                case .writing: writing
                case .ai: AISettingsTab()
                }
            }
            .padding(.horizontal, 48).padding(.top, 46).padding(.bottom, 40)
            .frame(maxWidth: .infinity, alignment: .leading)
            .frame(maxWidth: .infinity, alignment: .leading)
        }
        .onAppear { SettingsPage.initialTab = .general }   // a one-time jump (e.g. "Edit the prompt" → AI)
        .confirmationDialog("Delete all dictations and their recordings?", isPresented: $confirmClear) {
            Button("Delete everything", role: .destructive) { Controller.shared.history.clear() }
            Button("Cancel", role: .cancel) {}
        } message: { Text("This can't be undone.") }
    }

    @ViewBuilder private var general: some View {
        SettingsCard(title: "Dictation") {
            SettingRow(title: "Hold to talk", detail: "Click and press any shortcut: keys like ⌘⇧ held together, ⌥Space, or F13.") {
                HotkeyRecorder()
            }
            SettingRow(title: "Double-tap for hands-free", detail: "Tap once, then press again to keep talking with your hands free.") {
                Toggle("", isOn: $prefs.doubleTapLock).labelsHidden().toggleStyle(.switch)
            }
            SettingRow(title: "Model") {
                DropdownField(selection: $prefs.engineID, options: allEngines.map { ($0.name, $0.id) })
            }
            SettingRow(title: "Language", divider: false) {
                DropdownField(selection: $prefs.language, options: ["en", "auto", "es", "fr", "de", "it", "pt", "nl", "pl", "el", "ja", "ko", "zh", "vi", "ar"].map { code in
                    (code == "auto" ? "Detect automatically" : (Locale.current.localizedString(forLanguageCode: code) ?? code), code)
                })
            }
        }
        SettingsCard(title: "Typing it out") {
            SettingRow(title: "How text goes in") {
                DropdownField(selection: $prefs.insertMethod, options: [("Paste", InsertMethod.paste), ("Type keystrokes", InsertMethod.type)])
            }
            SettingRow(title: "Put my clipboard back after pasting") { Toggle("", isOn: $prefs.restoreClipboard).labelsHidden().toggleStyle(.switch) }
            SettingRow(title: "Show words as I talk") { Toggle("", isOn: $prefs.showPartial).labelsHidden().toggleStyle(.switch) }
            SettingRow(title: "Sounds", divider: false) {
                HStack(spacing: 12) {
                    Button("Preview") { c.previewSounds() }.buttonStyle(.link)
                    Toggle("", isOn: $prefs.sounds).labelsHidden().toggleStyle(.switch)
                }
            }
        }
        SettingsCard(title: "Startup") {
            SettingRow(title: "Open Murmur when I log in") {
                Toggle("", isOn: Binding(get: { c.launchAtLogin }, set: { c.launchAtLogin = $0 })).labelsHidden().toggleStyle(.switch)
            }
            SettingRow(title: "Show this window when Murmur starts") {
                Toggle("", isOn: $prefs.openHomeAtLaunch).labelsHidden().toggleStyle(.switch)
            }
            SettingRow(title: "Welcome window", detail: "Microphone, Accessibility and model setup.", divider: false) {
                Button("Show the welcome window again") { Windows.show(.onboarding) }.buttonStyle(.link)
            }
        }
    }

    @ViewBuilder private var microphone: some View {
        SettingsCard(title: "Input") {
            SettingRow(title: "Microphone", detail: "Using \(c.micDeviceName.isEmpty ? "the system default" : c.micDeviceName)") {
                DropdownField(selection: $prefs.inputDeviceUID, options: [("System default", "")] + devices.map { ($0.name, $0.uid) })
                    .onAppear { devices = AudioDevices.inputs() }
            }
            SettingRow(title: "Keep the microphone ready", detail: "Recording starts the instant you press. The orange mic dot stays on. With AirPods, pick the built-in mic instead.", divider: false) {
                Toggle("", isOn: $prefs.warmMic).labelsHidden().toggleStyle(.switch)
            }
        }
        SettingsCard(title: "Timing") {
            SettingRow(title: "Keep audio from just before I press", detail: "\(prefs.preRollMs) ms, so the first word is never cut off.") {
                Stepper("", value: $prefs.preRollMs, in: 0...1000, step: 50).labelsHidden()
            }
            SettingRow(title: "Keep audio after I let go", detail: "\(prefs.tailMs) ms, so the last word is never cut off.") {
                Stepper("", value: $prefs.tailMs, in: 0...400, step: 20).labelsHidden()
            }
            SettingRow(title: "Transcribe while I'm still talking", detail: "Long dictations come back as fast as short ones.", divider: false) {
                Toggle("", isOn: $prefs.chunking).labelsHidden().toggleStyle(.switch)
            }
        }
        SettingsCard(title: "Privacy") {
            SettingRow(title: "Keep recordings in History", detail: "Lets you replay and compare models. Stays on this Mac.") {
                Toggle("", isOn: $prefs.saveAudio).labelsHidden().toggleStyle(.switch)
            }
            SettingRow(title: "Clear all history", detail: "Deletes every dictation and recording.", divider: false) {
                Button("Clear", role: .destructive) { confirmClear = true }.disabled(Controller.shared.history.entries.isEmpty)
            }
        }
    }

    @ViewBuilder private var writing: some View {
        SettingsCard(title: "Cleanup") {
            SettingRow(title: "Fit to the cursor", detail: "Adds spaces and capitals based on the text around it.") {
                Toggle("", isOn: $prefs.smartSpacing).labelsHidden().toggleStyle(.switch)
            }
            SettingRow(title: "Remove “um” and “uh”") { Toggle("", isOn: $prefs.removeFillers).labelsHidden().toggleStyle(.switch) }
            SettingRow(title: "Fewer commas", detail: "Drops the commas models add for spoken pauses, like “Okay, so, like,”. Lists and clauses keep theirs.") {
                Toggle("", isOn: $prefs.fewerCommas).labelsHidden().toggleStyle(.switch)
            }
            SettingRow(title: "“New line” and “new paragraph”", detail: "Say them to add line breaks.") {
                Toggle("", isOn: $prefs.spokenCommands).labelsHidden().toggleStyle(.switch)
            }
            SettingRow(title: "Numbers as digits", detail: "“October twenty eighth” → “October 28th”, “twenty five percent” → “25%”.") {
                Toggle("", isOn: $prefs.numbersAsDigits).labelsHidden().toggleStyle(.switch)
            }
            SettingRow(title: "Keep everything exactly as spoken", divider: false) {
                Toggle("", isOn: $prefs.verbatim).labelsHidden().toggleStyle(.switch)
            }
        }
        SettingsCard(title: "Stats") {
            SettingRow(title: "My typing speed", detail: "\(prefs.typingWPM) words per minute. Used for “saved vs typing” on Home.", divider: false) {
                Stepper("", value: $prefs.typingWPM, in: 10...200, step: 5).labelsHidden()
            }
        }
    }
}

/// Wrapping row layout for chips.
struct FlowLayout: Layout {
    var spacing: CGFloat = 6
    func sizeThatFits(proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) -> CGSize {
        let maxW = proposal.width ?? 600
        var x: CGFloat = 0, y: CGFloat = 0, rowH: CGFloat = 0
        for s in subviews {
            let sz = s.sizeThatFits(.unspecified)
            if x + sz.width > maxW, x > 0 { x = 0; y += rowH + spacing; rowH = 0 }
            x += sz.width + spacing; rowH = max(rowH, sz.height)
        }
        return CGSize(width: maxW, height: y + rowH)
    }
    func placeSubviews(in bounds: CGRect, proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) {
        var x = bounds.minX, y = bounds.minY, rowH: CGFloat = 0
        for s in subviews {
            let sz = s.sizeThatFits(.unspecified)
            if x + sz.width > bounds.maxX, x > bounds.minX { x = bounds.minX; y += rowH + spacing; rowH = 0 }
            s.place(at: CGPoint(x: x, y: y), proposal: ProposedViewSize(sz))
            x += sz.width + spacing; rowH = max(rowH, sz.height)
        }
    }
}
