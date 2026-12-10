import AppKit
import SwiftUI

enum OverlayState: Equatable {
    case hidden
    case listening
    case loading(String)
    case transcribing
    case rewriting
    case done(Int)
    case message(String)
    case error(String)
}

final class OverlayModel: ObservableObject {
    @Published var state: OverlayState = .hidden
    @Published var levels: [CGFloat] = Array(repeating: 0, count: 28)
    @Published var partial = ""
    @Published var locked = false
}

/// Floating pill at the bottom of the screen with the pointer.
/// A non-activating panel, so it never steals focus from the field you're dictating into.
final class OverlayController {
    let model = OverlayModel()
    private var panel: NSPanel!
    private var hideWork: DispatchWorkItem?
    private var lastLevelPush = Date.distantPast
    private var peak: CGFloat = 0.02

    init() {
        let p = NSPanel(contentRect: NSRect(x: 0, y: 0, width: 640, height: 160),
                        styleMask: [.nonactivatingPanel, .borderless], backing: .buffered, defer: false)
        p.level = .statusBar
        p.isOpaque = false
        p.backgroundColor = .clear
        p.hasShadow = false
        p.ignoresMouseEvents = true
        p.isReleasedWhenClosed = false
        p.hidesOnDeactivate = false
        p.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .stationary, .ignoresCycle]
        let host = NSHostingView(rootView: OverlayView(model: model))
        host.frame = p.contentView!.bounds
        host.autoresizingMask = [.width, .height]
        p.contentView = host
        panel = p
        // Warm the window server and SwiftUI once at launch; afterwards the pill only changes alpha.
        p.alphaValue = 0
        p.orderFrontRegardless()
    }

    func set(_ s: OverlayState, hideAfter: TimeInterval? = nil) {
        hideWork?.cancel()
        if s == .listening {
            model.locked = false          // every new dictation starts unlocked; a double-tap sets it after
            model.partial = ""
            model.levels = Array(repeating: 0, count: model.levels.count)
            peak = 0.02
        }
        withAnimation(.spring(response: 0.22, dampingFraction: 0.85)) { model.state = s }
        if s == .hidden {
            panel.alphaValue = 0          // stays ordered in, so showing it again costs nothing
            model.locked = false
            return
        }
        position()
        panel.alphaValue = 1
        if !panel.isVisible { panel.orderFrontRegardless() }
        if let hideAfter {
            let w = DispatchWorkItem { [weak self] in self?.set(.hidden) }
            hideWork = w
            DispatchQueue.main.asyncAfter(deadline: .now() + hideAfter, execute: w)
        }
    }

    func pushLevel(_ rms: Float) {
        let now = Date()
        guard now.timeIntervalSince(lastLevelPush) > 1.0 / 40 else { return }
        lastLevelPush = now
        let v = CGFloat(rms)
        peak = max(peak * 0.995, v, 0.02)
        let norm = min(1, pow(v / peak, 0.7))
        var l = model.levels
        l.removeFirst()
        l.append(norm)
        model.levels = l
    }

    private func position() {
        let mouse = NSEvent.mouseLocation
        let screen = NSScreen.screens.first { NSMouseInRect(mouse, $0.frame, false) } ?? NSScreen.main
        guard let vf = screen?.visibleFrame else { return }
        let size = panel.frame.size
        panel.setFrameOrigin(NSPoint(x: vf.midX - size.width / 2, y: vf.minY + 18))
    }
}

struct OverlayView: View {
    @ObservedObject var model: OverlayModel

    var body: some View {
        VStack(spacing: 8) {
            Spacer(minLength: 0)
            if !model.partial.isEmpty, model.state == .listening {
                Text(model.partial.count > 110 ? "…" + model.partial.suffix(110) : model.partial)
                    .font(.system(size: 13, weight: .medium))
                    .foregroundStyle(.white.opacity(0.92))
                    .lineLimit(2)
                    .multilineTextAlignment(.center)
                    .padding(.horizontal, 14).padding(.vertical, 8)
                    .background(RoundedRectangle(cornerRadius: 12, style: .continuous).fill(.black.opacity(0.72)))
                    .frame(maxWidth: 560)
                    .transition(.opacity)
            }
            if model.state != .hidden {
                pill
                    .transition(.scale(scale: 0.85).combined(with: .opacity))
            }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .bottom)
        .padding(.bottom, 2)
    }

    /// One id per visual state, so SwiftUI cross-fades contents instead of stretching them.
    private var stateKey: String {
        switch model.state {
        case .listening: return "listening\(model.locked)"
        case .loading: return "loading"
        case .transcribing: return "transcribing"
        case .rewriting: return "rewriting"
        case .done: return "done"
        case .message(let m): return "message" + m
        case .error(let m): return "error" + m
        case .hidden: return "hidden"
        }
    }

    @ViewBuilder private var pill: some View {
        HStack(spacing: 8) {
            switch model.state {
            case .listening:
                if model.locked {
                    Image(systemName: "lock.fill").font(.system(size: 10, weight: .bold)).foregroundStyle(.white.opacity(0.8))
                }
                Bars(levels: model.levels)
            case .loading(let name):
                ProgressView().controlSize(.mini).tint(.white)
                Text("Loading \(name)…").pillText()
            case .transcribing:
                Dots()
            case .rewriting:
                Image(systemName: "sparkles").font(.system(size: 11, weight: .semibold)).foregroundStyle(Color(red: 0.75, green: 0.68, blue: 1))
                Text("Writing prompt").pillText()
                Dots()
            case .done(let ms):
                Image(systemName: "checkmark").font(.system(size: 10, weight: .heavy)).foregroundStyle(.green)
                Text("\(ms) ms").pillText()
            case .message(let m):
                Text(m).pillText()
            case .error(let m):
                Image(systemName: "exclamationmark.triangle.fill").font(.system(size: 10)).foregroundStyle(.orange)
                Text(m).pillText().lineLimit(1)
            case .hidden:
                EmptyView()
            }
        }
        .fixedSize()
        .padding(.horizontal, 14)
        .frame(height: 30, alignment: .center)
        .clipShape(Capsule(style: .continuous))   // nothing draws outside the pill while it resizes
        .background(
            Capsule(style: .continuous)
                .fill(.black.opacity(0.86))
                .overlay(Capsule(style: .continuous).strokeBorder(.white.opacity(0.14), lineWidth: 0.5))
                .shadow(color: .black.opacity(0.35), radius: 10, y: 3)
        )
    }
}

private extension Text {
    func pillText() -> some View { font(.system(size: 12, weight: .semibold, design: .rounded)).foregroundStyle(.white) }
}

private struct Bars: View {
    let levels: [CGFloat]
    var body: some View {
        HStack(alignment: .center, spacing: 2) {
            ForEach(levels.indices, id: \.self) { i in
                Capsule().fill(.white.opacity(0.92))
                    .frame(width: 2.5, height: 3 + levels[i] * 17)
            }
        }
        .animation(.linear(duration: 0.05), value: levels)
        .frame(height: 22)
    }
}

private struct Dots: View {
    @State private var on = false
    var body: some View {
        HStack(spacing: 5) {
            ForEach(0..<3) { i in
                Circle().fill(.white).frame(width: 5, height: 5)
                    .opacity(on ? 1 : 0.3)
                    .animation(.easeInOut(duration: 0.4).repeatForever().delay(Double(i) * 0.13), value: on)
            }
        }
        .onAppear { on = true }
    }
}
