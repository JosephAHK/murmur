import Foundation

/// Spoken numbers to digits: "October twenty eighth" → "October 28th", "twenty five percent" → "25%",
/// "five dollars" → "$5", "twenty twenty six" → "2026", "three thirty pm" → "3:30 PM", "two point five" → "2.5".
/// A lone "one" stays a word ("one of them", "the one"), and "first".."ninth" only become digits after a month.
/// Port of windows/app/Core/Numbers.cs: keep the two in step.
enum Numbers {
    private static let small: [String: Int] = [
        "zero": 0, "one": 1, "two": 2, "three": 3, "four": 4, "five": 5, "six": 6, "seven": 7,
        "eight": 8, "nine": 9, "ten": 10, "eleven": 11, "twelve": 12, "thirteen": 13, "fourteen": 14,
        "fifteen": 15, "sixteen": 16, "seventeen": 17, "eighteen": 18, "nineteen": 19,
    ]
    private static let tens: [String: Int] = [
        "twenty": 20, "thirty": 30, "forty": 40, "fifty": 50, "sixty": 60, "seventy": 70, "eighty": 80, "ninety": 90,
    ]
    private static let scales: [String: Int] = [
        "hundred": 100, "thousand": 1_000, "million": 1_000_000, "billion": 1_000_000_000,
    ]
    private static let ordinals: [String: String] = [
        "first": "one", "second": "two", "third": "three", "fourth": "four", "fifth": "five", "sixth": "six",
        "seventh": "seven", "eighth": "eight", "ninth": "nine", "tenth": "ten", "eleventh": "eleven",
        "twelfth": "twelve", "thirteenth": "thirteen", "fourteenth": "fourteen", "fifteenth": "fifteen",
        "sixteenth": "sixteen", "seventeenth": "seventeen", "eighteenth": "eighteen", "nineteenth": "nineteen",
        "twentieth": "twenty", "thirtieth": "thirty", "fortieth": "forty", "fiftieth": "fifty", "sixtieth": "sixty",
        "seventieth": "seventy", "eightieth": "eighty", "ninetieth": "ninety", "hundredth": "hundred",
        "thousandth": "thousand", "millionth": "million",
    ]
    // Capitalized only: "you may first check" is not a date.
    private static let months: Set<String> = [
        "January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December",
        "Jan", "Feb", "Mar", "Apr", "Jun", "Jul", "Aug", "Sep", "Sept", "Oct", "Nov", "Dec",
    ]

    private static func rx(_ p: String) -> NSRegularExpression { try! NSRegularExpression(pattern: p, options: [.caseInsensitive]) }
    private static let percent = rx(#"^ ?(percent|per cent)\b"#)
    private static let dollars = rx(#"^ (dollars?|bucks)\b"#)
    private static let meridiem = rx(#"^ ?([ap])(?:\. ?m\.|m\b)"#)

    private static func match(_ re: NSRegularExpression, _ s: String) -> NSTextCheckingResult? {
        re.firstMatch(in: s, range: NSRange(s.startIndex..., in: s))
    }

    private enum Kind { case none, unit, teen, tens, hundred, scale }

    private final class Seg {
        var total = 0, group = 0
        var last = Kind.none
        var lastScale = Int.max
        var padded = false      // "oh five" → 05
        var hasScale = false    // used hundred/thousand/...
        var words = 0
        init(group: Int = 0, last: Kind = .none, padded: Bool = false, words: Int = 0) {
            self.group = group; self.last = last; self.padded = padded; self.words = words
        }
        var value: Int { total + group }
        var simple: Bool { !hasScale && !padded && value < 100 }
    }

    private struct Run { var segs: [Seg]; var end: Int; var words: Int; var ordinal: Bool; var decimals: String? }

    private static func isJoiner(_ s: String) -> Bool { s == " " || s == "-" }
    private static func lc(_ s: String) -> String { s.lowercased() }
    private static func smallVal(_ s: String) -> Int? { small[lc(s)] }
    private static func isNumberWord(_ w: String) -> Bool {
        let l = lc(w)
        return small[l] != nil || tens[l] != nil || scales[l] != nil || ordinals[l] != nil
    }
    private static func startsWithLetter(_ s: String) -> Bool { s.first?.isLetter ?? false }

    /// [A-Za-z]+ runs and everything between them.
    private static func tokenize(_ text: String) -> [String] {
        func ascii(_ c: Character) -> Bool { ("a"..."z").contains(c) || ("A"..."Z").contains(c) }
        var out: [String] = [], cur = "", curLetters = false
        for c in text {
            let l = ascii(c)
            if !cur.isEmpty && l != curLetters { out.append(cur); cur = "" }
            cur.append(c); curLetters = l
        }
        if !cur.isEmpty { out.append(cur) }
        return out
    }

    static func toDigits(_ text: String) -> String {
        let toks = tokenize(text)
        var sb = ""
        var i = 0
        while i < toks.count {
            if !startsWithLetter(toks[i]) || !isNumberWord(toks[i]) || (scales[lc(toks[i])] != nil && !prevIsA(toks, i)) {
                sb += toks[i]; i += 1; continue
            }
            let startedWithA = scales[lc(toks[i])] != nil && prevIsA(toks, i)
            let r = parseRun(toks, i, startedWithA)
            let after = toks[r.end...].joined()
            let res = render(r, toks, i, after)
            guard var rendered = res.text else { sb += toks[i]; i += 1; continue }
            var skip = res.consumed
            if startedWithA { sb.removeLast(toks[i - 1].count + toks[i - 2].count) }   // drop the "a " already written
            if rendered.hasPrefix("$"), sb.last == "$" { rendered.removeFirst() }
            sb += rendered
            // Skip the suffix words the rendering absorbed ("percent", "dollars", "pm").
            i = r.end
            while skip > 0 && i < toks.count { skip -= toks[i].utf16.count; i += 1 }
            if skip < 0 { sb += String(toks[i - 1].suffix(-skip)) }
        }
        return sb
    }

    private static func prevIsA(_ toks: [String], _ i: Int) -> Bool {
        i >= 2 && toks[i - 1] == " " && toks[i - 2].lowercased() == "a"
    }

    private static func parseRun(_ toks: [String], _ start: Int, _ startedWithA: Bool) -> Run {
        var segs = [Seg()]
        var i = start, end = start, words = 0, ordinal = false
        var decimals: String? = nil
        if startedWithA { segs[0].group = 1; segs[0].last = .unit }
        outer: while i < toks.count {
            let w = toks[i]
            if !startsWithLetter(w) { break }
            let card = ordinals[lc(w)]
            let isOrd = card != nil
            let word = card ?? w
            var seg = segs[segs.count - 1]
            let lower = lc(word)

            if lower == "and" || lower == "point" || lower == "oh" {
                let next: String? = (i + 2 < toks.count && isJoiner(toks[i + 1])) ? toks[i + 2] : nil
                if lower == "and", seg.last == .hundred || seg.last == .scale, let n = next,
                   smallVal(n) != nil || tens[lc(n)] != nil, scales[lc(n)] == nil {
                    i += 2; continue
                }
                if lower == "point", seg.last != .none, let n = next,
                   (smallVal(n).map { $0 <= 9 } ?? false) || lc(n) == "oh" {
                    var ds = ""
                    var j = i + 2
                    while j < toks.count, (smallVal(toks[j]).map { $0 <= 9 } ?? false) || lc(toks[j]) == "oh" {
                        ds += String(smallVal(toks[j]) ?? 0)
                        words += 1; end = j + 1
                        if j + 2 < toks.count && isJoiner(toks[j + 1]) { j += 2 } else { break }
                    }
                    decimals = ds
                    break outer
                }
                if lower == "oh", seg.last == .unit || seg.last == .teen || seg.last == .tens, !seg.hasScale,
                   let n = next, let u = smallVal(n), (1...9).contains(u) {
                    segs.append(Seg(group: u, last: .unit, padded: true, words: 2))
                    words += 2; end = i + 3
                    i += 3
                    if i + 1 < toks.count && isJoiner(toks[i]) && isNumberWord(toks[i + 1]) { i += 1; continue }
                    break outer
                }
                break outer
            }

            if let v = smallVal(word) {
                let kind: Kind = v >= 10 ? .teen : .unit
                let fits = seg.last == .none || seg.last == .hundred || seg.last == .scale || (kind == .unit && v > 0 && seg.last == .tens)
                if seg.padded || !fits { seg = Seg(); segs.append(seg) }
                seg.group += v; seg.last = kind
            } else if let t = tens[lc(word)] {
                if seg.padded || !(seg.last == .none || seg.last == .hundred || seg.last == .scale) { seg = Seg(); segs.append(seg) }
                seg.group += t; seg.last = .tens
            } else if let s = scales[lc(word)] {
                if seg.last == .none || seg.padded { break outer }
                if s == 100 {
                    if seg.group == 0 || seg.group >= 100 || seg.last == .hundred { break outer }
                    seg.group *= 100; seg.last = .hundred
                } else {
                    if s >= seg.lastScale || seg.group == 0 { break outer }
                    seg.total += seg.group * s; seg.group = 0; seg.last = .scale; seg.lastScale = s
                }
                seg.hasScale = true
            } else { break outer }

            seg.words += 1; words += 1; end = i + 1
            if isOrd { ordinal = true; break outer }
            if i + 2 < toks.count && isJoiner(toks[i + 1]) && startsWithLetter(toks[i + 2]) { i += 2; continue }
            break outer
        }
        let first = segs[0]
        segs.removeAll { $0.words == 0 && !(startedWithA && $0 === first) }
        return Run(segs: segs, end: end, words: words, ordinal: ordinal, decimals: decimals)
    }

    private static func format(_ v: Int, group: Bool) -> String {
        guard group, v >= 10_000 else { return String(v) }
        var s = String(v), out = ""
        while s.count > 3 { out = "," + s.suffix(3) + out; s.removeLast(3) }
        return s + out
    }

    private static func suffix(_ v: Int) -> String {
        if (11...13).contains(v % 100) { return "th" }
        switch v % 10 { case 1: return "st"; case 2: return "nd"; case 3: return "rd"; default: return "th" }
    }

    private static let listAfter = rx(#"^[,;]? (?:(?:and|or) )?([A-Za-z]+)"#)
    private static let listBefore = rx(#"([A-Za-z]+)[,;]? (?:(?:and|or) )?$"#)

    /// A lone "one" next to another cardinal ("one, two, three", "two or one") is a list of numbers, not a pronoun.
    private static func inList(_ toks: [String], _ start: Int, _ after: String) -> Bool {
        func cardinal(_ s: String) -> Bool { smallVal(s) != nil || tens[lc(s)] != nil }
        if let m = match(listAfter, after), cardinal((after as NSString).substring(with: m.range(at: 1))) { return true }
        let before = toks[..<start].joined()
        if let m = match(listBefore, before),
           cardinal((before as NSString).substring(with: m.range(at: 1))) { return true }
        return false
    }

    private static func prevWord(_ toks: [String], _ i: Int) -> String? { i >= 2 && toks[i - 1] == " " ? toks[i - 2] : nil }

    /// The digits for a run, or nil to leave its words as they are. `consumed` counts characters of `after` absorbed.
    private static func render(_ r: Run, _ toks: [String], _ start: Int, _ after: String) -> (text: String?, consumed: Int) {
        if r.segs.isEmpty || r.words == 0 { return (nil, 0) }
        let prev = prevWord(toks, start)
        let first = r.segs[0]

        // Times: "three thirty pm", "at nine oh five", "seven pm".
        let mer = match(meridiem, after)
        if r.segs.count <= 2, !r.ordinal, r.decimals == nil, first.simple, (1...12).contains(first.value) {
            let minutes = r.segs.count == 2 ? r.segs[1] : nil
            let minutesOk = minutes.map { !$0.hasScale && ($0.padded || (10...59).contains($0.value)) } ?? false
            let atTime = prev?.lowercased() == "at"
            if (minutes == nil || minutesOk) && (mer != nil || (minutes != nil && atTime)) {
                var s = minutes == nil ? String(first.value) : "\(first.value):" + String(format: "%02d", minutes!.value)
                var consumed = 0
                if let m = mer {
                    consumed = m.range.length
                    let letter = (after as NSString).substring(with: m.range(at: 1)).uppercased()
                    s += " " + letter + "M"
                }
                return (s, consumed)
            }
        }

        // Years and other pairs said in halves: "twenty twenty six", "nineteen oh five".
        var body: String
        var last: Int
        if r.segs.count == 2, !r.ordinal, r.decimals == nil, first.simple, first.value >= 10,
           !r.segs[1].hasScale, r.segs[1].padded || (10..<100).contains(r.segs[1].value) {
            last = first.value * 100 + r.segs[1].value
            body = String(last)
        } else {
            // A lone "one", or "first".."ninth" away from a month, reads better as a word.
            if r.segs.count == 1, r.words == 1, r.decimals == nil {
                let hasUnit = match(percent, after) != nil || match(dollars, after) != nil
                if !r.ordinal, first.value == 1, !hasUnit, !inList(toks, start, after) { return (nil, 0) }
                if r.ordinal, first.value < 10, !(prev.map { months.contains($0) } ?? false) { return (nil, 0) }
            }
            body = r.segs.map { $0.padded ? "0" + String($0.value) : format($0.value, group: true) }.joined(separator: " ")
            last = r.segs[r.segs.count - 1].value
        }

        if let d = r.decimals, !d.isEmpty { body += "." + d }
        if r.ordinal { return (body + suffix(last), 0) }

        if let pm = match(percent, after) { return (body + "%", pm.range.length) }
        if let dm = match(dollars, after), r.segs.count == 1 { return ("$" + body, dm.range.length) }
        return (body, 0)
    }
}
