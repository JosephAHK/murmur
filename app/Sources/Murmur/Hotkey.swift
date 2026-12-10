import AppKit
import Carbon.HIToolbox
import CoreGraphics

/// Marks events Murmur posts itself (Cmd+V, typed text) so the tap ignores them.
let murmurEventTag: Int64 = 0x4D55524D  // "MURM"

/// Any hold-to-talk shortcut: modifiers alone (⌘⇧, right ⌥, fn), modifiers + a key (⌥Space), or one key (F13).
struct HotkeySpec: Codable, Equatable {
    var mods: UInt64          // generic modifier flags (⌘ ⇧ ⌃ ⌥ fn) that must be held, exactly
    var side: UInt64 = 0      // device-specific bits that must also be set (a single modifier is side-specific)
    var keyCode: Int64? = nil // nil = modifiers only

    static let cmd = CGEventFlags.maskCommand.rawValue
    static let shift = CGEventFlags.maskShift.rawValue
    static let ctrl = CGEventFlags.maskControl.rawValue
    static let alt = CGEventFlags.maskAlternate.rawValue
    static let fn = CGEventFlags.maskSecondaryFn.rawValue
    static let relevant = cmd | shift | ctrl | alt | fn

    // device-dependent bits (IOKit NX_DEVICE*KEYMASK)
    static let sideBits: [(UInt64, UInt64, String)] = [   // (bit, generic, name)
        (0x0001, ctrl, "left ⌃"), (0x2000, ctrl, "right ⌃"),
        (0x0002, shift, "left ⇧"), (0x0004, shift, "right ⇧"),
        (0x0008, cmd, "left ⌘"), (0x0010, cmd, "right ⌘"),
        (0x0020, alt, "left ⌥"), (0x0040, alt, "right ⌥"),
    ]

    static let commandShift = HotkeySpec(mods: cmd | shift)
    static let rightOption = HotkeySpec(mods: alt, side: 0x40)
    static let rightCommand = HotkeySpec(mods: cmd, side: 0x10)
    static let fnKey = HotkeySpec(mods: fn)
    static let controlOption = HotkeySpec(mods: ctrl | alt)
    static let presets: [(String, HotkeySpec)] = [
        ("⌘ ⇧  Command + Shift", commandShift), ("right ⌥  Right Option", rightOption),
        ("right ⌘  Right Command", rightCommand), ("fn  Globe", fnKey), ("⌃ ⌥  Control + Option", controlOption),
    ]

    /// Keys as shown on key caps, in macOS order: ⌃ ⌥ ⇧ ⌘ fn, then the key.
    var displayKeys: [String] {
        var out: [String] = []
        if side != 0, let s = Self.sideBits.first(where: { side & $0.0 != 0 }), mods.nonzeroBitCount == 1 {
            out.append(s.2)
        } else {
            if mods & Self.ctrl != 0 { out.append("⌃") }
            if mods & Self.alt != 0 { out.append("⌥") }
            if mods & Self.shift != 0 { out.append("⇧") }
            if mods & Self.cmd != 0 { out.append("⌘") }
        }
        if mods & Self.fn != 0, !(side != 0 && mods.nonzeroBitCount == 1) { out.append("fn") }
        if let k = keyCode { out.append(Self.keyName(k)) }
        return out
    }
    var label: String { displayKeys.joined(separator: " ") }

    /// Legacy enum values from earlier versions.
    static func legacy(_ raw: String) -> HotkeySpec? {
        switch raw {
        case "commandShift": return commandShift
        case "rightOption": return rightOption
        case "rightCommand": return rightCommand
        case "rightControl": return HotkeySpec(mods: ctrl, side: 0x2000)
        case "fn": return fnKey
        case "controlOption": return controlOption
        default: return nil
        }
    }

    static func keyName(_ code: Int64) -> String {
        let special: [Int64: String] = [
            49: "Space", 36: "Return", 48: "Tab", 53: "Esc", 51: "Delete", 117: "⌦", 76: "Enter",
            123: "←", 124: "→", 125: "↓", 126: "↑", 115: "Home", 119: "End", 116: "Page Up", 121: "Page Down",
            122: "F1", 120: "F2", 99: "F3", 118: "F4", 96: "F5", 97: "F6", 98: "F7", 100: "F8", 101: "F9", 109: "F10",
            103: "F11", 111: "F12", 105: "F13", 107: "F14", 113: "F15", 106: "F16", 64: "F17", 79: "F18", 80: "F19", 90: "F20",
        ]
        if let s = special[code] { return s }
        // Printable keys: ask the current keyboard layout what this key types.
        guard let src = TISCopyCurrentKeyboardLayoutInputSource()?.takeRetainedValue(),
              let ptr = TISGetInputSourceProperty(src, kTISPropertyUnicodeKeyLayoutData) else { return "Key \(code)" }
        let data = Unmanaged<CFData>.fromOpaque(ptr).takeUnretainedValue() as Data
        var dead: UInt32 = 0
        var chars = [UniChar](repeating: 0, count: 4)
        var len = 0
        let status = data.withUnsafeBytes { raw -> OSStatus in
            UCKeyTranslate(raw.bindMemory(to: UCKeyboardLayout.self).baseAddress, UInt16(code), UInt16(kUCKeyActionDisplay), 0,
                           UInt32(LMGetKbdType()), OptionBits(kUCKeyTranslateNoDeadKeysBit), &dead, 4, &len, &chars)
        }
        guard status == noErr, len > 0 else { return "Key \(code)" }
        return String(utf16CodeUnits: chars, count: len).uppercased()
    }

    /// Plain letters/digits alone would stop you typing them.
    var isUsable: Bool {
        if keyCode == nil { return mods != 0 }
        if mods != 0 { return true }
        let name = Self.keyName(keyCode!)
        return name.count > 1  // named keys (F5, Space…) only
    }
}

/// Global hold-to-talk key via a CGEventTap. Needs Accessibility permission.
final class HotkeyMonitor {
    var spec: HotkeySpec = .rightOption { didSet { if spec != oldValue { isDown = false } } }
    /// While the shortcut recorder is open, the tap passes everything through.
    var suspended = false
    var onDown: (() -> Void)?
    var onUp: (() -> Void)?
    /// Called for other key presses while a dictation is live. Return true to swallow the key.
    var onKeyDown: ((Int64) -> Bool)?
    private(set) var isDown = false
    private var tap: CFMachPort?
    private var source: CFRunLoopSource?

    var isInstalled: Bool { tap != nil }

    @discardableResult
    func install() -> Bool {
        if tap != nil { return true }
        let mask = (1 << CGEventType.flagsChanged.rawValue) | (1 << CGEventType.keyDown.rawValue) | (1 << CGEventType.keyUp.rawValue)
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

    /// How late the last key event reached us (ms), from the event's own timestamp.
    private(set) var lastDeliveryMs: Double = 0

    private func set(_ down: Bool) {
        guard down != isDown else { return }
        isDown = down
        if down { onDown?() } else { onUp?() }
    }

    private func handle(type: CGEventType, event: CGEvent) -> Unmanaged<CGEvent>? {
        if type == .tapDisabledByTimeout || type == .tapDisabledByUserInput {
            if let tap { CGEvent.tapEnable(tap: tap, enable: true) }
            return Unmanaged.passUnretained(event)
        }
        if suspended || event.getIntegerValueField(.eventSourceUserData) == murmurEventTag {
            return Unmanaged.passUnretained(event)
        }
        lastDeliveryMs = Double(clock_gettime_nsec_np(CLOCK_UPTIME_RAW) &- event.timestamp) / 1e6
        let raw = event.flags.rawValue
        let mods = raw & HotkeySpec.relevant
        let code = event.getIntegerValueField(.keyboardEventKeycode)
        // The user's own ⌘V right after a dictation: restore their clipboard before the paste goes through.
        if type == .keyDown, code == 9, event.flags.contains(.maskCommand) { TextInserter.restoreNow() }

        if let key = spec.keyCode {
            // Modifiers + key (or a lone key): the key itself is the trigger; swallow it so it never types.
            if code == key, type == .keyDown || type == .keyUp {
                if type == .keyDown {
                    let isRepeat = event.getIntegerValueField(.keyboardEventAutorepeat) != 0
                    if isDown || isRepeat { return isDown ? nil : Unmanaged.passUnretained(event) }
                    if mods & ~HotkeySpec.fn == spec.mods & ~HotkeySpec.fn { set(true); return nil }
                } else if isDown {
                    set(false); return nil
                }
            }
        } else if type == .flagsChanged {
            // Modifiers only: down while exactly these modifiers are held (on the required side, if any).
            let pressed = mods == spec.mods && (spec.side == 0 || raw & spec.side != 0)
            set(pressed)
            return Unmanaged.passUnretained(event)
        }

        if type == .keyDown, let f = onKeyDown, f(code) { return nil }
        return Unmanaged.passUnretained(event)
    }
}
