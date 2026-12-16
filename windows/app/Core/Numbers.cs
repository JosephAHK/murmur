using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Murmur;

/// Spoken numbers to digits: "October twenty eighth" → "October 28th", "twenty five percent" → "25%",
/// "five dollars" → "$5", "twenty twenty six" → "2026", "three thirty pm" → "3:30 PM", "two point five" → "2.5".
/// A lone "one" stays a word ("one of them", "the one"), and "first".."ninth" only become digits after a month.
public static class Numbers
{
    static readonly Dictionary<string, int> Small = new(StringComparer.OrdinalIgnoreCase)
    {
        ["zero"] = 0, ["one"] = 1, ["two"] = 2, ["three"] = 3, ["four"] = 4, ["five"] = 5, ["six"] = 6, ["seven"] = 7,
        ["eight"] = 8, ["nine"] = 9, ["ten"] = 10, ["eleven"] = 11, ["twelve"] = 12, ["thirteen"] = 13, ["fourteen"] = 14,
        ["fifteen"] = 15, ["sixteen"] = 16, ["seventeen"] = 17, ["eighteen"] = 18, ["nineteen"] = 19,
    };
    static readonly Dictionary<string, int> Tens = new(StringComparer.OrdinalIgnoreCase)
    {
        ["twenty"] = 20, ["thirty"] = 30, ["forty"] = 40, ["fifty"] = 50, ["sixty"] = 60, ["seventy"] = 70, ["eighty"] = 80, ["ninety"] = 90,
    };
    static readonly Dictionary<string, long> Scales = new(StringComparer.OrdinalIgnoreCase)
    {
        ["hundred"] = 100, ["thousand"] = 1_000, ["million"] = 1_000_000, ["billion"] = 1_000_000_000,
    };
    static readonly Dictionary<string, string> Ordinals = new(StringComparer.OrdinalIgnoreCase)
    {
        ["first"] = "one", ["second"] = "two", ["third"] = "three", ["fourth"] = "four", ["fifth"] = "five", ["sixth"] = "six",
        ["seventh"] = "seven", ["eighth"] = "eight", ["ninth"] = "nine", ["tenth"] = "ten", ["eleventh"] = "eleven",
        ["twelfth"] = "twelve", ["thirteenth"] = "thirteen", ["fourteenth"] = "fourteen", ["fifteenth"] = "fifteen",
        ["sixteenth"] = "sixteen", ["seventeenth"] = "seventeen", ["eighteenth"] = "eighteen", ["nineteenth"] = "nineteen",
        ["twentieth"] = "twenty", ["thirtieth"] = "thirty", ["fortieth"] = "forty", ["fiftieth"] = "fifty", ["sixtieth"] = "sixty",
        ["seventieth"] = "seventy", ["eightieth"] = "eighty", ["ninetieth"] = "ninety", ["hundredth"] = "hundred",
        ["thousandth"] = "thousand", ["millionth"] = "million",
    };
    // Capitalized only: "you may first check" is not a date.
    static readonly HashSet<string> Months = new(StringComparer.Ordinal)
    {
        "January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December",
        "Jan", "Feb", "Mar", "Apr", "Jun", "Jul", "Aug", "Sep", "Sept", "Oct", "Nov", "Dec",
    };

    static readonly Regex Tokens = new(@"[A-Za-z]+|[^A-Za-z]+", RegexOptions.Compiled);
    static readonly Regex Percent = new(@"^ ?(percent|per cent)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex Dollars = new(@"^ (dollars?|bucks)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex Meridiem = new(@"^ ?([ap])(?:\. ?m\.|m\b)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex OClock = new(@"^ o'?clock\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    enum Kind { None, Unit, Teen, Tens, Hundred, Scale }

    sealed class Seg
    {
        public long Total, Group;
        public Kind Last = Kind.None;
        public long LastScale = long.MaxValue;
        public bool Padded;        // "oh five" → 05
        public bool HasScale;      // used hundred/thousand/...
        public int Words;
        public long Value => Total + Group;
        public bool Simple => !HasScale && !Padded && Value < 100;
    }

    static bool IsJoiner(string s) => s == " " || s == "-";
    static bool IsNumberWord(string w) => Small.ContainsKey(w) || Tens.ContainsKey(w) || Scales.ContainsKey(w) || Ordinals.ContainsKey(w);

    public static string ToDigits(string text)
    {
        var toks = Tokens.Matches(text).Select(m => m.Value).ToList();
        var sb = new StringBuilder();
        var i = 0;
        while (i < toks.Count)
        {
            if (!char.IsLetter(toks[i][0]) || !IsNumberWord(toks[i]) || (Scales.ContainsKey(toks[i]) && !PrevIsA(toks, i)))
            {
                sb.Append(toks[i]); i++; continue;
            }
            var startedWithA = Scales.ContainsKey(toks[i]) && PrevIsA(toks, i);
            var r = ParseRun(toks, i, startedWithA);
            var after = string.Concat(toks.Skip(r.End));
            var rendered = Render(r, toks, i, after, out var consumed);
            if (rendered == null) { sb.Append(toks[i]); i++; continue; }
            if (startedWithA)  // drop the "a " already written
                sb.Length -= toks[i - 1].Length + toks[i - 2].Length;
            if (rendered.StartsWith('$') && sb.Length > 0 && sb[^1] == '$') rendered = rendered[1..];
            sb.Append(rendered);
            // Skip the suffix words the rendering absorbed ("percent", "dollars", "pm").
            var skip = consumed;
            i = r.End;
            while (skip > 0 && i < toks.Count) { skip -= toks[i].Length; i++; }
            if (skip < 0) sb.Append(toks[i - 1][^(-skip)..]);
        }
        return sb.ToString();
    }

    static bool PrevIsA(List<string> toks, int i) =>
        i >= 2 && toks[i - 1] == " " && toks[i - 2].Equals("a", StringComparison.OrdinalIgnoreCase);

    sealed record Run(List<Seg> Segs, int End, int Words, bool Ordinal, string? Decimals);

    static Run ParseRun(List<string> toks, int start, bool startedWithA)
    {
        var segs = new List<Seg> { new() };
        var i = start; var end = start; var words = 0; var ordinal = false; string? decimals = null;
        if (startedWithA) { segs[0].Group = 1; segs[0].Last = Kind.Unit; }
        while (i < toks.Count)
        {
            var w = toks[i];
            if (!char.IsLetter(w[0])) break;
            var isOrd = Ordinals.TryGetValue(w, out var card);
            var word = isOrd ? card! : w;
            var seg = segs[^1];

            if (word.Equals("and", StringComparison.OrdinalIgnoreCase) || word.Equals("point", StringComparison.OrdinalIgnoreCase) || word.Equals("oh", StringComparison.OrdinalIgnoreCase))
            {
                var next = i + 2 < toks.Count && IsJoiner(toks[i + 1]) ? toks[i + 2] : null;
                var lower = word.ToLowerInvariant();
                if (lower == "and" && seg.Last is Kind.Hundred or Kind.Scale && next != null && (Small.ContainsKey(next) || Tens.ContainsKey(next)) && !Scales.ContainsKey(next))
                { i += 2; continue; }
                if (lower == "point" && seg.Last != Kind.None && next != null && (Small.TryGetValue(next, out var d0) && d0 <= 9 || next.Equals("oh", StringComparison.OrdinalIgnoreCase)))
                {
                    var ds = new StringBuilder();
                    var j = i + 2;
                    while (j < toks.Count && (Small.TryGetValue(toks[j], out var d) && d <= 9 || toks[j].Equals("oh", StringComparison.OrdinalIgnoreCase)))
                    {
                        ds.Append(Small.TryGetValue(toks[j], out var dd) ? dd : 0);
                        words++; end = j + 1;
                        if (j + 2 < toks.Count && IsJoiner(toks[j + 1])) j += 2; else break;
                    }
                    decimals = ds.ToString();
                    break;
                }
                if (lower == "oh" && seg.Last is Kind.Unit or Kind.Teen or Kind.Tens && !seg.HasScale && next != null && Small.TryGetValue(next, out var u) && u is >= 1 and <= 9)
                {
                    segs.Add(new Seg { Group = u, Last = Kind.Unit, Padded = true, Words = 2 });
                    words += 2; end = i + 3;
                    i += 3;
                    if (i + 1 < toks.Count && IsJoiner(toks[i]) && IsNumberWord(toks[i + 1])) { i++; continue; }
                    break;
                }
                break;
            }

            if (Small.TryGetValue(word, out var v))
            {
                var kind = v >= 10 ? Kind.Teen : Kind.Unit;
                var fits = seg.Last == Kind.None || seg.Last is Kind.Hundred or Kind.Scale || (kind == Kind.Unit && v > 0 && seg.Last == Kind.Tens);
                if (seg.Padded || !fits) { seg = new Seg(); segs.Add(seg); }
                seg.Group += v; seg.Last = kind;
            }
            else if (Tens.TryGetValue(word, out var t))
            {
                if (seg.Padded || !(seg.Last == Kind.None || seg.Last is Kind.Hundred or Kind.Scale)) { seg = new Seg(); segs.Add(seg); }
                seg.Group += t; seg.Last = Kind.Tens;
            }
            else if (Scales.TryGetValue(word, out var s))
            {
                if (seg.Last == Kind.None || seg.Padded) break;
                if (s == 100)
                {
                    if (seg.Group == 0 || seg.Group >= 100 || seg.Last == Kind.Hundred) break;
                    seg.Group *= 100; seg.Last = Kind.Hundred;
                }
                else
                {
                    if (s >= seg.LastScale || seg.Group == 0) break;
                    seg.Total += seg.Group * s; seg.Group = 0; seg.Last = Kind.Scale; seg.LastScale = s;
                }
                seg.HasScale = true;
            }
            else break;

            seg.Words++; words++; end = i + 1;
            if (isOrd) { ordinal = true; break; }
            if (i + 2 < toks.Count && IsJoiner(toks[i + 1]) && char.IsLetter(toks[i + 2][0])) { i += 2; continue; }
            break;
        }
        segs.RemoveAll(x => x.Words == 0 && !(startedWithA && x == segs[0]));
        return new Run(segs, end, words, ordinal, decimals);
    }

    static string Format(long v, bool group) =>
        group && v >= 10_000 ? v.ToString("N0", CultureInfo.InvariantCulture) : v.ToString(CultureInfo.InvariantCulture);

    static string Suffix(long v) => (v % 100) is >= 11 and <= 13 ? "th" : (v % 10) switch { 1 => "st", 2 => "nd", 3 => "rd", _ => "th" };

    static readonly Regex ListAfter = new(@"^[,;]? (?:(?:and|or) )?([A-Za-z]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex ListBefore = new(@"([A-Za-z]+)[,;]? (?:(?:and|or) )?$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// A lone "one" next to another cardinal ("one, two, three", "two or one") is a list of numbers, not a pronoun.
    static bool InList(List<string> toks, int start, string after)
    {
        static bool Cardinal(string s) => Small.ContainsKey(s) || Tens.ContainsKey(s);
        var a = ListAfter.Match(after);
        if (a.Success && Cardinal(a.Groups[1].Value)) return true;
        var b = ListBefore.Match(string.Concat(toks.Take(start)));
        return b.Success && Cardinal(b.Groups[1].Value);
    }

    static string? PrevWord(List<string> toks, int i) => i >= 2 && toks[i - 1] == " " ? toks[i - 2] : null;

    /// The digits for a run, or null to leave its words as they are. `consumed` counts characters of `after` absorbed.
    static string? Render(Run r, List<string> toks, int start, string after, out int consumed)
    {
        consumed = 0;
        if (r.Segs.Count == 0 || r.Words == 0) return null;
        var prev = PrevWord(toks, start);
        var first = r.Segs[0];

        // Times: "three thirty pm", "at nine oh five", "seven pm".
        var mer = Meridiem.Match(after);
        if (r.Segs.Count <= 2 && !r.Ordinal && r.Decimals == null && first.Simple && first.Value is >= 1 and <= 12)
        {
            var minutes = r.Segs.Count == 2 ? r.Segs[1] : null;
            var minutesOk = minutes != null && !minutes.HasScale && (minutes.Padded || minutes.Value is >= 10 and <= 59);
            var atTime = prev != null && prev.Equals("at", StringComparison.OrdinalIgnoreCase);
            if ((minutes == null || minutesOk) && (mer.Success || (minutes != null && atTime)))
            {
                var s = minutes == null ? first.Value.ToString() : $"{first.Value}:{minutes.Value:00}";
                if (mer.Success) { consumed = mer.Length; s += " " + char.ToUpperInvariant(mer.Groups[1].Value[0]) + "M"; }
                return s;
            }
        }

        // Years and other pairs said in halves: "twenty twenty six", "nineteen oh five".
        string body;
        long last;
        if (r.Segs.Count == 2 && !r.Ordinal && r.Decimals == null && first.Simple && first.Value >= 10
            && !r.Segs[1].HasScale && (r.Segs[1].Padded || r.Segs[1].Value is >= 10 and < 100))
        {
            last = first.Value * 100 + r.Segs[1].Value;
            body = last.ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            // A lone "one", or "first".."ninth" away from a month, reads better as a word.
            if (r.Segs.Count == 1 && r.Words == 1 && r.Decimals == null)
            {
                var hasUnit = Percent.IsMatch(after) || Dollars.IsMatch(after);
                if (!r.Ordinal && first.Value == 1 && !hasUnit && !InList(toks, start, after)) return null;
                if (r.Ordinal && first.Value < 10 && !(prev != null && Months.Contains(prev))) return null;
            }
            body = string.Join(" ", r.Segs.Select(s => s.Padded ? "0" + s.Value : Format(s.Value, true)));
            last = r.Segs[^1].Value;
        }

        if (r.Decimals is { Length: > 0 } d) body += "." + d;
        if (r.Ordinal) return body + Suffix(last);

        var pm = Percent.Match(after);
        if (pm.Success) { consumed = pm.Length; return body + "%"; }
        var dm = Dollars.Match(after);
        if (dm.Success && r.Segs.Count == 1) { consumed = dm.Length; return "$" + body; }
        return body;
    }
}
