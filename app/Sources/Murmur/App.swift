import AppKit
import SwiftUI

@main
struct MurmurApp: App {
    @NSApplicationDelegateAdaptor(AppDelegate.self) var delegate
    @ObservedObject private var c: Controller

    init() {
        Paths.prepare()  // before anything reads engines/ or history/
        _c = ObservedObject(wrappedValue: Controller.shared)
    }

    var body: some Scene {
        MenuBarExtra {
            MenuView()
                .environmentObject(Controller.shared)
                .environmentObject(Controller.shared.prefs)
                .environmentObject(Controller.shared.engines)
                .environmentObject(Controller.shared.history)
        } label: {
            Image(systemName: c.phase == .recording ? "waveform.circle.fill" : c.phase == .transcribing ? "ellipsis.circle" : "waveform")
        }
        .menuBarExtraStyle(.window)
    }
}

final class AppDelegate: NSObject, NSApplicationDelegate {
    func applicationDidFinishLaunching(_ n: Notification) {
        let args = CommandLine.arguments
        if let i = args.firstIndex(of: "--render-assets"), i + 1 < args.count {
            MainActor.assumeIsolated { RenderAssets.run(args[i + 1]) }
            exit(0)
        }
        if let i = args.firstIndex(of: "--selftest") {
            let rest = Array(args[(i + 1)...])
            Task.detached {
                let code = await SelfTest.run(rest)
                exit(code)
            }
            return
        }
        let c = Controller.shared
        c.boot()
        if !AXIsProcessTrusted() || AVAuthorization.mic != .authorized {
            Windows.show(.onboarding)
        }
    }

    func applicationWillTerminate(_ n: Notification) {
        Controller.shared.shutdown()
    }
}

import AVFoundation
enum AVAuthorization {
    static var mic: AVAuthorizationStatus { AVCaptureDevice.authorizationStatus(for: .audio) }
}

/// Plain NSWindows hosting SwiftUI: reliable in a menu-bar-only (LSUIElement) app.
enum Windows {
    enum Kind { case settings, history, onboarding }
    private static var open: [String: NSWindow] = [:]

    static func show(_ kind: Kind) {
        let c = Controller.shared
        let key: String, title: String, size: NSSize, view: AnyView
        switch kind {
        case .settings:
            key = "settings"; title = "Murmur Settings"; size = NSSize(width: 680, height: 560)
            view = AnyView(SettingsView())
        case .history:
            key = "history"; title = "Murmur History"; size = NSSize(width: 980, height: 640)
            view = AnyView(HistoryView())
        case .onboarding:
            key = "onboarding"; title = "Welcome to Murmur"; size = NSSize(width: 560, height: 520)
            view = AnyView(OnboardingView())
        }
        NSApp.activate(ignoringOtherApps: true)
        if let w = open[key] { w.makeKeyAndOrderFront(nil); return }
        let root = view
            .environmentObject(c)
            .environmentObject(c.prefs)
            .environmentObject(c.engines)
            .environmentObject(c.history)
        let w = NSWindow(contentRect: NSRect(origin: .zero, size: size),
                         styleMask: [.titled, .closable, .miniaturizable, .resizable], backing: .buffered, defer: false)
        w.title = title
        w.contentView = NSHostingView(rootView: root)
        w.isReleasedWhenClosed = false
        w.center()
        w.makeKeyAndOrderFront(nil)
        open[key] = w
    }
}
