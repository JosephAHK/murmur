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
            Image(nsImage: c.phase == .recording ? MenuBarIcon.active() : MenuBarIcon.template(hollow: c.phase == .transcribing))
        }
        .menuBarExtraStyle(.window)
    }
}

final class AppDelegate: NSObject, NSApplicationDelegate {
    func applicationDidFinishLaunching(_ n: Notification) {
        let args = CommandLine.arguments
        if args.contains("--bench-text") { SelfTest.benchText(); exit(0) }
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
        } else if c.prefs.openHomeAtLaunch {
            Windows.show(.home(.home))
        }
    }

    /// Clicking the Dock icon (shown while Home is open) brings Home back.
    func applicationShouldHandleReopen(_ sender: NSApplication, hasVisibleWindows flag: Bool) -> Bool {
        Windows.show(.home(HomeNav.shared.page))
        return true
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
    enum Kind { case settings, history, onboarding, home(HomePage) }
    private static var open: [String: NSWindow] = [:]
    private static let homeDelegate = HomeWindowDelegate()

    /// Closes the welcome window (it finishes by itself once setup is done).
    static func closeOnboarding() { open["onboarding"]?.close() }

    static func show(_ kind: Kind) {
        let c = Controller.shared
        let key: String, title: String, size: NSSize, view: AnyView
        switch kind {
        case .settings:
            show(.home(.settings)); return
        case .history:
            show(.home(.history)); return
        case .home(let page):
            HomeNav.shared.page = page
            NSApp.setActivationPolicy(.regular)
            if let w = open["home"] { NSApp.activate(ignoringOtherApps: true); w.makeKeyAndOrderFront(nil); return }
            let root = HomeView()
                .environmentObject(c).environmentObject(c.prefs).environmentObject(c.engines).environmentObject(c.history)
            let w = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 1180, height: 780),
                             styleMask: [.titled, .closable, .miniaturizable, .resizable, .fullSizeContentView],
                             backing: .buffered, defer: false)
            w.title = "Murmur"
            w.titlebarAppearsTransparent = true
            w.titleVisibility = .hidden
            w.appearance = NSAppearance(named: .aqua)
            w.backgroundColor = NSColor(red: 0.969, green: 0.965, blue: 0.953, alpha: 1)
            let host = NSHostingView(rootView: root)
            host.sizingOptions = []   // the window keeps its size; pages never resize it (no jumping traffic lights)
            w.contentView = host
            // Resizable, but never below the size where the sidebar and pages still fit.
            let minSize = HomeWindowDelegate.minContent
            w.contentMinSize = minSize
            w.minSize = w.frameRect(forContentRect: NSRect(origin: .zero, size: minSize)).size
            w.isReleasedWhenClosed = false
            w.setFrameAutosaveName("MurmurHome")
            if w.setFrameUsingName("MurmurHome") {
                let c = w.contentRect(forFrameRect: w.frame).size
                if c.width < minSize.width || c.height < minSize.height { w.setContentSize(NSSize(width: 1180, height: 780)); w.center() }
            } else {
                w.setContentSize(NSSize(width: 1180, height: 780))
                w.center()
            }
            w.delegate = homeDelegate
            open["home"] = w
            NSApp.activate(ignoringOtherApps: true)
            w.makeKeyAndOrderFront(nil)
            return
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

/// Home shows a Dock icon while open; closing it returns Murmur to the menu bar only.
final class HomeWindowDelegate: NSObject, NSWindowDelegate {
    static let minContent = NSSize(width: 1080, height: 700)

    /// Hard floor on live resizing (belt and braces: contentMinSize alone wasn't always honoured).
    func windowWillResize(_ sender: NSWindow, to frameSize: NSSize) -> NSSize {
        let minFrame = sender.frameRect(forContentRect: NSRect(origin: .zero, size: Self.minContent)).size
        return NSSize(width: max(frameSize.width, minFrame.width), height: max(frameSize.height, minFrame.height))
    }

    func windowWillClose(_ notification: Notification) {
        DispatchQueue.main.async { NSApp.setActivationPolicy(.accessory) }
    }
}
