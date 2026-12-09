import Foundation

public enum SubtitleTrackerError: Error, Equatable, LocalizedError {
    case negativeTimestamp
    case textTooLong

    public var errorDescription: String? {
        switch self {
        case .negativeTimestamp: return "字幕采样时间无效。"
        case .textTooLong: return "自动识别区域文字过多，请缩小到字幕或对话区域后重试。"
        }
    }
}

/// Windows SubtitleTracker 的纯状态机移植。每次调用必须代表独立的新截图。
/// 仅提交已确认文字；采样、取消、背压和语音队列由调用方负责。
/// 所有索引均以 Swift Character 为单位，避免拆开扩展汉字和组合字符。
public final class SubtitleTracker {
    public static let maximumTextLength = 8192
    private static let maximumWait: Int64 = 800
    private static let quietWait: Int64 = 400
    private static let clearWait: Int64 = 600
    private typealias Text = [Character]

    private var observed: Text = []
    private var confirmed: Text = []
    private var replacement: Text = []
    private var submitted = 0
    private var replacementFrames = 0
    private var lastTime: Int64 = -1
    private var changedAt: Int64 = 0
    private var pendingAt: Int64 = -1
    private var blankAt: Int64 = -1
    private var replacementAt: Int64 = 0
    private var ambiguousAt: Int64 = -1
    private var recent: [Text] = []
    private let wordBoundary: ((String, Int) -> Int)?

    public private(set) var currentText = ""
    /// 非空时调用方应暂停自动模式并显示错误；输入不被悄悄截断。
    public private(set) var error: SubtitleTrackerError?

    public init(wordBoundary: ((String, Int) -> Int)? = nil) {
        self.wordBoundary = wordBoundary
    }

    public struct Fragment: Equatable {
        public let cue: Int
        public let text: String
    }
    public private(set) var cue = 0

    public func discardPending() {
        submitted = confirmed.count; pendingAt = -1
        replacement = []; replacementFrames = 0; ambiguousAt = -1
        recent = observed.isEmpty ? [] : [observed]
    }

    public func reset() {
        cue = 0
        observed = []; confirmed = []; replacement = []; currentText = ""
        submitted = 0; replacementFrames = 0
        lastTime = -1; changedAt = 0; pendingAt = -1; blankAt = -1
        replacementAt = 0; ambiguousAt = -1; recent = []; error = nil
    }

    @discardableResult
    public func observe(_ text: String, at milliseconds: Int64, bufferedSeconds: Double = 0) -> [String] {
        observeFragments(text, at: milliseconds, bufferedSeconds: bufferedSeconds).map(\.text)
    }

    public func observeFragments(_ text: String, at milliseconds: Int64, bufferedSeconds: Double = 0) -> [Fragment] {
        error = nil
        guard milliseconds >= 0 else { error = .negativeTimestamp; return [] }
        // 重复/迟到的同一帧不能作为独立的稳定证据。
        guard milliseconds > lastTime else { return [] }
        guard text.utf16.count <= Self.maximumTextLength else { error = .textTooLong; return [] }
        var result: [Fragment] = []
        var next = Self.normalize(text)
        lastTime = milliseconds
        if !Self.hasSpeech(next) { next = [] }
        if next.isEmpty {
            replacement = []; replacementFrames = 0
            if blankAt < 0 { blankAt = milliseconds }
            if !observed.isEmpty && milliseconds - blankAt >= Self.clearWait {
                flush(into: &result)
                observed = []; confirmed = []; currentText = ""; submitted = 0; pendingAt = -1
                ambiguousAt = -1; recent = []
            } else {
                emitReady(at: milliseconds, bufferedSeconds: bufferedSeconds, into: &result)
            }
            return result
        }
        blankAt = -1
        if observed.isEmpty {
            cue += 1
            observed = next; currentText = String(next); changedAt = milliseconds
            remember(next)
            return result
        }
        let observedKey = Self.contentKey(observed)
        let nextKey = Self.contentKey(next)
        if observedKey.count > nextKey.count && observedKey.starts(with: nextKey) {
            // 缺尾不算新字幕。已确认的尾部保留，只有一帧的假尾则舍弃。
            replacement = []; replacementFrames = 0; remember(next)
            confirm(stableCandidate(before: observed, next: next, at: milliseconds), at: milliseconds)
            observed = Self.contentKey(confirmed).count > nextKey.count ? confirmed : next
            currentText = String(observed)
            emitReady(at: milliseconds, bufferedSeconds: bufferedSeconds, into: &result)
            return result
        }
        let confirmedKey = Self.contentKey(confirmed)
        let replacesUnconfirmedTail = !confirmedKey.isEmpty && observedKey.starts(with: confirmedKey) && nextKey.starts(with: confirmedKey)
        if Self.sameCue(observed, next) || replacesUnconfirmedTail {
            replacement = []; replacementFrames = 0
            remember(next)
            let stable = stableCandidate(before: observed, next: next, at: milliseconds)
            confirm(stable, at: milliseconds)
            var continued = nextKey.count > observedKey.count && nextKey.starts(with: observedKey)
            if !continued, let aligned = Self.alignedPrefix(observedKey, nextKey) {
                continued = nextKey.count > aligned
            }
            if continued { changedAt = milliseconds }
            if !observedKey.starts(with: nextKey) || observedKey == nextKey { observed = next }
            currentText = String(observed)
            emitReady(at: milliseconds, bufferedSeconds: bufferedSeconds, into: &result)
            return result
        }

        // 单个损坏帧不会换段；换句需要至少两次相容观测。
        if replacement.isEmpty || !Self.sameCue(replacement, next) {
            replacement = next; replacementFrames = 1; replacementAt = milliseconds
            emitReady(at: milliseconds, bufferedSeconds: bufferedSeconds, into: &result)
            return result
        }
        let length = Self.commonPrefix(Self.contentKey(replacement), nextKey)
        replacementFrames += 1
        let newStable = Array(next.prefix(Self.rawBoundary(next, keyLength: length)))
        if replacementFrames >= 2 && Self.hasSpeech(newStable) {
            flush(into: &result)
            cue += 1
            observed = next; currentText = String(next); confirmed = []; submitted = 0; pendingAt = -1
            changedAt = replacement == next ? replacementAt : milliseconds
            ambiguousAt = -1; recent = []; remember(replacement); remember(next)
            replacement = []; replacementFrames = 0
            confirm(newStable, at: milliseconds)
            emitReady(at: milliseconds, bufferedSeconds: bufferedSeconds, into: &result)
        } else {
            replacement = next
        }
        return result
    }

    private func remember(_ text: Text) {
        recent.append(text)
        if recent.count > 6 { recent.removeFirst() }
    }

    private func stableCandidate(before: Text, next: Text, at now: Int64) -> Text {
        let oldKey = Self.contentKey(before), newKey = Self.contentKey(next)
        let prefix = Self.commonPrefix(oldKey, newKey)
        let plain = Array(next.prefix(Self.rawBoundary(next, keyLength: prefix)))
        if prefix == min(oldKey.count, newKey.count) { ambiguousAt = -1; return plain }
        guard let endpoint = Self.alignedPrefix(oldKey, newKey) else { return plain }
        let aligned = Array(next.prefix(Self.rawBoundary(next, keyLength: endpoint)))
        // 已确认前缀可以跨越闪烁错字，避免后续稳定字符一直堵塞。
        if Self.contentKey(confirmed).count > prefix && Self.sameCue(confirmed, aligned) {
            let mapped = Self.mapSubmitted(confirmed, aligned, position: confirmed.count)
            ambiguousAt = -1
            return confirmed + Array(aligned.dropFirst(mapped))
        }
        if ambiguousAt < 0 { ambiguousAt = now }
        if now - ambiguousAt < Self.maximumWait { return plain }

        // 有限窗口只在实际观测过的字串间投票，平票使用较新的版本。
        let suffix = Self.commonSuffix(oldKey, Array(newKey.prefix(endpoint)), prefix: prefix)
        let newEnd = endpoint - suffix
        let anchor = Array(newKey[newEnd..<(newEnd + min(3, suffix))])
        var votes: [String: Int] = [:]
        var winner = String(newKey[prefix..<newEnd])
        var candidates: [String] = []
        let commonStart = Array(newKey.prefix(prefix))
        for sample in recent {
            let key = Self.contentKey(sample)
            guard key.count >= prefix && key.starts(with: commonStart) else { continue }
            let last = min(prefix + 2, key.count - anchor.count)
            guard last >= prefix else { continue }
            for at in prefix...last {
                if Array(key[at..<(at + anchor.count)]) == anchor {
                    let value = String(key[prefix..<at])
                    votes[value, default: 0] += 1
                    candidates.append(value)
                    break
                }
            }
        }
        var best = 0
        for value in candidates {
            let count = votes[value, default: 0]
            if count >= best { best = count; winner = value }
        }
        ambiguousAt = -1
        let start = Self.rawStart(next, keyIndex: newEnd)
        let end = Self.rawBoundary(next, keyLength: endpoint)
        return Array(next.prefix(Self.rawStart(next, keyIndex: prefix))) + Array(winner) + Array(next[start..<end])
    }

    private func confirm(_ stable: Text, at now: Int64) {
        if stable.isEmpty || confirmed.starts(with: stable) { return }
        let oldKey = Self.contentKey(confirmed), stableKey = Self.contentKey(stable)
        if oldKey.count > stableKey.count && oldKey.starts(with: stableKey) { return }
        if confirmed.isEmpty || stable.starts(with: confirmed) {
            confirmed = stable
        } else if Self.sameCue(confirmed, stable) {
            submitted = Self.mapSubmitted(confirmed, stable, position: submitted)
            confirmed = stable
        } else { return }
        if submitted < confirmed.count && pendingAt < 0 { pendingAt = now }
    }

    private func emitReady(at now: Int64, bufferedSeconds: Double, into result: inout [Fragment]) {
        let quiet = now - changedAt >= Self.quietWait
        while submitted < confirmed.count {
            let pending = Array(confirmed.dropFirst(submitted))
            let target = bufferedSeconds >= 0.8 ? 16 : 12
            var end = Self.phraseEnd(pending, target: target)
            if end == 0 {
                let deadline = pendingAt >= 0 && now - pendingAt >= Self.maximumWait
                if quiet && coversObservation() {
                    end = pending.count
                } else if pending.count >= target {
                    end = adjustedWordBoundary(pending, safeEnd: Self.safeBoundary(pending, desired: target))
                } else if deadline {
                    end = adjustedWordBoundary(pending, safeEnd: Self.safeBoundary(pending, desired: pending.count))
                }
            }
            if end == 0 { break }
            emit(end, into: &result)
            // 剩余文字沿用最老文字的期限，不因提交前一个片段重新计时。
        }
        if submitted >= confirmed.count { pendingAt = -1 }
    }

    private func adjustedWordBoundary(_ text: Text, safeEnd: Int) -> Int {
        guard safeEnd > 0, let wordBoundary else { return safeEnd }
        let suggested = wordBoundary(String(text), safeEnd)
        guard suggested > 0 && suggested <= safeEnd else { return safeEnd }
        let checked = Self.safeBoundary(text, desired: suggested)
        return checked > 0 ? checked : safeEnd
    }

    private func coversObservation() -> Bool {
        let a = Self.contentKey(confirmed), b = Self.contentKey(observed)
        return a == b || Self.alignedPrefix(a, b) == b.count
    }

    private func emit(_ length: Int, into result: inout [Fragment]) {
        let fragment = String(confirmed[submitted..<(submitted + length)]).trimmingCharacters(in: .whitespacesAndNewlines)
        submitted += length
        if Self.hasSpeech(Array(fragment)) { result.append(Fragment(cue: cue, text: fragment)) }
    }

    private func flush(into result: inout [Fragment]) {
        if submitted < confirmed.count { emit(confirmed.count - submitted, into: &result) }
        pendingAt = -1
    }

    private static func phraseEnd(_ text: Text, target: Int) -> Int {
        let limit = min(text.count, target + 8)
        for i in 0..<limit {
            guard "，,。！？!?；;：:".contains(text[i]) else { continue }
            if ",:：".contains(text[i]) && i > 0 && i + 1 < text.count
                && text[i - 1].isNumber && text[i + 1].isNumber { continue }
            var end = i + 1
            while end < text.count && "。！？!?\"”’')）】]".contains(text[end]) { end += 1 }
            return end
        }
        for i in 0..<limit where text[i] == "." && (i + 1 == text.count || text[i + 1].isWhitespace) {
            if i > 0 && isASCIIWord(text[i - 1]) { continue }
            return i + 1
        }
        return 0
    }

    private static func safeBoundary(_ text: Text, desired: Int) -> Int {
        var at = min(desired, text.count)
        while at > 0 {
            let left = text[at - 1]
            let growingToken = at == text.count && isASCIIWord(left)
            let middleToken = at < text.count && isASCIIWord(left) && isASCIIWord(text[at])
            if !growingToken && !middleToken { return at }
            at -= 1
        }
        return 0
    }

    private static func isASCIIWord(_ char: Character) -> Bool {
        guard let value = char.asciiValue else { return false }
        return (65...90).contains(value) || (97...122).contains(value) || (48...57).contains(value)
            || "'._-/:+%".contains(char)
    }

    private static func sameCue(_ before: Text, _ after: Text) -> Bool {
        if before == after || before.starts(with: after) || after.starts(with: before) { return true }
        let a = contentKey(before), b = contentKey(after)
        return a.starts(with: b) || b.starts(with: a) || alignedPrefix(a, b) != nil
    }

    /// 只容忍有足够共同后缀的 1～2 字内部编辑；结尾、数字、否定词按新段处理。
    private static func alignedPrefix(_ before: Text, _ after: Text) -> Int? {
        guard before.count >= 6 else { return nil }
        let first = max(1, before.count - 2), last = min(after.count, before.count + 2)
        guard first <= last else { return nil }
        var best = 3
        var endpoint: Int?
        for size in first...last {
            let prefix = Array(after.prefix(size))
            let common = commonPrefix(before, prefix)
            let suffix = commonSuffix(before, prefix, prefix: common)
            guard suffix >= 2 else { continue }
            let oldCount = before.count - common - suffix, newCount = size - common - suffix
            let edits = max(oldCount, newCount)
            guard edits > 0 && edits <= 2 && edits < best else { continue }
            guard !sensitive(before, start: common, length: oldCount)
                && !sensitive(prefix, start: common, length: newCount) else { continue }
            best = edits; endpoint = size
        }
        return endpoint
    }

    private static func sensitive(_ text: Text, start: Int, length: Int) -> Bool {
        for i in start..<(start + length) {
            if text[i].isNumber || "不没未无勿别非否".contains(text[i]) || numericPunctuation(text, at: i) { return true }
        }
        return false
    }

    private static func mapSubmitted(_ before: Text, _ after: Text, position: Int) -> Int {
        if position == 0 { return 0 }
        let keyPosition = contentKey(Array(before.prefix(position))).count
        let oldKey = contentKey(before), newKey = contentKey(after)
        return rawBoundary(after, keyLength: mapKeyPosition(oldKey, newKey, position: keyPosition))
    }

    private static func mapKeyPosition(_ before: Text, _ after: Text, position: Int) -> Int {
        let aligned = alignedPrefix(before, after).map { Array(after.prefix($0)) } ?? after
        let prefix = commonPrefix(before, aligned)
        if position <= prefix { return position }
        let suffix = commonSuffix(before, aligned, prefix: prefix)
        let oldEnd = before.count - suffix, newEnd = aligned.count - suffix
        let mapped = position >= oldEnd ? newEnd + position - oldEnd : min(newEnd, position)
        return max(0, min(after.count, mapped))
    }

    private static func rawBoundary(_ text: Text, keyLength: Int) -> Int {
        if keyLength <= 0 { return 0 }
        var count = 0, at = 0
        while at < text.count {
            if isContent(text, at: at) {
                count += 1
                if count == keyLength { at += 1; break }
            }
            at += 1
        }
        while at < text.count && !isContent(text, at: at) { at += 1 }
        return at
    }

    private static func rawStart(_ text: Text, keyIndex: Int) -> Int {
        var count = 0
        for at in text.indices where isContent(text, at: at) {
            if count == keyIndex { return at }
            count += 1
        }
        return text.count
    }

    private static func isContent(_ text: Text, at: Int) -> Bool {
        let char = text[at]
        // C# 将代理对纳入内容键。Swift 按完整字素保留非 BMP 字符。
        return char.isLetter || char.isNumber || char.unicodeScalars.contains { $0.value > 0xFFFF }
            || numericPunctuation(text, at: at)
            || (char == " " && at > 0 && at + 1 < text.count && isASCIIWord(text[at - 1]) && isASCIIWord(text[at + 1]))
    }

    private static func numericPunctuation(_ text: Text, at: Int) -> Bool {
        let char = text[at]
        let left = at > 0 && text[at - 1].isNumber
        let right = at + 1 < text.count && text[at + 1].isNumber
        if ".,，:：/".contains(char) { return left && right }
        if char == "%" || char == "％" { return left }
        return (char == "-" || char == "+" || char == "−") && right
    }

    private static func commonPrefix(_ a: Text, _ b: Text) -> Int {
        var count = 0
        while count < min(a.count, b.count) && a[count] == b[count] { count += 1 }
        return count
    }

    private static func commonSuffix(_ a: Text, _ b: Text, prefix: Int) -> Int {
        var count = 0
        while count < a.count - prefix && count < b.count - prefix
            && a[a.count - count - 1] == b[b.count - count - 1] { count += 1 }
        return count
    }

    private static func contentKey(_ text: Text) -> Text {
        text.indices.filter { isContent(text, at: $0) }.map { text[$0] }
    }

    private static func hasSpeech(_ text: Text) -> Bool {
        text.contains { $0.isLetter || $0.isNumber }
    }

    private static func normalize(_ text: String) -> Text {
        // 删除 OCR 的不可见分隔符后，按字素切分；不使用 UTF-16 偏移切片。
        let scalars = text.unicodeScalars.filter { ![0, 0x200B, 0x200C, 0x200D, 0xFEFF].contains($0.value) }
        var result: Text = []
        var whitespace = false
        for char in String(String.UnicodeScalarView(scalars)) {
            if char.isWhitespace { whitespace = !result.isEmpty; continue }
            if whitespace, let last = result.last, isASCIIWord(last), isASCIIWord(char) { result.append(" ") }
            result.append(char)
            whitespace = false
        }
        return result
    }
}
