using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static Murmur.Kit;

namespace Murmur;

/// Click, then press any shortcut: modifiers alone (Right Ctrl, Ctrl + Win), modifiers + key (Ctrl + Space) or one
/// special key (F13). A single modifier is tied to its side; combinations take either side.
public sealed class HotkeyRecorder : Border
{
    readonly Controller _c;
    readonly StackPanel _content = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    bool _recording;
    ModBits _peak;
    int _key;
    string? _hint;
    public event Action? Changed;

    public HotkeyRecorder(Controller c)
    {
        _c = c;
        Width = 240; Height = 32;
        CornerRadius = new CornerRadius(7);
        Background = Kit.Well;
        Cursor = Cursors.Hand;
        Child = new Grid { Children = { _content } };
        _content.HorizontalAlignment = HorizontalAlignment.Center;
        MouseLeftButtonUp += (_, _) => { if (!_recording) Begin(); };
        Unloaded += (_, _) => Stop();
        Render();
    }

    void Render()
    {
        _content.Children.Clear();
        BorderThickness = new Thickness(_recording ? 1.5 : 0);
        BorderBrush = Theme.B("Accent");
        if (_recording)
        {
            var live = _peak != ModBits.None ? new HotkeySpec(Normalize(_peak)) : null;
            if (live != null) _content.Children.Add(KeyCaps(live, small: true));
            _content.Children.Add(T(_hint ?? (live == null ? "Press a shortcut" : ""), size: 12.5, weight: FontWeights.Medium, color: Theme.B("Accent")));
        }
        else _content.Children.Add(KeyCaps(_c.Prefs.Hotkey, small: true));
    }

    void Begin()
    {
        _recording = true;
        _peak = ModBits.None;
        _key = 0;
        _hint = null;
        _c.Hotkey.RecorderSink = Sink;
        _c.Hotkey.Suspended = true;  // your current shortcut is paused while you record a new one
        Render();
        Window.GetWindow(this)!.Deactivated += OnDeactivated;
    }

    void OnDeactivated(object? s, EventArgs e) => Stop();

    void Stop()
    {
        if (!_recording) return;
        _recording = false;
        _c.Hotkey.Suspended = false;
        _c.Hotkey.RecorderSink = null;
        if (Window.GetWindow(this) is { } w) w.Deactivated -= OnDeactivated;
        Render();
    }

    /// A single modifier stays side-specific; several modifiers accept either side.
    static ModBits Normalize(ModBits m)
    {
        var groups = HotkeySpec.Groups.Count(g => (m & g) != 0);
        if (groups <= 1) return m;
        var outp = ModBits.None;
        foreach (var g in HotkeySpec.Groups) if ((m & g) != 0) outp |= g;
        return outp;
    }

    static bool IsModifierVk(int vk) => vk is 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5 or 0x5B or 0x5C or 0x10 or 0x11 or 0x12;

    /// Hook thread: returns true to swallow (so the keys don't type into anything).
    bool Sink(int vk, bool down)
    {
        var held = _c.Hotkey.Held;
        Dispatcher.BeginInvoke(() =>
        {
            if (!_recording) return;
            if (IsModifierVk(vk))
            {
                if (down)
                {
                    if (HotkeySpec.Groups.Count(g => (held & g) != 0) >= HotkeySpec.Groups.Count(g => (_peak & g) != 0)) _peak = held;
                    _hint = null;
                }
                else if (held == ModBits.None && _key == 0 && _peak != ModBits.None)
                {
                    Finish(new HotkeySpec(Normalize(_peak)));
                    return;
                }
                Render();
                return;
            }
            if (down)
            {
                if (vk == 0x1B && held == ModBits.None) { Stop(); return; }  // Esc alone cancels
                _key = vk;
                _peak = held;
            }
            else if (vk == _key)
            {
                Finish(new HotkeySpec(Normalize(_peak), _key));
            }
        });
        return !IsModifierVk(vk);
    }

    void Finish(HotkeySpec spec)
    {
        if (!spec.IsUsable)
        {
            _hint = "Pick a key that doesn't type";
            _peak = ModBits.None;
            _key = 0;
            Render();
            return;
        }
        _c.Prefs.Hotkey = spec;
        Log.Write($"hotkey set to {spec.Label}");
        Stop();
        Changed?.Invoke();
    }
}

public sealed class SettingsPage : IPage
{
    readonly Controller _c;
    readonly MainWindow _w;
    readonly ContentControl _root = new();
    string _tab = "General";
    public UIElement View => _root;

    public SettingsPage(Controller c, MainWindow w) { _c = c; _w = w; Build(); }
    public void Detach() { }

    void Build()
    {
        var tabs = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var name in new[] { "General", "Microphone", "Writing", "AI" })
        {
            var rb = new RadioButton { Style = Theme.S("TabButton"), Content = name, GroupName = "settingsTabs", IsChecked = name == _tab };
            var n = name;
            rb.Checked += (_, _) => { if (_tab != n) { _tab = n; Build(); } };
            tabs.Children.Add(rb);
        }
        var seg = new Border { Background = new SolidColorBrush(Color.FromRgb(0xEE, 0xEE, 0xEE)), CornerRadius = new CornerRadius(19), Padding = new Thickness(3), HorizontalAlignment = HorizontalAlignment.Left, Child = tabs, Margin = new Thickness(0, 0, 0, 26) };
        var body = new StackPanel();
        body.Children.Add(seg);
        switch (_tab)
        {
            case "General": General(body); break;
            case "Microphone": Microphone(body); break;
            case "Writing": Writing(body); break;
            default: Ai(body); break;
        }
        var page = Page("Settings", null, body);
        _root.Content = page;
    }

    static readonly (string, string)[] Languages =
    {
        ("English", "en"), ("Detect automatically", "auto"), ("Arabic", "ar"), ("Chinese", "zh"), ("Dutch", "nl"), ("French", "fr"),
        ("German", "de"), ("Greek", "el"), ("Italian", "it"), ("Japanese", "ja"), ("Korean", "ko"), ("Polish", "pl"),
        ("Portuguese", "pt"), ("Spanish", "es"), ("Vietnamese", "vi"), ("Hindi (Whisper)", "hi"), ("Russian (Whisper)", "ru"),
        ("Turkish (Whisper)", "tr"), ("Ukrainian (Whisper)", "uk"), ("Swedish (Whisper)", "sv"),
    };

    void General(StackPanel body)
    {
        var p = _c.Prefs;
        var rec = new HotkeyRecorder(_c);
        var presets = Combo(new[] { ("Presets…", (HotkeySpec?)null) }.Concat(HotkeySpec.Presets.Select(x => (x.Name, (HotkeySpec?)x.Spec))),
                            () => null, v => { if (v != null) { p.Hotkey = v; Build(); } }, 130);
        presets.MinWidth = 130;
        presets.Margin = new Thickness(8, 0, 0, 0);
        body.Children.Add(Group("Dictation",
            Setting("Hold to talk", "Click and press any shortcut: keys like Ctrl + Win held together, Ctrl + Space, or F13.", Row(0, rec, presets)),
            Setting("Double-tap for hands-free", "Tap once, then press again to keep talking with your hands free.", Switch(nameof(Prefs.DoubleTapLock))),
            Setting("Model", null, Combo(EngineSpec.All.Select(e => (e.Name, e.Id)), () => p.EngineID, v => p.EngineID = v)),
            Setting("Language", p.EngineID == "parakeet" ? "Parakeet is English-only; pick Cohere or Whisper for other languages." : null,
                    Combo(Languages.Select(l => (l.Item1, l.Item2)), () => p.Language, v => { p.Language = v; Build(); }))));
        body.Children.Add(Group("Typing it out",
            Setting("How text goes in", p.InsertMethod == InsertMethod.Type ? "For fields that block paste. Line breaks become Shift+Enter." : null,
                    Combo(new[] { ("Paste", InsertMethod.Paste), ("Type keystrokes", InsertMethod.Type) }, () => p.InsertMethod, v => { p.InsertMethod = v; Build(); })),
            Setting("Put my clipboard back after pasting", null, Switch(nameof(Prefs.RestoreClipboard))),
            Setting("Show words as I talk", null, Switch(nameof(Prefs.ShowPartial))),
            Setting("Sounds", "A soft tap when recording starts and a pop when it stops.", Row(10, Link("Preview", Sounds.Preview), Switch(nameof(Prefs.Sounds))))));
        var wpm = Combo(new[] { 25, 30, 35, 40, 50, 60, 70, 80, 100 }.Select(v => ($"{v} words per minute", v)), () => p.TypingWPM, v => p.TypingWPM = v, 200);
        body.Children.Add(Group("Startup",
            Setting("Open at login", null, Switch(() => _c.LaunchAtLogin, v => _c.LaunchAtLogin = v)),
            Setting("Show the window when Murmur starts", null, Switch(nameof(Prefs.OpenHomeAtLaunch))),
            Setting("My typing speed", "Used for “saved vs typing” on Home.", wpm)));
        var welcome = Link("Show the welcome window again", () => Shell.Current.ShowWelcome());
        welcome.HorizontalAlignment = HorizontalAlignment.Left;
        body.Children.Add(welcome);
    }

    void Microphone(StackPanel body)
    {
        var p = _c.Prefs;
        var devices = AudioCapture.Inputs();
        var items = new List<(string, string)> { ($"System default ({AudioCapture.DefaultInputName()})", "") };
        items.AddRange(devices.Select(d => (d.Name, d.Id)));
        var status = _c.Audio.AccessDenied ? "Windows is blocking the microphone."
            : _c.Audio.IsRunning ? $"Listening on {_c.Audio.ActiveDeviceName}." : "The microphone is closed until you press your shortcut.";
        var mic = Combo(items, () => p.InputDeviceID, v => p.InputDeviceID = v, 280);
        UIElement statusCtl = _c.Audio.AccessDenied ? Btn("Open privacy settings", Controller.OpenMicPrivacySettings) : new TextBlock();
        body.Children.Add(Group("Microphone",
            Setting("Microphone", status + " Pick the built-in mic if your headset sounds bad while Murmur runs.", mic),
            Setting("Keep the microphone ready", "Zero wake-up delay. Windows shows the microphone-in-use icon.", Switch(nameof(Prefs.WarmMic))),
            Setting("Close it when I'm away", "After 10 minutes without keyboard or mouse input, so your PC can sleep. Opens again on the next keypress.", Switch(nameof(Prefs.MicSleeps)))));
        if (_c.Audio.AccessDenied) body.Children.Insert(1, Group(null, Setting("Microphone access", "Turn on “Let desktop apps access your microphone”.", statusCtl)));
        body.Children.Add(Group("Timing",
            Setting("Audio before press", "So the first word is never cut off.", Combo(new[] { 0, 150, 300, 500, 800 }.Select(v => ($"{v} ms", v)), () => p.PreRollMs, v => p.PreRollMs = v, 140)),
            Setting("Audio after release", "So the last word is never cut off.", Combo(new[] { 0, 60, 150, 300 }.Select(v => ($"{v} ms", v)), () => p.TailMs, v => p.TailMs = v, 140)),
            Setting("Transcribe while I'm still talking", "Long dictations come back as fast as a sentence.", Switch(nameof(Prefs.Chunking)))));
        body.Children.Add(Group("History",
            Setting("Keep recordings in History", "Needed for replay and benchmarks. Stays on this PC.", Switch(nameof(Prefs.SaveAudio))),
            Setting("Clear history", $"{_c.History.Entries.Count} dictations.", Btn("Clear…", () =>
            {
                if (MessageBox.Show("Delete every dictation and its recording? This can't be undone.", "Clear history", MessageBoxButton.OKCancel, MessageBoxImage.Warning) == MessageBoxResult.OK)
                { _c.History.Clear(); Build(); }
            }))));
    }

    void Writing(StackPanel body)
    {
        body.Children.Add(Group("Cleanup",
            Setting("Fit to cursor", "Adds a space after a word, and capitalizes only at the start of a sentence.", Switch(nameof(Prefs.SmartSpacing))),
            Setting("Remove “um” and “uh”", null, Switch(nameof(Prefs.RemoveFillers))),
            Setting("Fewer commas", "Drops the commas a model adds for pauses (“Okay, so, …”). Lists keep theirs.", Switch(nameof(Prefs.FewerCommas))),
            Setting("Spoken line breaks", "Say “new line” or “new paragraph”.", Switch(nameof(Prefs.SpokenCommands))),
            Setting("Verbatim", "Keep every word as spoken, fillers and all.", Switch(nameof(Prefs.Verbatim)))));
        var more = Kit.Row(4, Link("Dictionary", () => _w.Navigate(NavPage.Dictionary)), Link("Snippets", () => _w.Navigate(NavPage.Snippets)), Link("Styles per app", () => _w.Navigate(NavPage.Style)));
        body.Children.Add(more);
    }

    void Ai(StackPanel body)
    {
        var p = _c.Prefs;
        var ai = AIRewriter.Shared;
        var intro = T("Optional. Apps you set to the Prompt style (like your terminal) get your words rewritten into an engineered prompt by Gemini or Claude, with your own key. Everything else stays on this PC.", "Meta");
        intro.Margin = new Thickness(4, 0, 0, 18);
        body.Children.Add(intro);
        var key = new PasswordBox { Width = 260 };
        var status = T(ai.HasKey(p.AiProvider) ? "Key saved in Windows Credential Manager." : "No key yet.", "Meta");
        var save = Btn("Save & test", async () =>
        {
            var k = key.Password.Trim();
            if (k.Length == 0) return;
            status.Text = "Checking…";
            try
            {
                if (p.AiProvider == AIProvider.Gemini) p.GeminiModel = await ai.DetectGeminiModel(k);
                else await ai.TestClaude(k);
                ai.SetKey(p.AiProvider, k);
                key.Clear();
                status.Text = p.AiProvider == AIProvider.Gemini ? $"Works. Using {p.GeminiModel}." : "Works. Key saved.";
                status.Foreground = Theme.B("Good");
            }
            catch (Exception e) { status.Text = "That key didn't work: " + e.Message; status.Foreground = Theme.B("Bad"); }
        });
        var keyRow = Kit.Row(8, key, save);
        if (ai.HasKey(p.AiProvider)) keyRow.Children.Add(Link("Remove", () => { ai.SetKey(p.AiProvider, null); Build(); }));
        var model = Field(p.AiProvider == AIProvider.Gemini ? p.GeminiModel : p.ClaudeModel,
                          v => { if (p.AiProvider == AIProvider.Gemini) p.GeminiModel = v.Trim(); else p.ClaudeModel = v.Trim(); }, width: 240);
        body.Children.Add(Group("Prompt rewriting",
            Setting("Use the Prompt style", "Off: Prompt-style apps get the plain words.", Switch(nameof(Prefs.PromptEnabled))),
            Setting("Provider", null, Combo(new[] { (AIProvider.Gemini.Label(), AIProvider.Gemini), (AIProvider.Claude.Label(), AIProvider.Claude) }, () => p.AiProvider, v => { p.AiProvider = v; Build(); })),
            Setting("API key", null, Col(6, keyRow, status, Link("Get a key", () => Open(p.AiProvider.KeyUrl())))),
            Setting("Model", null, model)));
        var instr = Field(p.PromptInstructions, v => p.PromptInstructions = v, null, multiline: true);
        instr.Height = 150;
        if (p.PromptInstructions.Length == 0) Placeholder(instr, "Default: rewrite into a structured prompt, keeping every detail.");
        var rules = Field(p.PromptRules, v => p.PromptRules = v, "e.g. Always run the tests before saying it's done.", multiline: true);
        rules.Height = 90;
        body.Children.Add(Group("Instructions",
            Col(8, T("How to rewrite", weight: FontWeights.Medium), instr),
            Col(8, T("Standing rules, added to every prompt", weight: FontWeights.Medium), rules)));
        var tip = T("Say “plain …” at the start to skip the rewrite once, or press Esc while it's writing to type your words as spoken.", "Meta");
        tip.Margin = new Thickness(4, 0, 0, 0);
        body.Children.Add(tip);
    }

    static void Open(string url)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }
}
