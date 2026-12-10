import AppKit
import CoreGraphics

/// Marks events Murmur posts itself (Cmd+V, typed text) so the tap ignores them.
let murmurEventTag: Int64 = 0x4D55524D  // "MURM"

/// Global hold-to-talk key via a CGEventTap. Needs Accessibility permission.
final class HotkeyMonitor {
    var choice: HotkeyChoice = .rightOption
    var onDown: (() -> Void)?
    var onUp: (() -> Void)?
    /// Called for key presses while the hotkey session is live. Return true to swallow the key.
    var onKeyDown: ((Int64) -> Bool)?
    private(set) var isDown = false
    private var tap: CFMachPort?
    private var source: CFRunLoopSource?

    var isInstalled: Bool { tap != nil }

    @discardableResult
    func install() -> Bool {
        if tap != nil { return true }
        let mask = (1 << CGEventType.flagsChanged.rawValue) | (1 << CGEventType.keyDown.rawValue)
        let cb: CGEventTapCallBack = { _, type, event, refcon in
            let me = Unmanaged<HotkeyMonitor>.fromOpaque(refcon!).takeUnretainedValue()
            return me.handle(type: type, event: event)
        }
        guard let t = CGEvent.tapCreate(tap: .cgSessionEventTap, place: .headInsertEventTap, options: .defaultTap,
                                        eventsOfInterest: CGEventMask(mask), callback: cb,
                                        userInfo: Unmanaged.passUnretained(self).toOpaque()) else { return false }
        tap = t
        source = CFMachPortCreateRunLoopSource(kCFAllocatorDefault, t, 0)
        CFRunLoopAddSource(CFRunLoopGetMain(), source, .commonModes)
        CGEvent.tapEnable(tap: t, enable: true)
        return true
    }

    private func handle(type: CGEventType, event: CGEvent) -> Unmanaged<CGEvent>? {
        if type == .tapDisabledByTimeout || type == .tapDisabledByUserInput {
            if let tap { CGEvent.tapEnable(tap: tap, enable: true) }
            return Unmanaged.passUnretained(event)
        }
        if event.getIntegerValueField(.eventSourceUserData) == murmurEventTag {
            return Unmanaged.passUnretained(event)
        }
        if type == .flagsChanged {
            let code = event.getIntegerValueField(.keyboardEventKeycode)
            let raw = event.flags.rawValue
            if let pressed = pressedState(code: code, raw: raw, flags: event.flags), pressed != isDown {
                isDown = pressed
                if pressed { onDown?() } else { onUp?() }
            }
        } else if type == .keyDown {
            let code = event.getIntegerValueField(.keyboardEventKeycode)
            if let f = onKeyDown, f(code) { return nil }
        }
        return Unmanaged.passUnretained(event)
    }

    /// nil = this event isn't about our key.
    private func pressedState(code: Int64, raw: UInt64, flags: CGEventFlags) -> Bool? {
        switch choice {
        case .rightOption: return code == 61 ? raw & 0x40 != 0 : nil
        case .rightCommand: return code == 54 ? raw & 0x10 != 0 : nil
        case .rightControl: return code == 62 ? raw & 0x2000 != 0 : nil
        case .fn: return (code == 63 || code == 179) ? flags.contains(.maskSecondaryFn) : nil
        case .commandShift:
            return flags.contains(.maskCommand) && flags.contains(.maskShift)
                && !flags.contains(.maskControl) && !flags.contains(.maskAlternate)
        case .controlOption:
            return flags.contains(.maskControl) && flags.contains(.maskAlternate)
                && !flags.contains(.maskCommand) && !flags.contains(.maskShift)
        }
    }
}
