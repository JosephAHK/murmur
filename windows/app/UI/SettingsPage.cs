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
        Background = Brushes.White;   // an input: white with a hairline, like the text fields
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
        BorderThickness = new Thickness(_recording ? 1.5 : 1);
        BorderBrush = _recording ? Theme.B("Accent") : Theme.B("InputLine");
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

    public SettingsPage(Controller c, MainWindow w, string? tab = null) { _c = c; _w = w; if (tab != null) _tab = tab; Build(); }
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
            Setting("Numbers as digits", "“October twenty eighth” → “October 28th”, “twenty five percent” → “25%”.", Switch(nameof(Prefs.NumbersAsDigits))),
            Setting("Spoken line breaks", "Say “new line” or “new paragraph”.", Switch(nameof(Prefs.SpokenCommands))),
            Setting("Verbatim", "Keep every word as spoken, fillers and all.", Switch(nameof(Prefs.Verbatim)))));
        var more = Kit.Row(4, Link("Dictionary", () => _w.Navigate(NavPage.Dictionary)), Link("Snippets", () => _w.Navigate(NavPage.Snippets)), Link("Styles per app", () => _w.Navigate(NavPage.Style)));
        body.Children.Add(more);
    }

    // Last key-test result, kept across rebuilds of the tab.
    (int Kind, string Text) _aiStatus;  // 0 idle, 1 testing, 2 ok, 3 failed

    /// A titled card with free-form content, like the Mac's SettingsCard.
    static StackPanel Card(string title, UIElement content)
    {
        var outer = new StackPanel { Margin = new Thickness(0, 0, 0, 22) };
        var t = T(title, size: 12.5, weight: FontWeights.SemiBold, color: Theme.B("Sub"));
        t.Margin = new Thickness(4, 0, 0, 8);
        outer.Children.Add(t);
        outer.Children.Add(new Border { BorderBrush = Theme.B("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Background = Brushes.White, Child = content });
        return outer;
    }

    void Ai(StackPanel body)
    {
        var p = _c.Prefs;
        var ai = AIRewriter.Shared;
        var prov = p.AiProvider;
        var name = prov == AIProvider.Gemini ? "Gemini" : "Claude";

        // Card 1: provider, key, model.
        var c1 = new StackPanel { Margin = new Thickness(20) };
        c1.Children.Add(T("Apps set to the Prompt style send your words to the provider below and get back an engineered prompt. Everything else stays on this PC. Off until you add a key.", "Meta", size: 12.5));

        var seg = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (AIProvider x in Enum.GetValues(typeof(AIProvider)))
        {
            var label = Kit.Row(6, T(x.Label(), size: 13));
            if (ai.HasKey(x)) label.Children.Add(Icon("\uE73E", 10, Theme.B("Good")));
            var rb = new RadioButton { Style = Theme.S("TabButton"), Content = label, GroupName = "aiProvider", IsChecked = x == prov };
            var px = x;
            rb.Checked += (_, _) => { if (p.AiProvider != px) { p.AiProvider = px; _aiStatus = default; Build(); } };
            seg.Children.Add(rb);
        }
        c1.Children.Add(new Border { Background = Kit.Well, CornerRadius = new CornerRadius(19), Padding = new Thickness(4), HorizontalAlignment = HorizontalAlignment.Left, Child = seg, Margin = new Thickness(0, 14, 0, 14) });

        void Test(string key)
        {
            if (key.Length == 0) return;
            _aiStatus = (1, "Checking the key…");
            Build();
            Dispatcher(async () =>
            {
                try
                {
                    if (prov == AIProvider.Gemini) { p.GeminiModel = await ai.DetectGeminiModel(key); ai.SetKey(prov, key); _aiStatus = (2, $"Works. Using {p.GeminiModel}."); }
                    else { await ai.TestClaude(key); ai.SetKey(prov, key); _aiStatus = (2, $"Works. Using {p.ClaudeModel}."); }
                }
                catch (Exception e) { _aiStatus = (3, "That key didn't work: " + e.Message); }
                Build();
            });
        }

        if (ai.HasKey(prov))
        {
            var row = new DockPanel { LastChildFill = true };
            var buttons = Kit.Row(8, Btn("Test", () => Test(ai.Key(prov) ?? "")), Btn("Remove", () => { ai.SetKey(prov, null); _aiStatus = default; Build(); }));
            DockPanel.SetDock(buttons, Dock.Right);
            row.Children.Add(buttons);
            row.Children.Add(Kit.Row(10, Icon("\uE8D7", 14, Theme.B("Good")), T("Key saved in Windows Credential Manager", size: 13.5)));
            c1.Children.Add(new Border { Background = Kit.Well, CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 9, 12, 9), Child = row });
        }
        else
        {
            var key = new PasswordBox { FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 13, Height = 36, Padding = new Thickness(12, 0, 12, 0) };
            var hint = T($"Paste your {name} API key ({prov.KeyHint()})", size: 13, color: Theme.B("Faint"));
            hint.IsHitTestVisible = false;
            hint.VerticalAlignment = VerticalAlignment.Center;
            hint.Margin = new Thickness(14, 0, 0, 0);
            var save = Btn("Save & test", () => Test(key.Password.Trim()), accent: true);
            save.Height = 36;
            save.IsEnabled = false;
            key.PasswordChanged += (_, _) => { hint.Visibility = key.Password.Length == 0 ? Visibility.Visible : Visibility.Collapsed; save.IsEnabled = key.Password.Trim().Length > 0; };
            key.KeyDown += (_, e) => { if (e.Key == Key.Enter) Test(key.Password.Trim()); };
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.Children.Add(key);
            g.Children.Add(hint);
            save.Margin = new Thickness(10, 0, 0, 0);
            Grid.SetColumn(save, 1);
            g.Children.Add(save);
            c1.Children.Add(g);
            var get = Link($"Get a {name} API key  ↗", () => Open(prov.KeyUrl()));
            get.HorizontalAlignment = HorizontalAlignment.Left;
            get.Margin = new Thickness(-6, 10, 0, 0);
            c1.Children.Add(get);
        }

        if (_aiStatus.Kind != 0)
        {
            var (glyph, color) = _aiStatus.Kind switch { 2 => ("\uE73E", Theme.B("Good")), 3 => ("\uE7BA", (Brush)new SolidColorBrush(Color.FromRgb(0xEA, 0x86, 0x0C))), _ => ("\uE895", Theme.B("Sub")) };
            var st = Kit.Row(8, Icon(glyph, 12, color), T(_aiStatus.Text, size: 12.5, color: color, wrap: true));
            st.Margin = new Thickness(0, 12, 0, 0);
            c1.Children.Add(st);
        }

        UIElement model = prov == AIProvider.Gemini
            ? T(p.GeminiModel, size: 13, color: Theme.B("Sub"))
            : Combo(new[] { ("Claude Opus 5.5 (best)", "claude-opus-5-5"), ("Claude Sonnet 5.5", "claude-sonnet-5-5"), ("Claude Haiku 5.5 (fastest)", "claude-haiku-5-5") },
                    () => p.ClaudeModel, v => p.ClaudeModel = v);
        if (model is TextBlock mt) mt.FontFamily = new FontFamily("Cascadia Mono, Consolas");
        var modelRow = PageBits.TwoCol(T("Model", size: 14), model);
        modelRow.Margin = new Thickness(0, 14, 0, 0);
        c1.Children.Add(modelRow);
        body.Children.Add(Card("Prompt rewriting", c1));

        // Card 2: where it's used.
        var c2 = new StackPanel();
        var toggle = Setting("Prompt rewriting", "Turn off to type plain text everywhere. For one dictation, start with “plain”, or press Esc while it's writing.", Switch(nameof(Prefs.PromptEnabled)));
        toggle.Margin = new Thickness(20, 12, 20, 12);
        c2.Children.Add(toggle);
        foreach (var a in p.AppStyles.Where(x => x.Style == WritingStyle.Prompt).ToList())
        {
            c2.Children.Add(new Border { Height = 1, Background = Theme.B("Line"), Margin = new Thickness(20, 0, 0, 0) });
            var path = _c.History.Entries.FirstOrDefault(e => string.Equals(e.Exe, a.Exe, StringComparison.OrdinalIgnoreCase) && e.AppPath != null)?.AppPath;
            var icon = AppIcons.For(path, a.AppName, 24);
            icon.VerticalAlignment = VerticalAlignment.Center;
            var app = a;
            var rm = IconBtn("\uE738", $"Stop rewriting in {a.AppName}", () => { p.AppStyles = p.AppStyles.Where(x => x.Id != app.Id).ToList(); Build(); }, 12);
            var r = PageBits.TwoCol(Kit.Row(12, icon, T(a.AppName, size: 14)), rm);
            r.Margin = new Thickness(20, 9, 16, 9);
            c2.Children.Add(r);
        }
        c2.Children.Add(new Border { Height = 1, Background = Theme.B("Line"), Margin = new Thickness(20, 0, 0, 0) });
        var addApp = MenuLink("Add an app", caret: false);
        var menu = new ContextMenu();
        foreach (var (exe, nm) in PromptCandidates())
        {
            var mi = new MenuItem { Header = nm };
            mi.Click += (_, _) =>
            {
                p.AppStyles = p.AppStyles.Where(x => !x.Exe.Equals(exe, StringComparison.OrdinalIgnoreCase))
                                         .Append(new AppStyle { Exe = exe, AppName = nm, Style = WritingStyle.Prompt }).ToList();
                Build();
            };
            menu.Items.Add(mi);
        }
        if (menu.Items.Count == 0) menu.Items.Add(new MenuItem { Header = "Dictate into an app first, or open it", IsEnabled = false });
        addApp.Click += (_, _) => { menu.PlacementTarget = addApp; menu.IsOpen = true; };
        var anyApps = p.AppStyles.Any(x => x.Style == WritingStyle.Prompt);
        var foot = PageBits.TwoCol(addApp, T(anyApps ? "Short replies under six words are typed as-is" : "No apps yet", size: 12, color: Theme.B("Faint")));
        foot.Margin = new Thickness(14, 8, 20, 8);
        c2.Children.Add(foot);
        body.Children.Add(Card("Where it's used", c2));

        // Card 3: standing rules.
        var rules = new TextBox { Text = p.PromptRules, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 110, VerticalContentAlignment = VerticalAlignment.Top, Padding = new Thickness(8) };
        rules.TextChanged += (_, _) => p.PromptRules = rules.Text;
        var c3 = Col(8, T("Standing instructions folded into every prompt, like how ambitious to be or how to verify.", "Meta", size: 12.5), rules);
        c3.Margin = new Thickness(20);
        body.Children.Add(Card("Always include", c3));

        // Card 4: the rewrite instructions themselves, shown in full.
        var instr = new TextBox
        {
            Text = p.PromptInstructions.Length == 0 ? AIRewriter.DefaultInstructions : p.PromptInstructions, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            Height = 220, VerticalContentAlignment = VerticalAlignment.Top, Padding = new Thickness(8), FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        var reset = Link("Reset", () => { p.PromptInstructions = ""; Build(); });
        reset.Visibility = p.PromptInstructions.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        instr.TextChanged += (_, _) =>
        {
            p.PromptInstructions = instr.Text == AIRewriter.DefaultInstructions ? "" : instr.Text;
            reset.Visibility = p.PromptInstructions.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        };
        var c4 = Col(8, PageBits.TwoCol(T("How the rewrite is done. Leave it as is unless you want a different shape.", "Meta", size: 12.5), reset), instr);
        c4.Margin = new Thickness(20);
        body.Children.Add(Card("Rewrite instructions", c4));
    }

    static void Dispatcher(Func<System.Threading.Tasks.Task> f) => _ = f();

    /// Apps you've dictated into, then apps with a window open now, minus ones already rewritten.
    List<(string Exe, string Name)> PromptCandidates()
    {
        var seen = new HashSet<string>(_c.Prefs.AppStyles.Where(a => a.Style == WritingStyle.Prompt).Select(a => a.Exe), StringComparer.OrdinalIgnoreCase)
            { "murmur.exe", "explorer.exe", "applicationframehost.exe" };
        var list = new List<(string, string)>();
        foreach (var e in _c.History.Entries)
            if (e.Exe is { Length: > 0 } x && seen.Add(x)) list.Add((x, e.AppName ?? x));
        foreach (var pr in System.Diagnostics.Process.GetProcesses())
            using (pr)
            {
                try
                {
                    if (pr.MainWindowHandle == IntPtr.Zero || string.IsNullOrEmpty(pr.MainWindowTitle)) continue;
                    var path = pr.MainModule?.FileName;
                    if (path == null) continue;
                    var exe = System.IO.Path.GetFileName(path).ToLowerInvariant();
                    if (seen.Add(exe)) list.Add((exe, ForegroundApp.FriendlyName(path)));
                }
                catch { }
            }
        return list.OrderBy(x => x.Item2, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    static void Open(string url)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }
}
