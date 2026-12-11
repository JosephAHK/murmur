using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace Murmur;

/// Global hold-to-talk key via a low-level keyboard hook on its own high-priority thread.
/// The callback only updates state and hands events to the UI thread, so Windows never times it out.
public sealed class HotkeyMonitor
{
    /// Marks keystrokes Murmur sends itself (Ctrl+V, typed text) so the hook ignores them.
    public static readonly UIntPtr Tag = new(0x4D55524D); // "MURM"

    volatile HotkeySpec _spec = HotkeySpec.LeftCtrlShift;
    public HotkeySpec Spec { get => _spec; set { if (value != _spec) { _spec = value; _isDown = false; } } }

    /// While the shortcut recorder is open, every key goes to RecorderSink instead (return true to swallow).
    public volatile bool Suspended;
    public Func<int, bool, bool>? RecorderSink;

    public Action? OnDown, OnUp;
    /// Other key presses while a dictation is live or a rewrite is running. Return true to swallow the key.
    /// Runs on the hook thread: keep it quick and thread-safe.
    public Func<int, bool>? OnKeyDown;
    /// The user's own Ctrl+V (not ours).
    public Action? OnUserPaste;

    volatile bool _isDown;
    public bool IsDown => _isDown;
    volatile int _held; // ModBits held right now
    public ModBits Held => (ModBits)_held;

    Native.LowLevelKeyboardProc? _proc; // kept alive: the hook holds a raw pointer to it
    IntPtr _hook;
    uint _threadId;
    public bool IsInstalled => _hook != IntPtr.Zero;

    public bool Install()
    {
        if (_hook != IntPtr.Zero) return true;
        using var ready = new ManualResetEventSlim();
        var t = new Thread(() =>
        {
            _threadId = Native.GetCurrentThreadId();
            _proc = Callback;
            _hook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, _proc, Native.GetModuleHandle(null), 0);
            ready.Set();
            while (Native.GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0) { }
            if (_hook != IntPtr.Zero) Native.UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }) { IsBackground = true, Name = "murmur.hotkey", Priority = ThreadPriority.Highest };
        t.Start();
        ready.Wait(2000);
        return _hook != IntPtr.Zero;
    }

    public void Uninstall()
    {
        if (_threadId != 0) Native.PostThreadMessage(_threadId, 0x0012 /* WM_QUIT */, IntPtr.Zero, IntPtr.Zero);
    }

    static ModBits ModFor(uint vk) => vk switch
    {
        0xA2 => ModBits.LCtrl, 0xA3 => ModBits.RCtrl,
        0xA0 => ModBits.LShift, 0xA1 => ModBits.RShift,
        0xA4 => ModBits.LAlt, 0xA5 => ModBits.RAlt,
        0x5B => ModBits.LWin, 0x5C => ModBits.RWin,
        _ => ModBits.None,
    };

    void SetDown(bool down)
    {
        if (down == _isDown) return;
        _isDown = down;
        if (down && _spec.UsesAltOrWin) SendMaskKey();
        (down ? OnDown : OnUp)?.Invoke();
    }

    /// Alt or Win pressed and released on its own opens the window menu or Start. A harmless unassigned
    /// key in between (vk 0xE8, as AutoHotkey does) tells Windows it was part of a combination.
    static void SendMaskKey()
    {
        var inputs = new Native.INPUT[2];
        for (var i = 0; i < 2; i++)
        {
            inputs[i].type = Native.INPUT_KEYBOARD;
            inputs[i].U.ki = new Native.KEYBDINPUT { wVk = 0xE8, dwFlags = i == 1 ? Native.KEYEVENTF_KEYUP : 0, dwExtraInfo = Tag };
        }
        Native.SendInput(2, inputs, Marshal.SizeOf<Native.INPUT>());
    }

    IntPtr Callback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode < 0) return Native.CallNextHookEx(_hook, nCode, wParam, lParam);
        var k = Marshal.PtrToStructure<Native.KBDLLHOOKSTRUCT>(lParam);
        if (k.dwExtraInfo == Tag) return Native.CallNextHookEx(_hook, nCode, wParam, lParam);
        var msg = (int)wParam;
        var down = msg is Native.WM_KEYDOWN or Native.WM_SYSKEYDOWN;
        var vk = (int)k.vkCode;

        // AltGr sends a fake Left Ctrl (scan code 0x21D) along with Right Alt: not a real Ctrl press.
        var fakeCtrl = vk == 0xA2 && k.scanCode == 0x21D;
        var mod = fakeCtrl ? ModBits.None : ModFor(k.vkCode);
        if (mod != ModBits.None) _held = down ? _held | (int)mod : _held & ~(int)mod;

        if (Suspended)
        {
            var swallow = RecorderSink?.Invoke(vk, down) ?? false;
            return swallow ? (IntPtr)1 : Native.CallNextHookEx(_hook, nCode, wParam, lParam);
        }

        if (down && vk == 0x56 && (Held & ModBits.Ctrl) != 0 && (k.flags & Native.LLKHF_INJECTED) == 0) OnUserPaste?.Invoke();

        var spec = _spec;
        if (spec.Key != 0)
        {
            // Modifiers + key (or a lone key): the key is the trigger; swallow it so it never types.
            if (vk == spec.Key)
            {
                if (down)
                {
                    if (_isDown) return (IntPtr)1;                       // auto-repeat
                    if (spec.ModsMatch(Held)) { SetDown(true); return (IntPtr)1; }
                }
                else if (_isDown) { SetDown(false); return (IntPtr)1; }
            }
        }
        else if (mod != ModBits.None)
        {
            // Modifiers only: down while exactly these modifiers are held (on the required side, if any).
            SetDown(Held != ModBits.None && spec.ModsMatch(Held));
            return Native.CallNextHookEx(_hook, nCode, wParam, lParam);
        }

        if (down && mod == ModBits.None && !fakeCtrl && OnKeyDown is { } f && f(vk)) return (IntPtr)1;
        return Native.CallNextHookEx(_hook, nCode, wParam, lParam);
    }
}
