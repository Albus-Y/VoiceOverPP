import Foundation
#if canImport(NaturalLanguage)
import NaturalLanguage
#endif

/// 使用系统中文分词，输入和返回值均为 Character 数量；不安装或下载模型。
public enum SubtitleWordBoundary {
    public static func find(_ text: String, desired: Int) -> Int {
        let limit = min(max(0, desired), text.count)
        guard limit > 0 else { return 0 }
#if canImport(NaturalLanguage)
        let tokenizer = NLTokenizer(unit: .word)
        tokenizer.setLanguage(.simplifiedChinese)
        tokenizer.string = text
        let target = text.index(text.startIndex, offsetBy: limit)
        var boundary = limit
        tokenizer.enumerateTokens(in: text.startIndex..<text.endIndex) { range, _ in
            if range.lowerBound < target && target < range.upperBound {
                boundary = text.distance(from: text.startIndex, to: range.lowerBound)
                return false
            }
            return range.lowerBound < target
        }
        return boundary
#else
        return limit
#endif
    }
}
