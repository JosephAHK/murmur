using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Serialization;

namespace Murmur;

public enum InsertMethod { Paste, Type }

public enum WritingStyle { Standard, Casual, Formal, Raw, Prompt }

public enum AIProvider { Gemini, Claude }

public static class StyleInfo
{
    public static readonly WritingStyle[] All = (WritingStyle[])Enum.GetValues(typeof(WritingStyle));

    public static string Label(this WritingStyle s) => s == WritingStyle.Prompt ? "Prompt engineer" : s.ToString();

    public static string Detail(this WritingStyle s) => s switch
    {
        WritingStyle.Standard => "Cleaned up, fitted to the cursor",
        WritingStyle.Casual => "lowercase start, no final period",
        WritingStyle.Formal => "Capitalized, always ends with punctuation",
        WritingStyle.Raw => "Exactly what the model wrote, for code and terminals",
        WritingStyle.Prompt => "Rewritten into an engineered prompt by Gemini or Claude (your key)",
        _ => "",
    };

    public static string Example(this WritingStyle s) => s switch
    {
        WritingStyle.Standard => "Sounds good, see you at two.",
        WritingStyle.Casual => "sounds good, see you at two",
        WritingStyle.Formal => "Sounds good. See you at two.",
        WritingStyle.Raw => "um sounds good see you at two",
        WritingStyle.Prompt => "Goal: … Requirements: … Done when: …",
        _ => "",
    };

    public static string Label(this AIProvider p) => p == AIProvider.Gemini ? "Google Gemini" : "Anthropic Claude";
    public static string KeyHint(this AIProvider p) => p == AIProvider.Gemini ? "AIza…" : "sk-ant-…";
    public static string KeyUrl(this AIProvider p) =>
        p == AIProvider.Gemini ? "https://aistudio.google.com/apikey" : "https://platform.claude.com/settings/keys";
}

public sealed class Snippet
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Trigger { get; set; } = "";
    public string Text { get; set; } = "";
}

public sealed class Replacement
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string From { get; set; } = "";
    public string To { get; set; } = "";
}

/// A per-app style. `Exe` is the lower-case process file name, e.g. "slack.exe".
public sealed class AppStyle
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Exe { get; set; } = "";
    public string AppName { get; set; } = "";
    public WritingStyle Style { get; set; }
}

/// Modifier keys, side-specific. A spec that wants "either side" sets both bits of the pair.
[Flags]
public enum ModBits
{
    None = 0,
    LCtrl = 1, RCtrl = 2, LShift = 4, RShift = 8, LAlt = 16, RAlt = 32, LWin = 64, RWin = 128,
    Ctrl = LCtrl | RCtrl, Shift = LShift | RShift, Alt = LAlt | RAlt, Win = LWin | RWin,
}

/// Any hold-to-talk shortcut: modifiers alone (Right Ctrl, Ctrl + Win), modifiers + a key (Ctrl + Space),
/// or one special key on its own (F13, Caps Lock).
public sealed record HotkeySpec(ModBits Mods, int Key = 0)
{
    public static readonly ModBits[] Groups = { ModBits.Ctrl, ModBits.Alt, ModBits.Shift, ModBits.Win };

    public static readonly HotkeySpec LeftCtrlShift = new(ModBits.LCtrl | ModBits.LShift);  // the default
    public static readonly HotkeySpec RightCtrl = new(ModBits.RCtrl);
    public static readonly HotkeySpec RightAlt = new(ModBits.RAlt);
    public static readonly HotkeySpec CtrlWin = new(ModBits.Ctrl | ModBits.Win);
    public static readonly HotkeySpec CtrlShift = new(ModBits.Ctrl | ModBits.Shift);
    public static readonly HotkeySpec CtrlSpace = new(ModBits.Ctrl, 0x20);
    public static readonly HotkeySpec CapsLock = new(ModBits.None, 0x14);

    public static readonly (string Name, HotkeySpec Spec)[] Presets =
    {
        ("Left Ctrl + Left Shift", LeftCtrlShift), ("Right Ctrl", RightCtrl), ("Right Alt", RightAlt), ("Ctrl + Win", CtrlWin),
        ("Ctrl + Shift", CtrlShift), ("Ctrl + Space", CtrlSpace), ("Caps Lock", CapsLock),
    };

    /// True when exactly the required modifiers are held (on the required side, where one is given).
    public bool ModsMatch(ModBits held)
    {
        foreach (var g in Groups)
        {
            var req = Mods & g;
            var h = held & g;
            if (req == ModBits.None) { if (h != ModBits.None) return false; }
            else if (req == g) { if (h == ModBits.None) return false; }
            else if ((h & req) == ModBits.None) return false;
        }
        return true;
    }

    public bool UsesAltOrWin => (Mods & (ModBits.Alt | ModBits.Win)) != 0;

    [JsonIgnore]
    public string[] DisplayKeys
    {
        get
        {
            var out_ = new List<string>();
            foreach (var g in new[] { ModBits.Ctrl, ModBits.Win, ModBits.Alt, ModBits.Shift })
            {
                var req = Mods & g;
                if (req == ModBits.None) continue;
                var name = g switch { ModBits.Ctrl => "Ctrl", ModBits.Win => "Win", ModBits.Alt => "Alt", _ => "Shift" };
                if (req == g) out_.Add(name);
                else out_.Add(((int)req & 0x55) != 0 ? "Left " + name : "Right " + name);
            }
            if (Key != 0) out_.Add(KeyName(Key));
            return out_.ToArray();
        }
    }

    [JsonIgnore] public string Label => string.Join(" + ", DisplayKeys);

    [JsonIgnore]
    public bool IsUsable
    {
        get
        {
            if (Key == 0) return Mods != ModBits.None;
            if (Mods != ModBits.None) return true;
            return IsSpecialKey(Key); // plain letters, digits, Space or Enter alone would stop you typing them
        }
    }

    public static bool IsSpecialKey(int vk) =>
        vk is >= 0x70 and <= 0x87      // F1–F24
        or 0x14 or 0x91 or 0x13        // Caps Lock, Scroll Lock, Pause
        or 0x2D or 0x5D or 0x2C        // Insert, Menu (Apps), Print Screen
        or >= 0xA6 and <= 0xB7;        // browser / media keys

    public static string KeyName(int vk)
    {
        if (vk is >= 0x70 and <= 0x87) return "F" + (vk - 0x6F);
        var special = vk switch
        {
            0x20 => "Space", 0x0D => "Enter", 0x09 => "Tab", 0x1B => "Esc", 0x08 => "Backspace", 0x2E => "Delete",
            0x2D => "Insert", 0x24 => "Home", 0x23 => "End", 0x21 => "Page Up", 0x22 => "Page Down",
            0x25 => "←", 0x26 => "↑", 0x27 => "→", 0x28 => "↓", 0x14 => "Caps Lock", 0x91 => "Scroll Lock",
            0x13 => "Pause", 0x5D => "Menu", 0x2C => "Print Screen", 0xC0 => "`",
            0xAD => "Mute", 0xAE => "Volume Down", 0xAF => "Volume Up", 0xB3 => "Play/Pause",
            _ => null,
        };
        if (special != null) return special;
        // Printable keys: ask the current keyboard layout what this key types.
        var ch = Native.MapVirtualKey((uint)vk, 2 /* MAPVK_VK_TO_CHAR */) & 0x7FFF;
        if (ch > 32) return char.ToUpperInvariant((char)ch).ToString();
        var sc = Native.MapVirtualKey((uint)vk, 0 /* MAPVK_VK_TO_VSC */);
        var sb = new StringBuilder(64);
        if (sc != 0 && Native.GetKeyNameText((int)(sc << 16), sb, 64) > 0) return sb.ToString();
        return $"Key {vk}";
    }
}
