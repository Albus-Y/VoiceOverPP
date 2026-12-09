import Foundation

public struct SpeechPart: Equatable {
    public let text: String
    public let english: Bool
    public let supportsFallback: Bool
    public init(text: String, english: Bool, supportsFallback: Bool = true) {
        self.text = text; self.english = english; self.supportsFallback = supportsFallback
    }
}

public enum TextPlan {
    private enum Script { case chinese, latin, other }
    private static let latin = try! NSRegularExpression(pattern: #"^\p{sc=Latin}$"#)
    private static let abbreviation = try! NSRegularExpression(pattern: #"(?i)(?:\b(?:Mr|Mrs|Ms|Dr|Prof|Sr|Jr|St|vs|etc)|\b(?:[A-Za-z]\.)*[A-Za-z])\.$"#)

    public static func sentences(_ text: String) -> [String] {
        let chars = Array(text.filter { $0 != "\0" })
        let closers = "。！？!?\"”’')）】]"
        var result: [String] = [], current = "", index = 0, length = 0
        while index < chars.count {
            let char = chars[index]
            current.append(char); length += 1; index += 1
            var boundary = "。！？!?\n；;".contains(char)
            if char == ".", index == chars.count || chars[index].isWhitespace || closers.contains(chars[index]) {
                boundary = abbreviation.firstMatch(in: current, range: NSRange(current.startIndex..., in: current)) == nil
            }
            if boundary || length >= 240 || (length >= 100 && (char.isWhitespace || "，,、".contains(char))) {
                while index < chars.count, closers.contains(chars[index]) { current.append(chars[index]); index += 1 }
                let sentence = current.trimmingCharacters(in: .whitespacesAndNewlines)
                if !sentence.isEmpty { result.append(sentence) }
                current = ""; length = 0
            }
        }
        let tail = current.trimmingCharacters(in: .whitespacesAndNewlines)
        if !tail.isEmpty { result.append(tail) }
        return result
    }

    private static func script(_ char: Character, after current: Script, autoEnglish: Bool) -> Script {
        guard let base = char.unicodeScalars.first else { return current }
        let code = base.value
        if (65...90).contains(code) || (97...122).contains(code) { return autoEnglish ? .latin : .chinese }
        if current == .latin, char.isWhitespace || (48...57).contains(code) || ".,!?;:'\"()-/+_%@#&=".contains(char) { return .latin }
        switch base.properties.generalCategory {
        case .nonspacingMark, .enclosingMark, .spacingMark: return current
        default: break
        }
        if code == 0x3005 || code == 0x303B || code == 0x16FE3 || (0x3400...0x4DBF).contains(code)
            || (0x4E00...0x9FFF).contains(code) || (0xF900...0xFAFF).contains(code)
            || (0x20000...0x2EE5F).contains(code) || (0x2F800...0x2FA1F).contains(code)
            || (0x30000...0x323AF).contains(code) { return .chinese }
        if char.isLetter {
            let letter = String(base)
            if latin.firstMatch(in: letter, range: NSRange(letter.startIndex..., in: letter)) != nil {
                return autoEnglish ? .latin : .chinese
            }
            return .other
        }
        return .chinese
    }

    public static func parts(_ text: String, autoEnglish: Bool = true) -> [SpeechPart] {
        var parts: [SpeechPart] = [], current = "", language = Script.chinese, length = 0
        func flush() {
            if !current.isEmpty { parts.append(SpeechPart(text: current, english: language == .latin, supportsFallback: language != .other)) }
            current = ""; length = 0
        }
        for char in text where char != "\0" {
            let next = script(char, after: language, autoEnglish: autoEnglish)
            if next != language || length >= 180 { flush() }
            language = next; current.append(char); length += 1
        }
        flush()
        return parts
    }
}
