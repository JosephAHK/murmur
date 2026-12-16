import Foundation

/// Turns raw engine output into what gets inserted.
enum TextPipeline {
    static func normalize(_ s: String) -> String {
        s.lowercased().components(separatedBy: CharacterSet.alphanumerics.inverted).filter { !$0.isEmpty }.joined(separator: " ")
    }

    /// A whole utterance that is a snippet trigger ("meeting link", "insert meeting link") becomes the snippet.
    static func snippet(for raw: String, in snippets: [Snippet]) -> Snippet? {
        let n = normalize(raw)
        guard !n.isEmpty else { return nil }
        return snippets.first { s in
            let t = normalize(s.trigger)
            return !t.isEmpty && (n == t || n == "insert " + t || n == "snippet " + t)
        }
    }

    static func style(for bundleID: String?, prefs: Prefs) -> WritingStyle {
        guard let b = bundleID else { return prefs.defaultStyle }
        return prefs.appStyles.first { $0.bundleID == b }?.style ?? prefs.defaultStyle
    }

    static func process(_ raw: String, prefs: Prefs, context: CursorContext, bundleID: String? = nil) -> String {
        var t = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        if t.isEmpty { return t }
        if let s = snippet(for: t, in: prefs.snippets) {
            var out = s.text
            if prefs.smartSpacing, let p = context.before?.last, !p.isWhitespace, !"([{\"'“‘/@#".contains(p) { out = " " + out }
            return out
        }
        let style = style(for: bundleID, prefs: prefs)
        if style == .raw { return t }
        if prefs.spokenCommands { t = spokenCommands(t) }
        if prefs.removeFillers && !prefs.verbatim { t = removeFillers(t) }
        if prefs.fewerCommas && !prefs.verbatim { t = fewerCommas(t) }
        if prefs.numbersAsDigits && !prefs.verbatim { t = Numbers.toDigits(t) }
        t = applyReplacements(t, prefs.replacements)
        t = tidy(t)
        t = applyStyle(t, style, protected: Set(prefs.replacements.map(\.to)))
        if prefs.smartSpacing { t = fitToCursor(t, context: context, protected: Set(prefs.replacements.map(\.to))) }
        return t
    }

    static func applyStyle(_ s: String, _ style: WritingStyle, protected: Set<String>) -> String {
        var t = s
        switch style {
        case .standard, .raw, .prompt:
            return t
        case .casual:
            let first = String(t.prefix { !$0.isWhitespace && !",.!?;:".contains($0) })
            if let f = t.first, f.isUppercase, !pronounI.contains(first), !first.dropFirst().contains(where: { $0.isUppercase }), !protected.contains(first) {
                t = f.lowercased() + t.dropFirst()
            }
            if t.hasSuffix("."), !t.hasSuffix("..") { t.removeLast() }
            return t
        case .formal:
            if let f = t.first, f.isLowercase { t = f.uppercased() + t.dropFirst() }
            if let l = t.last, l.isLetter || l.isNumber { t += "." }
            return t
        }
    }

    static func regex(_ p: String) -> NSRegularExpression { try! NSRegularExpression(pattern: p, options: [.caseInsensitive]) }

    static func replace(_ s: String, _ re: NSRegularExpression, _ template: String) -> String {
        re.stringByReplacingMatches(in: s, range: NSRange(s.startIndex..., in: s), withTemplate: template)
    }

    private static let newParagraph = regex(#",?\s*\bnew paragraph\b[,.;:!?]?\s*"#)
    private static let newLine = regex(#",?\s*\bnew line\b[,.;:!?]?\s*"#)

    static func spokenCommands(_ s: String) -> String {
        var t = replace(s, newParagraph, "\n\n")
        t = replace(t, newLine, "\n")
        // Capitalize the first letter after each line break.
        var out = ""
        var cap = false
        for ch in t {
            if ch == "\n" { cap = true; out.append(ch); continue }
            if cap, ch.isLetter { out.append(contentsOf: ch.uppercased()); cap = false; continue }
            if !ch.isWhitespace { cap = false }
            out.append(ch)
        }
        return out
    }

    private static let fillers = regex(#"(^|[\s,])(?:um+|uh+|uhm+|erm+|hmm+)(?=[\s,.!?]|$)[,]?"#)

    static func removeFillers(_ s: String) -> String {
        var t = replace(s, fillers, "$1")
        // A sentence that started with a filler: re-capitalize.
        t = t.replacingOccurrences(of: #"^[\s,]+"#, with: "", options: .regularExpression)
        if let f = t.first, f.isLowercase, let r = s.first, r.isUppercase { t = f.uppercased() + t.dropFirst() }
        return t
    }

    // Commas models add for spoken pauses, not grammar.
    private static let openerComma = regex(#"(^|[.!?]\s+|\n)(okay|ok|so|yeah|yes|well|like|basically|actually|alright|all right|anyway|now|right|honestly),\s+"#)
    private static let fillerLike = regex(#",\s+(like|you know|I mean|kind of|sort of),(\s+)"#)
    private static let commaBeforeLike = regex(#",\s+like\s+"#)

    /// Drops commas that only mark a spoken pause: after a sentence opener ("Okay, …"), and around
    /// filler "like" / "you know". Lists, clauses and names you address keep theirs.
    static func fewerCommas(_ s: String) -> String {
        var t = replace(s, openerComma, "$1$2 ")
        t = replace(t, fillerLike, " $1$2")
        t = replace(t, commaBeforeLike, " like ")
        return t
    }

    // Each chunk is transcribed on its own, so the model ends it with a period even when the
    // pause was mid-sentence. These words almost never start a sentence, or end one.
    private static let continuesSentence: Set<String> = [
        "and", "or", "nor", "as", "because", "until", "unless", "than", "which", "whose", "whom",
        "including", "especially", "rather", "plus", "of",
    ]
    private static let cannotEndSentence: Set<String> = [
        "the", "a", "an", "and", "or", "but", "to", "of", "with", "for", "from", "in", "into", "on", "at", "by",
        "my", "your", "our", "their", "his", "her", "its", "is", "are", "was", "were", "be", "will", "would",
        "can", "could", "should", "very", "if", "because", "than",
    ]

    /// Joins chunk transcripts, undoing the period and capital a chunk cut put mid-sentence.
    static func joinChunks(_ parts: [String]) -> String {
        parts.reduce("") { seam($0, $1) }
    }

    private static func word(_ s: Substring) -> String { String(s.prefix { $0.isLetter || $0.isNumber || $0 == "'" || $0 == "’" }) }
    private static func lastWord(_ s: String) -> String { String(word(Substring(s.dropLast().reversed())).reversed()) }

    /// The model ended `prev` with a period and started `next` with a capital, and the word lists
    /// can't tell whether that's a real sentence end: worth hearing the audio across the cut.
    static func seamNeedsAudio(_ prev: String, _ next: String) -> Bool {
        let next = next.trimmingCharacters(in: .whitespaces)
        guard prev.hasSuffix("."), !prev.hasSuffix(".."), let f = next.first, f.isUppercase else { return false }
        return !continuesSentence.contains(word(Substring(next)).lowercased()) && !cannotEndSentence.contains(lastWord(prev).lowercased())
    }

    /// In a transcript of the audio across the cut, is `prev`'s last word followed by `next`'s first
    /// with no sentence end between? nil if the window doesn't contain the pair.
    static func heardContinuous(_ window: String, _ prev: String, _ next: String) -> Bool? {
        let a = lastWord(prev).lowercased(), b = word(Substring(next.trimmingCharacters(in: .whitespaces))).lowercased()
        guard !a.isEmpty, !b.isEmpty else { return nil }
        let tokens = window.split(whereSeparator: \.isWhitespace)
        for i in stride(from: tokens.count - 2, through: 0, by: -1) {
            let t = tokens[i].drop { !$0.isLetter && !$0.isNumber }
            guard word(t).lowercased() == a, word(tokens[i + 1].drop { !$0.isLetter && !$0.isNumber }).lowercased() == b else { continue }
            return !t.contains { ".!?".contains($0) }
        }
        return nil
    }

    static func seam(_ prev: String, _ next: String, heardContinuous: Bool? = nil) -> String {
        let next = next.trimmingCharacters(in: .whitespaces)
        if next.isEmpty { return prev }
        if prev.isEmpty { return next }
        guard prev.hasSuffix("."), !prev.hasSuffix(".."), let f = next.first, f.isUppercase else { return prev + " " + next }
        let firstWord = word(Substring(next))
        let merge = continuesSentence.contains(firstWord.lowercased()) || cannotEndSentence.contains(lastWord(prev).lowercased()) || heardContinuous == true
        guard merge else { return prev + " " + next }
        let keepCap = pronounI.contains(firstWord) || firstWord.dropFirst().contains { $0.isUppercase }
        return String(prev.dropLast()) + " " + (keepCap ? next : f.lowercased() + next.dropFirst())
    }

    static func applyReplacements(_ s: String, _ reps: [Replacement]) -> String {
        var t = s
        for r in reps where !r.from.trimmingCharacters(in: .whitespaces).isEmpty {
            let words = r.from.trimmingCharacters(in: .whitespaces).split(separator: " ").map { NSRegularExpression.escapedPattern(for: String($0)) }
            let pattern = #"(?<![\w])"# + words.joined(separator: #"[\s\-]+"#) + #"(?![\w])"#
            guard let re = try? NSRegularExpression(pattern: pattern, options: [.caseInsensitive]) else { continue }
            t = re.stringByReplacingMatches(in: t, range: NSRange(t.startIndex..., in: t),
                                            withTemplate: NSRegularExpression.escapedTemplate(for: r.to))
        }
        return t
    }

    static func tidy(_ s: String) -> String {
        var t = s
        t = t.replacingOccurrences(of: #"[ \t]{2,}"#, with: " ", options: .regularExpression)
        t = t.replacingOccurrences(of: #" +([,.!?;:])"#, with: "$1", options: .regularExpression)
        t = t.replacingOccurrences(of: #"([,;:]){2,}"#, with: "$1", options: .regularExpression)
        t = t.replacingOccurrences(of: #" *\n *"#, with: "\n", options: .regularExpression)
        return t.trimmingCharacters(in: .whitespaces)
    }

    private static let pronounI: Set<String> = ["I", "I'm", "I'll", "I've", "I'd", "I’m", "I’ll", "I’ve", "I’d"]

    /// Leading space and first-letter case to fit the text at the cursor.
    static func fitToCursor(_ s: String, context: CursorContext, protected: Set<String>) -> String {
        guard let before = context.before else { return s }
        var t = s
        let prev = before.last
        let trimmedBefore = before.trimmingCharacters(in: .whitespaces)
        let atStart = before.isEmpty || prev == "\n" || trimmedBefore.isEmpty && before.contains("\n")
        let afterSentence = trimmedBefore.last.map { ".!?".contains($0) } ?? true
        let firstWord = String(t.prefix { !$0.isWhitespace && !",.!?;:".contains($0) })

        if atStart || afterSentence {
            if let f = t.first, f.isLowercase { t = f.uppercased() + t.dropFirst() }
        } else if let p = trimmedBefore.last, p.isLetter || p.isNumber || ",;:-–—".contains(p) {
            // Mid-sentence: drop the capital the model gave a sentence start, unless it's a name.
            let restHasCaps = firstWord.dropFirst().contains { $0.isUppercase }
            if let f = t.first, f.isUppercase, !pronounI.contains(firstWord), !restHasCaps, !protected.contains(firstWord) {
                t = f.lowercased() + t.dropFirst()
            }
            // And the period it closed with, if the cursor is mid-text.
            if let a = context.after, let ac = a.first, ac.isLetter || ac.isNumber, t.hasSuffix("."), !t.hasSuffix("..") {
                t.removeLast()
            }
        }
        if let p = prev, !p.isWhitespace, !"([{\"'“‘/@#".contains(p), let f = t.first, !",.!?;:)".contains(f) {
            t = " " + t
        }
        if let a = context.after, let ac = a.first, !ac.isWhitespace, !",.!?;:)]}\"'”’".contains(ac) {
            t += " "
        }
        return t
    }
}
