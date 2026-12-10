import AppKit
import SwiftUI

/// `Murmur --render-assets <dir>` draws the app icon and README images from the real views,
/// fed with demo data. Run with MURMUR_HOME pointing at an empty folder.
@MainActor enum RenderAssets {
    static func run(_ dir: String) {
        let out = URL(fileURLWithPath: dir)
        try? FileManager.default.createDirectory(at: out, withIntermediateDirectories: true)
        let c = Controller.shared
        c.applyDemo()
        c.prefs.hotkey = .commandShift

        png(IconView(), size: CGSize(width: 1024, height: 1024), scale: 1, to: out.appendingPathComponent("icon-1024.png"))
        for px in [16, 32, 64, 128, 256, 512] {
            png(IconView(), size: CGSize(width: 1024, height: 1024), scale: CGFloat(px) / 1024, to: out.appendingPathComponent("icon-\(px).png"))
        }
        png(HeroView(), size: CGSize(width: 1280, height: 640), scale: 2, to: out.appendingPathComponent("hero.png"))
        png(StatesStrip(), size: CGSize(width: 1280, height: 200), scale: 2, to: out.appendingPathComponent("states.png"))

        let env = { (v: AnyView) in
            AnyView(v.environmentObject(c).environmentObject(c.prefs).environmentObject(c.engines).environmentObject(c.history))
        }
        snapshot(env(AnyView(MenuView().clipShape(RoundedRectangle(cornerRadius: 14)).padding(20))), to: out.appendingPathComponent("menu.png"), light: true)
        snapshot(env(AnyView(FakeWindow(title: "Murmur Settings", width: 680) { SettingsShot(tab: 0) { GeneralTab() } })), to: out.appendingPathComponent("settings.png"))
        snapshot(env(AnyView(FakeWindow(title: "Murmur Settings", width: 680) { SettingsShot(tab: 3) { EnginesTab() } })), to: out.appendingPathComponent("settings-engines.png"))
        snapshot(env(AnyView(FakeWindow(title: "Murmur Settings", width: 680) { SettingsShot(tab: 2) { TextTab() } })), to: out.appendingPathComponent("settings-text.png"))
        snapshot(env(AnyView(FakeWindow(title: "Murmur History", width: 1040) { HistoryShot() })), to: out.appendingPathComponent("history.png"))
        snapshot(env(AnyView(FakeWindow(title: "Welcome to Murmur", width: 560) { OnboardingView() })), to: out.appendingPathComponent("onboarding.png"))
        c.prefs.hotkey = .commandShift
        let all = c.history.entries
        c.history.setDemoEntries(Array(all.suffix(2)))
        HomeNav.shared.page = .home
        snapshot(env(AnyView(HomeView().frame(width: 1180, height: 800))), to: out.appendingPathComponent("home-start.png"), light: true)
        c.history.setDemoEntries(all)
        SettingsPage.initialTab = .ai
        HomeNav.shared.page = .settings
        snapshot(env(AnyView(HomeView().frame(width: 1180, height: 1400))), to: out.appendingPathComponent("home-ai.png"), light: true)
        SettingsPage.initialTab = .general
        for (page, name) in [(HomePage.home, "home"), (.history, "home-history"), (.dictionary, "home-dictionary"), (.snippets, "home-snippets"), (.style, "home-style"), (.models, "home-models"), (.settings, "home-settings")] {
            HomeNav.shared.page = page
            snapshot(env(AnyView(HomeView().frame(width: 1180, height: 800))), to: out.appendingPathComponent("\(name).png"), light: true)
        }
        print("rendered into \(out.path)")
    }

    private static func png<V: View>(_ v: V, size: CGSize, scale: CGFloat, to url: URL) {
        let r = ImageRenderer(content: v.frame(width: size.width, height: size.height))
        r.scale = scale
        r.isOpaque = false
        guard let cg = r.cgImage else { print("render failed: \(url.lastPathComponent)"); return }
        write(cg, to: url)
    }

    /// Real AppKit-backed controls (pickers, toggles, lists) only draw through a hosting view.
    private static func snapshot(_ v: AnyView, to url: URL, light: Bool = false) {
        let host = NSHostingView(rootView: v.environment(\.colorScheme, light ? .light : .dark))
        host.appearance = NSAppearance(named: light ? .aqua : .darkAqua)
        let fit = host.fittingSize
        let w = NSWindow(contentRect: NSRect(origin: NSPoint(x: -10000, y: -10000), size: fit),
                         styleMask: [.borderless], backing: .buffered, defer: false)
        w.appearance = NSAppearance(named: light ? .aqua : .darkAqua)
        w.isOpaque = false
        w.backgroundColor = .clear
        w.contentView = host
        w.orderFrontRegardless()
        host.layoutSubtreeIfNeeded()
        RunLoop.main.run(until: Date().addingTimeInterval(0.8))  // let lists and forms lay out
        host.layoutSubtreeIfNeeded()
        let rect = host.bounds
        guard let rep = host.bitmapImageRepForCachingDisplay(in: rect) else { return }
        host.cacheDisplay(in: rect, to: rep)
        w.orderOut(nil)
        if let cg = rep.cgImage { write(cg, to: url) }
    }

    private static func write(_ cg: CGImage, to url: URL) {
        let rep = NSBitmapImageRep(cgImage: cg)
        try? rep.representation(using: .png, properties: [:])?.write(to: url)
    }
}

// MARK: demo data

extension Controller {
    func applyDemo() {
        setDemo(latency: 84, text: "Sounds good. I'll send the updated draft over before lunch.")
        engines.setDemo(["cohere-nano": .ready, "parakeet": .ready, "cohere-2": .offline, "whisper": .notInstalled])
        let samples: [(String, String, Double, Double, Int, String)] = [
            ("cohere-nano", "Sounds good. I'll send the updated draft over before lunch.", 84, 3.4, 1, "Mail"),
            ("parakeet", "Can you move our sync to Thursday at two? Tuesday's packed.", 71, 4.1, 1, "Slack"),
            ("cohere-nano", "The export fix is merged. I added a test for the empty-file case and bumped the version.", 112, 9.8, 2, "GitHub"),
            ("cohere-2", "Let's keep the first paragraph and cut the rest. It reads better short.", 296, 5.2, 1, "Notes"),
            ("parakeet", "Remind me to renew the domain on Friday.", 58, 2.3, 1, "Reminders"),
            ("cohere-nano", "Thanks for the quick turnaround on this.", 61, 2.0, 1, "Mail"),
            ("cohere-nano", "Ship it.", 47, 0.9, 1, "Slack"),
        ]
        let bundles = ["Mail": "com.apple.mail", "Slack": "com.tinyspeck.slackmacgap", "GitHub": "com.github.GitHubClient",
                       "Notes": "com.apple.Notes", "Reminders": "com.apple.reminders", "Messages": "com.apple.MobileSMS", "Safari": "com.apple.Safari"]
        let filler = ["Pushing the fix now, should be live in ten minutes.", "Can we move this to next week? I'm out Thursday.",
                      "Added the screenshots to the doc, take a look when you can.", "Dinner at seven works for me.",
                      "Remind me to call the bank about the transfer.", "Great work on the launch, the numbers look strong."]
        let apps = ["Slack", "Mail", "Messages", "Notes", "Safari", "Slack"]
        var rng = SystemRandomNumberGenerator()
        let cal = Calendar.current
        for dayBack in stride(from: 29, through: 1, by: -1) where dayBack % 6 != 3 {
            let n = 2 + Int(UInt64.random(in: 0...5, using: &rng))
            for k in 0..<n {
                let base = cal.date(byAdding: .day, value: -dayBack, to: cal.startOfDay(for: Date()))!
                let t = base.addingTimeInterval(Double(9 * 3600 + k * 2300))
                let i = Int(UInt64.random(in: 0..<UInt64(filler.count), using: &rng))
                let app = apps[(dayBack + k) % apps.count]
                history.addDemo(HistoryEntry(date: t, engineID: k % 3 == 0 ? "parakeet" : "cohere-nano", text: filler[i], rawText: filler[i],
                                             audioSeconds: Double(filler[i].split(separator: " ").count) / 2.6, engineMs: 50, latencyMs: Double(55 + (k * 13) % 60),
                                             chunks: 1, appName: app, hasAudio: true, bundleID: bundles[app]))
            }
        }
        var t = cal.startOfDay(for: Date()).addingTimeInterval(9 * 3600)
        for s in samples.reversed() {
            t = t.addingTimeInterval(1500)
            history.addDemo(HistoryEntry(date: t, engineID: s.0, text: s.1, rawText: s.1, audioSeconds: s.3,
                                         engineMs: s.2 * 0.7, latencyMs: s.2, chunks: s.4, appName: s.5, hasAudio: true, bundleID: bundles[s.5]))
        }
        prefs.vocabulary = "Murmur, MLX, Parakeet, Sam"
        HistoryView.demoCompare = [
            "cohere-nano": ("Sounds good. I'll send the updated draft over before lunch.", 61),
            "parakeet": ("Sounds good. I'll send the updated draft over before lunch.", 74),
            "cohere-2": ("Sounds good - I'll send the updated draft over before lunch.", 188),
            "whisper": ("Sounds good, I'll send the updated draft over before lunch.", 431),
        ]
    }
}

// MARK: artwork

/// Flat, minimal: one indigo squircle, a faint top-left light, fine grain, five cream bars.
struct IconView: View {
    private static let ink = Color(red: 0.31, green: 0.23, blue: 0.91)      // #4F3BE8
    private static let cream = Color(red: 0.97, green: 0.95, blue: 0.91)    // #F7F2E8
    private let shape = RoundedRectangle(cornerRadius: 185, style: .continuous)

    var body: some View {
        ZStack {
            shape.fill(Self.ink)
                // Subtle lighting: a soft lift from the top-left, a soft fall-off to the bottom-right.
                .overlay(shape.fill(LinearGradient(colors: [.white.opacity(0.10), .clear, .black.opacity(0.10)],
                                                   startPoint: .topLeading, endPoint: .bottomTrailing)))
                .overlay(Grain().clipShape(shape))
                .frame(width: 824, height: 824)
            HStack(alignment: .center, spacing: 34) {
                ForEach(Array([0.34, 0.62, 1.0, 0.62, 0.34].enumerated()), id: \.offset) { _, h in
                    Capsule().fill(Self.cream).frame(width: 58, height: 400 * h)
                }
            }
        }
        .frame(width: 1024, height: 1024)
    }
}

/// Deterministic fine film grain: light and dark specks at very low opacity.
private struct Grain: View {
    var body: some View {
        Canvas { ctx, size in
            var rng = SplitMix(seed: 0x4D55524D)
            let n = Int(size.width * size.height / 5)
            for _ in 0..<n {
                let x = Double(rng.next() % UInt64(size.width)), y = Double(rng.next() % UInt64(size.height))
                let light = rng.next() & 1 == 0
                let a = 0.025 + Double(rng.next() % 1000) / 1000 * 0.04
                ctx.fill(Path(CGRect(x: x, y: y, width: 1.6, height: 1.6)),
                         with: .color(light ? .white.opacity(a) : .black.opacity(a * 1.2)))
            }
        }
        .allowsHitTesting(false)
    }
}

private struct SplitMix {
    var state: UInt64
    init(seed: UInt64) { state = seed }
    mutating func next() -> UInt64 {
        state &+= 0x9E3779B97F4A7C15
        var z = state
        z = (z ^ (z >> 30)) &* 0xBF58476D1CE4E5B9
        z = (z ^ (z >> 27)) &* 0x94D049BB133111EB
        return z ^ (z >> 31)
    }
}

struct FakeWindow<Content: View>: View {
    let title: String?
    let width: CGFloat
    @ViewBuilder let content: () -> Content
    var body: some View {
        VStack(spacing: 0) {
            if let title {
                ZStack {
                    HStack(spacing: 8) {
                        ForEach([Color(red: 1, green: 0.37, blue: 0.34), Color(red: 1, green: 0.74, blue: 0.18), Color(red: 0.16, green: 0.79, blue: 0.25)], id: \.self) {
                            Circle().fill($0).frame(width: 12, height: 12)
                        }
                        Spacer()
                    }
                    Text(title).font(.system(size: 13, weight: .semibold)).foregroundStyle(.white.opacity(0.85))
                }
                .padding(.horizontal, 14).frame(height: 38)
                .background(Color(white: 0.16))
            }
            content().frame(width: width)
        }
        .background(Color(white: 0.12))
        .clipShape(RoundedRectangle(cornerRadius: 12, style: .continuous))
        .overlay(RoundedRectangle(cornerRadius: 12, style: .continuous).strokeBorder(.white.opacity(0.12), lineWidth: 1))
        .padding(28)
    }
}

private struct DemoPill: View {
    let state: OverlayState
    var partial = ""
    var locked = false
    var body: some View {
        let m = OverlayModel()
        m.state = state
        m.partial = partial
        m.locked = locked
        m.levels = (0..<28).map { (i: Int) -> CGFloat in
            let x = Double(i)
            let a: Double = abs(sin(x * 0.55))
            let b: Double = 0.4 + 0.6 * abs(cos(x * 0.21))
            return CGFloat(0.15 + 0.85 * a * b)
        }
        return OverlayView(model: m)
    }
}

struct StatesStrip: View {
    var body: some View {
        HStack(spacing: 0) {
            ForEach(Array(items.enumerated()), id: \.offset) { _, it in
                VStack(spacing: 18) {
                    DemoPill(state: it.0, locked: it.2).frame(width: 300, height: 44).scaleEffect(1.3)
                    Text(it.1).font(.system(size: 15, weight: .medium)).foregroundStyle(.white.opacity(0.7))
                }
                .frame(maxWidth: .infinity)
            }
        }
        .frame(width: 1280, height: 200)
        .background(LinearGradient(colors: [Color(red: 0.09, green: 0.08, blue: 0.16), Color(red: 0.05, green: 0.05, blue: 0.08)], startPoint: .top, endPoint: .bottom))
    }
    private var items: [(OverlayState, String, Bool)] {
        [(.listening, "Holding: listening", false), (.listening, "Double-tapped: hands-free", true),
         (.transcribing, "Released: transcribing", false), (.done(84), "Inserted", false)]
    }
}

struct HeroView: View {
    var body: some View {
        ZStack {
            LinearGradient(colors: [Color(red: 0.20, green: 0.14, blue: 0.55), Color(red: 0.06, green: 0.05, blue: 0.16), Color(red: 0.02, green: 0.02, blue: 0.05)],
                           startPoint: .topLeading, endPoint: .bottomTrailing)
            RadialGradient(colors: [Color(red: 0.45, green: 0.35, blue: 1).opacity(0.45), .clear], center: .init(x: 0.78, y: 0.2), startRadius: 0, endRadius: 520)
            HStack(alignment: .center, spacing: 56) {
                VStack(alignment: .leading, spacing: 18) {
                    HStack(spacing: 14) {
                        IconView().frame(width: 1024, height: 1024).scaleEffect(72.0 / 1024).frame(width: 72, height: 72)
                        Text("Murmur").font(.system(size: 54, weight: .bold, design: .rounded)).foregroundStyle(.white)
                    }
                    Text("Hold a key. Talk. Let go.\nYour words are there before\nyour finger is off the key.")
                        .font(.system(size: 30, weight: .semibold, design: .rounded))
                        .foregroundStyle(.white.opacity(0.92))
                        .lineSpacing(4)
                    HStack(spacing: 10) {
                        chip("~50 ms after release")
                        chip("4 open models")
                        chip("100% on-device")
                    }
                }
                editor
            }
            .padding(.horizontal, 70)
        }
        .frame(width: 1280, height: 640)
    }

    private func chip(_ s: String) -> some View {
        Text(s).font(.system(size: 15, weight: .semibold, design: .rounded)).foregroundStyle(.white)
            .padding(.horizontal, 12).padding(.vertical, 7)
            .background(Capsule().fill(.white.opacity(0.12)))
            .overlay(Capsule().strokeBorder(.white.opacity(0.18), lineWidth: 1))
    }

    private var editor: some View {
        VStack(spacing: 0) {
            FakeWindow(title: "Message to Sam", width: 520) {
                VStack(alignment: .leading, spacing: 10) {
                    Text("Hey Sam,").foregroundStyle(.white.opacity(0.9))
                    (Text("Sounds good. I'll send the updated draft over before lunch")
                        .foregroundColor(.white)
                     + Text("|").foregroundColor(Color(red: 0.55, green: 0.6, blue: 1)))
                    RoundedRectangle(cornerRadius: 3).fill(.white.opacity(0.08)).frame(width: 300, height: 10)
                    RoundedRectangle(cornerRadius: 3).fill(.white.opacity(0.08)).frame(width: 220, height: 10)
                }
                .font(.system(size: 19))
                .padding(22)
                .frame(maxWidth: .infinity, minHeight: 210, alignment: .topLeading)
            }
            DemoPill(state: .done(84)).frame(height: 60).offset(y: -44)
        }
    }
}

/// Settings tab content with a static tab header (the real toolbar tabs don't draw offscreen).
struct SettingsShot<Content: View>: View {
    let tab: Int
    @ViewBuilder let content: () -> Content
    var body: some View {
        VStack(spacing: 0) {
            HStack(spacing: 4) {
                ForEach(Array([("gearshape", "General"), ("mic", "Audio"), ("textformat", "Text"), ("cpu", "Engines")].enumerated()), id: \.offset) { i, t in
                    VStack(spacing: 3) {
                        Image(systemName: t.0).font(.system(size: 17))
                        Text(t.1).font(.system(size: 11))
                    }
                    .foregroundStyle(i == tab ? Color.accentColor : .secondary)
                    .frame(width: 74, height: 50)
                    .background(RoundedRectangle(cornerRadius: 7).fill(i == tab ? Color.white.opacity(0.08) : .clear))
                }
            }
            .padding(.vertical, 8)
            content().frame(height: 560)
        }
    }
}

/// History window with a plain sidebar (the split-view sidebar material doesn't draw offscreen).
struct HistoryShot: View {
    @EnvironmentObject var history: HistoryStore
    var body: some View {
        HStack(spacing: 0) {
            VStack(alignment: .leading, spacing: 0) {
                StatsStrip().padding(12)
                Divider()
                ForEach(Array(history.entries.enumerated()), id: \.offset) { i, e in
                    VStack(alignment: .leading, spacing: 3) {
                        Text(e.text).lineLimit(2).font(.callout)
                        Text("\(engineSpec(e.engineID).name) · \(Int(e.latencyMs)) ms · \(e.appName ?? "")")
                            .font(.caption2).foregroundStyle(.secondary)
                    }
                    .padding(.horizontal, 12).padding(.vertical, 7)
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .background(RoundedRectangle(cornerRadius: 6).fill(i == 0 ? Color.accentColor.opacity(0.35) : .clear).padding(.horizontal, 6))
                }
                Spacer()
            }
            .frame(width: 380)
            .background(Color(white: 0.15))
            Divider()
            if let e = history.entries.first { EntryDetail(entry: e) }
        }
        .frame(height: 720)
    }
}
