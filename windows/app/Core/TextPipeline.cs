using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Murmur;

/// Text around the cursor in the focused field (nil = unknown).
public readonly record struct CursorContext(string? Before, string? After)
{
    public static readonly CursorContext Unknown = new(null, null);
}

/// Turns raw engine output into what gets inserted. A direct port of the macOS TextPipeline.
public static class TextPipeline
{
    const RegexOptions Ci = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled;

    public static string Normalize(string s)
    {
        var sb = new StringBuilder(s.Length);
        var parts = new List<string>();
        foreach (var ch in s.ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(ch)) sb.Append(ch);
            else if (sb.Length > 0) { parts.Add(sb.ToString()); sb.Clear(); }
        }
        if (sb.Length > 0) parts.Add(sb.ToString());
        return string.Join(" ", parts);
    }

    /// A whole utterance that is a snippet trigger ("meeting link", "insert meeting link") becomes the snippet.
    public static Snippet? SnippetFor(string raw, IEnumerable<Snippet> snippets)
    {
        var n = Normalize(raw);
        if (n.Length == 0) return null;
        return snippets.FirstOrDefault(s =>
        {
            var t = Normalize(s.Trigger);
            return t.Length > 0 && (n == t || n == "insert " + t || n == "snippet " + t);
        });
    }

    public static WritingStyle StyleFor(string? exe, Prefs prefs)
    {
        if (exe == null) return prefs.DefaultStyle;
        return prefs.AppStyles.FirstOrDefault(a => string.Equals(a.Exe, exe, StringComparison.OrdinalIgnoreCase))?.Style
               ?? prefs.DefaultStyle;
    }

    const string NoSpaceAfter = "([{\"'“‘/@#";

    public static string Process(string raw, Prefs prefs, CursorContext context, string? exe = null)
    {
        var t = raw.Trim();
        if (t.Length == 0) return t;
        if (SnippetFor(t, prefs.Snippets) is { } s)
        {
            var output = s.Text;
            if (prefs.SmartSpacing && context.Before is { Length: > 0 } b && !char.IsWhiteSpace(b[^1]) && !NoSpaceAfter.Contains(b[^1]))
                output = " " + output;
            return output;
        }
        var style = StyleFor(exe, prefs);
        if (style == WritingStyle.Raw) return t;
        if (prefs.SpokenCommands) t = SpokenCommands(t);
        if (prefs.RemoveFillers && !prefs.Verbatim) t = RemoveFillers(t);
        if (prefs.FewerCommas && !prefs.Verbatim) t = FewerCommas(t);
        if (prefs.NumbersAsDigits && !prefs.Verbatim) t = Numbers.ToDigits(t);
        t = ApplyReplacements(t, prefs.Replacements);
        t = Tidy(t);
        var protectedWords = new HashSet<string>(prefs.Replacements.Select(r => r.To).Concat(prefs.VocabularyWords));
        t = ApplyStyle(t, style, protectedWords);
        if (prefs.SmartSpacing) t = FitToCursor(t, context, protectedWords);
        return t;
    }

    static string FirstWord(string t)
    {
        var i = 0;
        while (i < t.Length && !char.IsWhiteSpace(t[i]) && ",.!?;:".IndexOf(t[i]) < 0) i++;
        return t.Substring(0, i);
    }

    static string LowerFirst(string t) => t.Length == 0 ? t : char.ToLowerInvariant(t[0]) + t.Substring(1);
    static string UpperFirst(string t) => t.Length == 0 ? t : char.ToUpperInvariant(t[0]) + t.Substring(1);

    public static string ApplyStyle(string s, WritingStyle style, ISet<string> protectedWords)
    {
        var t = s;
        switch (style)
        {
            case WritingStyle.Casual:
            {
                var first = FirstWord(t);
                if (t.Length > 0 && char.IsUpper(t[0]) && !PronounI.Contains(first)
                    && !first.Skip(1).Any(char.IsUpper) && !protectedWords.Contains(first))
                    t = LowerFirst(t);
                if (t.EndsWith('.') && !t.EndsWith("..")) t = t[..^1];
                return t;
            }
            case WritingStyle.Formal:
                if (t.Length > 0 && char.IsLower(t[0])) t = UpperFirst(t);
                if (t.Length > 0 && char.IsLetterOrDigit(t[^1])) t += ".";
                return t;
            default:
                return t;
        }
    }

    static readonly Regex NewParagraph = new(@",?\s*\bnew paragraph\b[,.;:!?]?\s*", Ci);
    static readonly Regex NewLine = new(@",?\s*\bnew line\b[,.;:!?]?\s*", Ci);

    public static string SpokenCommands(string s)
    {
        var t = NewParagraph.Replace(s, "\n\n");
        t = NewLine.Replace(t, "\n");
        // Capitalize the first letter after each line break.
        var sb = new StringBuilder(t.Length);
        var cap = false;
        foreach (var ch in t)
        {
            if (ch == '\n') { cap = true; sb.Append(ch); continue; }
            if (cap && char.IsLetter(ch)) { sb.Append(char.ToUpperInvariant(ch)); cap = false; continue; }
            if (!char.IsWhiteSpace(ch)) cap = false;
            sb.Append(ch);
        }
        return sb.ToString();
    }

    static readonly Regex Fillers = new(@"(^|[\s,])(?:um+|uh+|uhm+|erm+|hmm+)(?=[\s,.!?]|$)[,]?", Ci);
    static readonly Regex LeadingJunk = new(@"^[\s,]+", RegexOptions.Compiled);

    public static string RemoveFillers(string s)
    {
        var t = Fillers.Replace(s, "$1");
        // A sentence that started with a filler: re-capitalize.
        t = LeadingJunk.Replace(t, "");
        if (t.Length > 0 && char.IsLower(t[0]) && s.Length > 0 && char.IsUpper(s[0])) t = UpperFirst(t);
        return t;
    }

    // Commas models add for spoken pauses, not grammar.
    static readonly Regex OpenerComma = new(@"(^|[.!?]\s+|\n)(okay|ok|so|yeah|yes|well|like|basically|actually|alright|all right|anyway|now|right|honestly),\s+", Ci);
    static readonly Regex FillerLike = new(@",\s+(like|you know|I mean|kind of|sort of),(\s+)", Ci);
    static readonly Regex CommaBeforeLike = new(@",\s+like\s+", Ci);

    /// Drops commas that only mark a spoken pause: after a sentence opener ("Okay, …"), and around
    /// filler "like" / "you know". Lists, clauses and names you address keep theirs.
    public static string FewerCommas(string s)
    {
        var t = OpenerComma.Replace(s, "$1$2 ");
        t = FillerLike.Replace(t, " $1$2");
        t = CommaBeforeLike.Replace(t, " like ");
        return t;
    }

    // Each chunk is transcribed on its own, so the model ends it with a period even when the
    // pause was mid-sentence. These words almost never start a sentence, or end one.
    static readonly HashSet<string> ContinuesSentence = new()
    {
        "and", "or", "nor", "as", "because", "until", "unless", "than", "which", "whose", "whom",
        "including", "especially", "rather", "plus", "of",
    };
    static readonly HashSet<string> CannotEndSentence = new()
    {
        "the", "a", "an", "and", "or", "but", "to", "of", "with", "for", "from", "in", "into", "on", "at", "by",
        "my", "your", "our", "their", "his", "her", "its", "is", "are", "was", "were", "be", "will", "would",
        "can", "could", "should", "very", "if", "because", "than",
    };

    /// Joins chunk transcripts, undoing the period and capital a chunk cut put mid-sentence.
    public static string JoinChunks(IEnumerable<string> parts) => parts.Aggregate("", (a, b) => Seam(a, b));

    static bool WordChar(char c) => char.IsLetterOrDigit(c) || c == '\'' || c == '’';
    static string SeamWord(string s) => new(s.TakeWhile(WordChar).ToArray());
    static string LastWord(string s) => new(s[..^1].Reverse().TakeWhile(WordChar).Reverse().ToArray());
    static bool EndsWithPeriod(string s) => s.EndsWith('.') && !s.EndsWith("..");

    /// The model ended `prev` with a period and started `next` with a capital, and the word lists
    /// can't tell whether that's a real sentence end: worth hearing the audio across the cut.
    public static bool SeamNeedsAudio(string prev, string next)
    {
        next = next.Trim(' ', '\t');
        if (!EndsWithPeriod(prev) || next.Length == 0 || !char.IsUpper(next[0])) return false;
        return !ContinuesSentence.Contains(SeamWord(next).ToLowerInvariant()) && !CannotEndSentence.Contains(LastWord(prev).ToLowerInvariant());
    }

    /// In a transcript of the audio across the cut, is `prev`'s last word followed by `next`'s first
    /// with no sentence end between? null if the window doesn't contain the pair.
    public static bool? HeardContinuous(string window, string prev, string next)
    {
        var a = prev.Length > 0 ? LastWord(prev).ToLowerInvariant() : "";
        var b = SeamWord(next.Trim(' ', '\t')).ToLowerInvariant();
        if (a.Length == 0 || b.Length == 0) return null;
        var tokens = window.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                           .Select(t => new string(t.SkipWhile(c => !char.IsLetterOrDigit(c)).ToArray())).ToArray();
        for (var i = tokens.Length - 2; i >= 0; i--)
        {
            if (SeamWord(tokens[i]).ToLowerInvariant() != a || SeamWord(tokens[i + 1]).ToLowerInvariant() != b) continue;
            return !tokens[i].Any(c => c is '.' or '!' or '?');
        }
        return null;
    }

    public static string Seam(string prev, string next, bool? heardContinuous = null)
    {
        next = next.Trim(' ', '\t');
        if (next.Length == 0) return prev;
        if (prev.Length == 0) return next;
        if (!EndsWithPeriod(prev) || !char.IsUpper(next[0])) return prev + " " + next;
        var first = SeamWord(next);
        var merge = ContinuesSentence.Contains(first.ToLowerInvariant()) || CannotEndSentence.Contains(LastWord(prev).ToLowerInvariant()) || heardContinuous == true;
        if (!merge) return prev + " " + next;
        var keepCap = PronounI.Contains(first) || first.Skip(1).Any(char.IsUpper);
        return prev[..^1] + " " + (keepCap ? next : char.ToLowerInvariant(next[0]) + next[1..]);
    }

    public static string ApplyReplacements(string s, IEnumerable<Replacement> reps)
    {
        var t = s;
        foreach (var r in reps)
        {
            var from = r.From.Trim();
            if (from.Length == 0) continue;
            var words = from.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Regex.Escape);
            var pattern = @"(?<![\w])" + string.Join(@"[\s\-]+", words) + @"(?![\w])";
            try
            {
                var to = r.To;
                t = Regex.Replace(t, pattern, _ => to, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            }
            catch (ArgumentException) { }
        }
        return t;
    }

    static readonly Regex MultiSpace = new(@"[ \t]{2,}", RegexOptions.Compiled);
    static readonly Regex SpaceBeforePunct = new(@" +([,.!?;:])", RegexOptions.Compiled);
    static readonly Regex DoublePunct = new(@"([,;:]){2,}", RegexOptions.Compiled);
    static readonly Regex SpacedNewline = new(@" *\n *", RegexOptions.Compiled);

    public static string Tidy(string s)
    {
        var t = MultiSpace.Replace(s, " ");
        t = SpaceBeforePunct.Replace(t, "$1");
        t = DoublePunct.Replace(t, "$1");
        t = SpacedNewline.Replace(t, "\n");
        return t.Trim(' ', '\t');
    }

    static readonly HashSet<string> PronounI = new() { "I", "I'm", "I'll", "I've", "I'd", "I’m", "I’ll", "I’ve", "I’d" };

    /// Leading space and first-letter case to fit the text at the cursor.
    public static string FitToCursor(string s, CursorContext context, ISet<string> protectedWords)
    {
        if (context.Before is not { } before) return s;
        var t = s;
        char? prev = before.Length > 0 ? before[^1] : null;
        var trimmedBefore = before.Trim(' ', '\t');
        var atStart = before.Length == 0 || prev == '\n' || (trimmedBefore.Length == 0 && before.Contains('\n'))
                      || prev == '\r';
        var afterSentence = trimmedBefore.Length == 0 || ".!?".IndexOf(trimmedBefore[^1]) >= 0;
        var firstWord = FirstWord(t);

        if (atStart || afterSentence)
        {
            if (t.Length > 0 && char.IsLower(t[0])) t = UpperFirst(t);
        }
        else if (trimmedBefore.Length > 0 && (char.IsLetterOrDigit(trimmedBefore[^1]) || ",;:-–—".IndexOf(trimmedBefore[^1]) >= 0))
        {
            // Mid-sentence: drop the capital the model gave a sentence start, unless it's a name.
            var restHasCaps = firstWord.Skip(1).Any(char.IsUpper);
            if (t.Length > 0 && char.IsUpper(t[0]) && !PronounI.Contains(firstWord) && !restHasCaps && !protectedWords.Contains(firstWord))
                t = LowerFirst(t);
            // And the period it closed with, if the cursor is mid-text.
            if (context.After is { Length: > 0 } a && char.IsLetterOrDigit(a[0]) && t.EndsWith('.') && !t.EndsWith(".."))
                t = t[..^1];
        }
        if (prev is { } p && !char.IsWhiteSpace(p) && NoSpaceAfter.IndexOf(p) < 0 && t.Length > 0 && ",.!?;:)".IndexOf(t[0]) < 0)
            t = " " + t;
        if (context.After is { Length: > 0 } after && !char.IsWhiteSpace(after[0]) && ",.!?;:)]}\"'”’".IndexOf(after[0]) < 0)
            t += " ";
        return t;
    }

    /// "plain …", "literally …", "no prompt …": skip the prompt rewrite for this one dictation.
    public static string? PlainPrefix(string text)
    {
        var lower = text.ToLowerInvariant();
        foreach (var p in new[] { "no prompt", "plain", "literally", "literal" })
        {
            if (!lower.StartsWith(p, StringComparison.Ordinal)) continue;
            var rest = text.Substring(p.Length);
            var i = 0;
            while (i < rest.Length && " ,.:;-".IndexOf(rest[i]) >= 0) i++;
            rest = rest.Substring(i);
            if (rest.Length == 0) return null;
            return UpperFirst(rest);
        }
        return null;
    }
}
