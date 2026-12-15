using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Linq;
using System.Threading;

namespace Murmur;

/// All user settings, saved to <root>\settings.json shortly after every change.
public sealed class Prefs : INotifyPropertyChanged
{
    public static Prefs Shared { get; private set; } = new();

    public event PropertyChangedEventHandler? PropertyChanged;
    /// Any change at all (after PropertyChanged).
    public event Action<string>? Changed;

    bool Set<T>(ref T field, T value, [CallerMemberName] string name = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        Changed?.Invoke(name);
        ScheduleSave();
        return true;
    }

    string _engineID = "parakeet";
    public string EngineID { get => _engineID; set => Set(ref _engineID, value); }
    HotkeySpec _hotkey = HotkeySpec.LeftCtrlShift;
    public HotkeySpec Hotkey { get => _hotkey; set => Set(ref _hotkey, value); }
    bool _doubleTapLock = true;
    public bool DoubleTapLock { get => _doubleTapLock; set => Set(ref _doubleTapLock, value); }
    bool _warmMic = true;
    public bool WarmMic { get => _warmMic; set => Set(ref _warmMic, value); }
    string _inputDeviceID = "";
    public string InputDeviceID { get => _inputDeviceID; set => Set(ref _inputDeviceID, value); }
    int _preRollMs = 300;
    public int PreRollMs { get => _preRollMs; set => Set(ref _preRollMs, value); }
    int _tailMs = 60;
    public int TailMs { get => _tailMs; set => Set(ref _tailMs, value); }
    bool _chunking = true;
    public bool Chunking { get => _chunking; set => Set(ref _chunking, value); }
    string _language = "en";
    public string Language { get => _language; set => Set(ref _language, value); }
    bool _verbatim;
    public bool Verbatim { get => _verbatim; set => Set(ref _verbatim, value); }
    bool _removeFillers = true;
    public bool RemoveFillers { get => _removeFillers; set => Set(ref _removeFillers, value); }
    bool _fewerCommas = true;
    public bool FewerCommas { get => _fewerCommas; set => Set(ref _fewerCommas, value); }
    bool _numbersAsDigits = true;
    public bool NumbersAsDigits { get => _numbersAsDigits; set => Set(ref _numbersAsDigits, value); }
    bool _smartSpacing = true;
    public bool SmartSpacing { get => _smartSpacing; set => Set(ref _smartSpacing, value); }
    bool _spokenCommands = true;
    public bool SpokenCommands { get => _spokenCommands; set => Set(ref _spokenCommands, value); }
    InsertMethod _insertMethod = InsertMethod.Paste;
    public InsertMethod InsertMethod { get => _insertMethod; set => Set(ref _insertMethod, value); }
    bool _restoreClipboard = true;
    public bool RestoreClipboard { get => _restoreClipboard; set => Set(ref _restoreClipboard, value); }
    bool _sounds = true;
    public bool Sounds { get => _sounds; set => Set(ref _sounds, value); }
    bool _keepAllWarm;
    public bool KeepAllWarm { get => _keepAllWarm; set => Set(ref _keepAllWarm, value); }
    bool _saveAudio = true;
    public bool SaveAudio { get => _saveAudio; set => Set(ref _saveAudio, value); }
    bool _showPartial = true;
    public bool ShowPartial { get => _showPartial; set => Set(ref _showPartial, value); }
    bool _micSleeps = true;
    /// Close the warm microphone after 10 minutes without keyboard or mouse input, so Windows can sleep.
    public bool MicSleeps { get => _micSleeps; set => Set(ref _micSleeps, value); }
    string _vocabulary = "";
    public string Vocabulary { get => _vocabulary; set => Set(ref _vocabulary, value); }
    List<Snippet> _snippets = new()
    {
        new Snippet { Trigger = "my email signature", Text = "Thanks,\nSam" },
        new Snippet { Trigger = "meeting link", Text = "https://meet.example.com/your-room" },
    };
    public List<Snippet> Snippets { get => _snippets; set => Set(ref _snippets, value); }
    List<AppStyle> _appStyles = new()
    {
        new AppStyle { Exe = "slack.exe", AppName = "Slack", Style = WritingStyle.Casual },
        new AppStyle { Exe = "outlook.exe", AppName = "Outlook", Style = WritingStyle.Formal },
        new AppStyle { Exe = "windowsterminal.exe", AppName = "Windows Terminal", Style = WritingStyle.Raw },
        new AppStyle { Exe = "claude.exe", AppName = "Claude", Style = WritingStyle.Prompt },
    };

    /// Per-app styles Murmur ships with. Ones added in later versions reach existing installs once (see Load);
    /// removing one keeps it removed.
    static readonly AppStyle[] PreloadedAppStyles =
    {
        new AppStyle { Exe = "claude.exe", AppName = "Claude", Style = WritingStyle.Prompt },   // Claude desktop
    };
    List<string> _preloadedApps = new() { "claude.exe" };
    public List<string> PreloadedApps { get => _preloadedApps; set => Set(ref _preloadedApps, value); }
    public List<AppStyle> AppStyles { get => _appStyles; set => Set(ref _appStyles, value); }
    WritingStyle _defaultStyle = WritingStyle.Prompt;   // "Prompt engineer": plain cleanup until an AI key is added
    public WritingStyle DefaultStyle { get => _defaultStyle; set => Set(ref _defaultStyle, value); }
    bool _promptEnabled = true;
    public bool PromptEnabled { get => _promptEnabled; set => Set(ref _promptEnabled, value); }
    AIProvider _aiProvider = AIProvider.Gemini;
    public AIProvider AiProvider { get => _aiProvider; set => Set(ref _aiProvider, value); }
    string _geminiModel = "gemini-2.5-flash";
    public string GeminiModel { get => _geminiModel; set => Set(ref _geminiModel, value); }
    string _claudeModel = "claude-opus-5-5";
    public string ClaudeModel { get => _claudeModel; set => Set(ref _claudeModel, value); }
    string _promptInstructions = "";
    public string PromptInstructions { get => _promptInstructions; set => Set(ref _promptInstructions, value); }
    string _promptRules = "";
    public string PromptRules { get => _promptRules; set => Set(ref _promptRules, value); }
    int _typingWPM = 40;
    public int TypingWPM { get => _typingWPM; set => Set(ref _typingWPM, value); }
    bool _openHomeAtLaunch = true;
    public bool OpenHomeAtLaunch { get => _openHomeAtLaunch; set => Set(ref _openHomeAtLaunch, value); }
    bool _onboarded;
    public bool Onboarded { get => _onboarded; set => Set(ref _onboarded, value); }
    List<Replacement> _replacements = new()
    {
        new Replacement { From = "git hub", To = "GitHub" },
        new Replacement { From = "java script", To = "JavaScript" },
        new Replacement { From = "type script", To = "TypeScript" },
    };
    public List<Replacement> Replacements { get => _replacements; set => Set(ref _replacements, value); }

    [JsonIgnore]
    public string[] VocabularyWords
    {
        get
        {
            var list = new List<string>();
            foreach (var w in Vocabulary.Split(',')) { var t = w.Trim(); if (t.Length > 0) list.Add(t); }
            return list.ToArray();
        }
        set => Vocabulary = string.Join(", ", value);
    }

    // MARK: persistence

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    Timer? _saveTimer;
    [JsonIgnore] public bool Ephemeral { get; set; }

    void ScheduleSave()
    {
        if (Ephemeral) return;
        _saveTimer ??= new Timer(_ => SaveNow());
        _saveTimer.Change(250, Timeout.Infinite);
    }

    public void SaveNow()
    {
        if (Ephemeral) return;
        try
        {
            var tmp = Paths.Settings + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
            File.Move(tmp, Paths.Settings, true);
        }
        catch (Exception e) { Log.Write($"settings save failed: {e.Message}"); }
    }

    public static void Load()
    {
        try
        {
            if (File.Exists(Paths.Settings))
            {
                var p = JsonSerializer.Deserialize<Prefs>(File.ReadAllText(Paths.Settings), Json);
                if (p != null)
                {
                    // The Style page offers four defaults (Casual, Formal, Raw, Prompt engineer); the old default
                    // (Standard) moves to the new one, which cleans up the same way until an AI key is added.
                    if (p.DefaultStyle == WritingStyle.Standard) p.DefaultStyle = WritingStyle.Prompt;
                    // Settings saved before PreloadedApps existed deserialize to the initializer's list, which would
                    // skip the seeding below: treat a file without the key as having seen none.
                    if (!File.ReadAllText(Paths.Settings).Contains("\"PreloadedApps\"")) p.PreloadedApps = new();
                    foreach (var a in PreloadedAppStyles)
                    {
                        if (p.PreloadedApps.Contains(a.Exe, StringComparer.OrdinalIgnoreCase)) continue;
                        if (!p.AppStyles.Any(x => string.Equals(x.Exe, a.Exe, StringComparison.OrdinalIgnoreCase)))
                            p.AppStyles = p.AppStyles.Append(new AppStyle { Exe = a.Exe, AppName = a.AppName, Style = a.Style }).ToList();
                        p.PreloadedApps = p.PreloadedApps.Append(a.Exe).ToList();
                    }
                    Shared = p;
                    return;
                }
            }
        }
        catch (Exception e) { Log.Write($"settings unreadable ({e.Message}); using defaults"); }
        Shared = new Prefs();
    }

    /// A throwaway copy for tests: same values, never saved.
    public static Prefs Scratch()
    {
        var p = JsonSerializer.Deserialize<Prefs>(JsonSerializer.Serialize(Shared, Json), Json)!;
        p.Ephemeral = true;
        return p;
    }
}
