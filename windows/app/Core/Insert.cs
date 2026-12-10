using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Murmur;

/// The app the dictation goes into: its exe ("slack.exe") and a friendly name ("Slack").
public sealed record ForegroundApp(IntPtr Hwnd, uint Pid, string Exe, string Name, string? Path = null)
{
    public static ForegroundApp? Current()
    {
        var hwnd = Native.GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return null;
        Native.GetWindowThreadProcessId(hwnd, out var pid);
        var path = ProcessPath(pid);
        // Store apps run inside ApplicationFrameHost: the real app is a child window's process.
        if (path != null && System.IO.Path.GetFileName(path).Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
        {
            uint child = 0;
            Native.EnumChildWindows(hwnd, (h, _) =>
            {
                Native.GetWindowThreadProcessId(h, out var cp);
                if (cp != pid) { child = cp; return false; }
                return true;
            }, IntPtr.Zero);
            if (child != 0) { pid = child; path = ProcessPath(child) ?? path; }
        }
        if (path == null) return new ForegroundApp(hwnd, pid, "", "Unknown");
        return new ForegroundApp(hwnd, pid, System.IO.Path.GetFileName(path).ToLowerInvariant(), FriendlyName(path), path);
    }

    static string? ProcessPath(uint pid)
    {
        var h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            var size = sb.Capacity;
            return Native.QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString() : null;
        }
        finally { Native.CloseHandle(h); }
    }

    static readonly Dictionary<string, string> NameCache = new(StringComparer.OrdinalIgnoreCase);

    public static string FriendlyName(string path)
    {
        lock (NameCache)
        {
            if (NameCache.TryGetValue(path, out var n)) return n;
            try
            {
                var v = FileVersionInfo.GetVersionInfo(path);
                n = !string.IsNullOrWhiteSpace(v.FileDescription) ? v.FileDescription!.Trim()
                    : !string.IsNullOrWhiteSpace(v.ProductName) ? v.ProductName!.Trim()
                    : System.IO.Path.GetFileNameWithoutExtension(path);
            }
            catch { n = System.IO.Path.GetFileNameWithoutExtension(path); }
            NameCache[path] = n;
            return n;
        }
    }
}

/// Reads the text around the cursor and puts text in, in whatever app has focus.
public static class TextInserter
{
    /// Text around the caret through UI Automation (works in Win32, WPF, UWP, Chromium and Electron apps).
    /// Runs off the UI thread with a time limit: a hung app must never hold up a dictation.
    public static CursorContext ReadContext(ForegroundApp? app, int timeoutMs = 300)
    {
        if (app != null && app.Pid == (uint)Environment.ProcessId) return OwnContext();
        var task = Task.Run(ReadContextUia);
        return task.Wait(timeoutMs) ? task.Result : CursorContext.Unknown;
    }

    static CursorContext ReadContextUia()
    {
        try
        {
            var el = AutomationElement.FocusedElement;
            if (el == null) return CursorContext.Unknown;
            if (!el.TryGetCurrentPattern(TextPattern.Pattern, out var pat)) return CursorContext.Unknown;
            var tp = (TextPattern)pat;
            var sels = tp.GetSelection();
            if (sels == null || sels.Length == 0) return CursorContext.Unknown;
            var sel = sels[0];

            var b = sel.Clone();
            b.MoveEndpointByRange(TextPatternRangeEndpoint.End, sel, TextPatternRangeEndpoint.Start);
            b.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, -3);
            var before = b.GetText(8);

            var a = sel.Clone();
            a.MoveEndpointByRange(TextPatternRangeEndpoint.Start, sel, TextPatternRangeEndpoint.End);
            a.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Character, 1);
            var after = a.GetText(4);

            before = before.Replace("\r\n", "\n").Replace('\r', '\n');
            after = after.Replace("\r\n", "\n").Replace('\r', '\n');
            if (before.Length > 3) before = before[^3..];
            if (after.Length > 1) after = after[..1];
            return new CursorContext(before, after);
        }
        catch { return CursorContext.Unknown; }
    }

    /// Murmur's own practice box: read the WPF text box directly.
    static CursorContext OwnContext()
    {
        return System.Windows.Application.Current.Dispatcher.Invoke(() =>
        {
            if (System.Windows.Input.Keyboard.FocusedElement is System.Windows.Controls.TextBox tb)
            {
                var i = tb.SelectionStart;
                var t = tb.Text.Replace("\r\n", "\n");
                i = Math.Min(i, t.Length);
                var b0 = Math.Max(0, i - 3);
                var end = Math.Min(t.Length, tb.SelectionStart + tb.SelectionLength);
                return new CursorContext(t.Substring(b0, i - b0), end < t.Length ? t.Substring(end, 1) : "");
            }
            return CursorContext.Unknown;
        });
    }

    public static void Insert(string text, InsertMethod method, bool restoreClipboard)
    {
        if (method == InsertMethod.Type) TypeText(text);
        else Paste(text, restoreClipboard);
    }

    static Native.INPUT Key(ushort vk, bool up, uint extra = 0)
    {
        var flags = up ? Native.KEYEVENTF_KEYUP : 0;
        flags |= extra;
        return new Native.INPUT
        {
            type = Native.INPUT_KEYBOARD,
            U = new Native.InputUnion { ki = new Native.KEYBDINPUT { wVk = vk, wScan = (ushort)Native.MapVirtualKey(vk, 0), dwFlags = flags, dwExtraInfo = HotkeyMonitor.Tag } },
        };
    }

    static void Send(params Native.INPUT[] inputs) => Native.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Native.INPUT>());

    // MARK: clipboard

    static HwndSource? _owner;
    static IntPtr Owner()
    {
        if (_owner == null)
        {
            var p = new HwndSourceParameters("MurmurClipboard") { ParentWindow = new IntPtr(-3) /* HWND_MESSAGE */, Width = 0, Height = 0 };
            _owner = new HwndSource(p);
        }
        return _owner.Handle;
    }

    static bool Open()
    {
        var owner = Owner();
        for (var i = 0; i < 20; i++)
        {
            if (Native.OpenClipboard(owner)) return true;
            Thread.Sleep(5);
        }
        return false;
    }

    // GDI handles can't be copied as memory; their memory twins (CF_DIB…) carry the same data.
    static readonly HashSet<uint> SkipFormats = new() { 2 /*BITMAP*/, 3 /*METAFILEPICT*/, 9 /*PALETTE*/, 14 /*ENHMETAFILE*/, 0x80 /*OWNERDISPLAY*/, 0x82 /*DSPBITMAP*/, 0x83, 0x8E };

    static List<(uint Format, byte[] Data)> Snapshot()
    {
        var saved = new List<(uint, byte[])>();
        uint f = 0;
        while ((f = Native.EnumClipboardFormats(f)) != 0)
        {
            if (SkipFormats.Contains(f)) continue;
            var h = Native.GetClipboardData(f);
            if (h == IntPtr.Zero) continue;
            var size = (long)(ulong)Native.GlobalSize(h);
            if (size <= 0 || size > 256L * 1024 * 1024) continue;
            var p = Native.GlobalLock(h);
            if (p == IntPtr.Zero) continue;
            try
            {
                var data = new byte[size];
                Marshal.Copy(p, data, 0, (int)size);
                saved.Add((f, data));
            }
            finally { Native.GlobalUnlock(h); }
        }
        return saved;
    }

    static void Put(uint format, byte[] data)
    {
        var h = Native.GlobalAlloc(Native.GMEM_MOVEABLE, (UIntPtr)Math.Max(1, data.Length));
        var p = Native.GlobalLock(h);
        Marshal.Copy(data, 0, p, data.Length);
        Native.GlobalUnlock(h);
        if (Native.SetClipboardData(format, h) == IntPtr.Zero) Native.GlobalFree(h);
    }

    static readonly uint ExcludeFromMonitor = Native.RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing");
    static readonly uint CanIncludeInHistory = Native.RegisterClipboardFormat("CanIncludeInClipboardHistory");
    static readonly uint CanUploadToCloud = Native.RegisterClipboardFormat("CanUploadToCloudClipboard");

    static Action? _pendingRestore;
    static uint _ourSequence;

    /// Puts the user's clipboard back right now (called when *they* press Ctrl+V), so a quick paste after
    /// dictating gets what they copied, not the words Murmur just typed.
    public static void RestoreNow()
    {
        var r = Interlocked.Exchange(ref _pendingRestore, null);
        r?.Invoke();
    }

    /// Must run on the UI thread (it owns the clipboard window).
    static void Paste(string text, bool restore)
    {
        RestoreNow();
        List<(uint, byte[])> saved = new();
        if (!Open()) { Log.Write("clipboard busy; typing instead"); TypeText(text); return; }
        try
        {
            if (restore) { try { saved = Snapshot(); } catch (Exception e) { Log.Write($"clipboard snapshot failed: {e.Message}"); } }
            Native.EmptyClipboard();
            Put(Native.CF_UNICODETEXT, Encoding.Unicode.GetBytes(text + "\0"));
            // Clipboard managers and Windows' own clipboard history skip it.
            Put(ExcludeFromMonitor, new byte[] { 0 });
            Put(CanIncludeInHistory, BitConverter.GetBytes(0));
            Put(CanUploadToCloud, BitConverter.GetBytes(0));
        }
        finally { Native.CloseClipboard(); }
        _ourSequence = Native.GetClipboardSequenceNumber();

        Send(Key(0x11, false), Key(0x56, false), Key(0x56, true), Key(0x11, true)); // Ctrl+V
        if (!restore) return;
        var mine = _ourSequence;
        void DoRestore()
        {
            if (Native.GetClipboardSequenceNumber() != mine) return;  // something else used the clipboard since
            if (!Open()) return;
            try
            {
                Native.EmptyClipboard();
                foreach (var (f, d) in saved) Put(f, d);
            }
            finally { Native.CloseClipboard(); }
        }
        var ui = System.Windows.Application.Current.Dispatcher;
        _pendingRestore = () => { if (ui.CheckAccess()) DoRestore(); else ui.Invoke(DoRestore); };
        var timer = new DispatcherTimer(DispatcherPriority.Background, ui) { Interval = TimeSpan.FromMilliseconds(600) };
        timer.Tick += (_, _) => { timer.Stop(); RestoreNow(); };
        timer.Start();
    }

    /// Types the text as Unicode keystrokes, for fields that block paste. Newlines become Shift+Enter,
    /// so chat apps don't send halfway through.
    static void TypeText(string text)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n');
        for (var li = 0; li < lines.Length; li++)
        {
            if (li > 0) Send(Key(0x10, false), Key(0x0D, false), Key(0x0D, true), Key(0x10, true));
            var line = lines[li];
            var batch = new List<Native.INPUT>();
            foreach (var ch in line)
            {
                foreach (var up in new[] { false, true })
                {
                    batch.Add(new Native.INPUT
                    {
                        type = Native.INPUT_KEYBOARD,
                        U = new Native.InputUnion { ki = new Native.KEYBDINPUT { wVk = 0, wScan = ch, dwFlags = Native.KEYEVENTF_UNICODE | (up ? Native.KEYEVENTF_KEYUP : 0), dwExtraInfo = HotkeyMonitor.Tag } },
                    });
                }
                if (batch.Count >= 64) { Send(batch.ToArray()); batch.Clear(); }
            }
            if (batch.Count > 0) Send(batch.ToArray());
        }
    }
}
