import Foundation
import CoreGraphics
import ReaderCore

/// 从 Windows SubtitleTrackerTests 的真实输入迁移；时间为独立截图的毫秒时间戳。
final class SubtitleTrackerTests {
    private final class Scenario {
        let tracker: SubtitleTracker
        var output: [String] = []
        var now: Int64 = 0
        var joined: String { output.joined() }

        init(tracker: SubtitleTracker = SubtitleTracker()) { self.tracker = tracker }

        @discardableResult
        func frame(_ text: String, elapsed: Int64 = 200, bufferedSeconds: Double = 0) -> [String] {
            now += elapsed
            let added = tracker.observe(text, at: now, bufferedSeconds: bufferedSeconds)
            output += added
            return added
        }

        func hold(_ text: String) { for _ in 0..<6 { frame(text) } }
    }

    func testStableAndIncremental() {
        var s = Scenario()
        expectTrue(s.frame("大家好。").isEmpty)
        expectEqual(s.frame("大家好。").joined(), "大家好。")
        s.hold("大家好。")
        expectEqual(s.joined, "大家好。")

        s = Scenario()
        let growing = Array("今天我们要前往港口，寻找失踪的同伴。")
        var early = false
        for count in 1...growing.count {
            s.frame(String(growing.prefix(count)))
            if count < growing.count && !s.output.isEmpty { early = true }
        }
        s.hold(String(growing))
        expectTrue(early)
        expectEqual(s.joined, String(growing))
        expectLessThan(s.output.count, growing.count / 2)

        s = Scenario()
        s.frame("今天我们"); s.frame("今天我们")
        for count in 1...4 { s.frame("今天我们" + String(repeating: "去", count: count)) }
        expectFalse(s.output.isEmpty)
        expectLessThanOrEqual(s.now, 1200)
        s.hold("今天我们去去去去")
        expectEqual(s.joined, "今天我们去去去去")

        s = Scenario(); s.hold("好"); expectEqual(s.joined, "好")
        s = Scenario(); s.hold("……！？"); expectTrue(s.output.isEmpty)
    }

    func testReplacementAndBlank() {
        var s = Scenario()
        s.frame("我们出发"); s.frame("我们出发")
        s.frame("等等，有人来了！"); s.frame("等等，有人来了！"); s.hold("等等，有人来了！")
        expectEqual(s.joined, "我们出发等等，有人来了！")
        for (first, second) in [
            ("我知道了。", "我知道你在想什么。"),
            ("请前往港口。", "请前往机场。")
        ] {
            s = Scenario(); s.hold(first); s.hold(second)
            expectEqual(s.joined, first + second)
        }
        s = Scenario(); s.hold("我们出发吧。"); s.frame(""); s.hold("我们出发吧。")
        expectEqual(s.joined, "我们出发吧。")
        for _ in 0..<5 { s.frame("") }
        s.hold("我们出发吧。")
        expectEqual(s.joined, "我们出发吧。我们出发吧。")
        s = Scenario(); s.hold("原有对话仍在这里。"); s.frame("一次错误的新文本。"); s.hold("原有对话仍在这里。")
        expectEqual(s.joined, "原有对话仍在这里。")
    }

    func testPrefixRetreatAndCues() {
        for noise in [1, 2, 5] {
            let s = Scenario(); s.hold("千劫")
            for i in 0..<100 { s.frame(i % 10 < noise ? "千劫\nAB" : "千劫") }
            expectEqual(s.joined, noise == 1 ? "千劫" : "千劫AB")
        }
        for (first, short, last, expected) in [
            ("我知道你在想什么。", "我知道", "我知道你在想什么。", "我知道你在想什么。"),
            ("密码1234", "密码123", "密码1234", "密码1234"),
            ("今天出发，去港口。", "今天出发！", "今天出发去港口！大家集合。", "今天出发，去港口。大家集合。"),
            ("Hello world", "Hello!", "Hello world!", "Hello world")
        ] {
            let s = Scenario(); s.hold(first); for _ in 0..<30 { s.frame(short) }; s.hold(last)
            expectEqual(s.joined, expected); expectEqual(s.tracker.cue, 1)
            s.hold(""); s.hold(short); expectEqual(s.tracker.cue, 2)
        }
        let s = Scenario(); s.frame("HelloX"); s.hold("Hello"); expectEqual(s.joined, "Hello")
        let t = Scenario(); t.hold("准备出发。"); t.frame("准备出发。A"); t.hold("准备出发。大家集合。")
        expectEqual(t.joined, "准备出发。大家集合。")
        let u = Scenario(); u.frame("旧句未播"); u.frame("旧句未播"); u.tracker.discardPending(); u.hold("新画面。")
        u.tracker.discardPending(); u.hold("新画面。"); u.hold("新画面。继续。")
        expectEqual(u.joined, "新画面。继续。")
        let tracker = SubtitleTracker()
        for (i, value) in ["旧句", "旧句", "新句。"].enumerated() { tracker.observe(value, at: Int64(i + 1)) }
        let pair = tracker.observeFragments("新句。", at: 4)
        expectEqual(pair.map(\.cue), [1, 2]); expectEqual(pair.map(\.text), ["旧句", "新句。"])
    }

    func testCorrectionsDoNotReplayButSensitiveChangesDo() {
        var s = Scenario()
        s.hold("今天我们前往港口。"); s.hold("今夭我们前往港口。"); s.hold("今天我们前往港口。")
        expectEqual(s.joined, "今天我们前往港口。")
        s = Scenario(); s.frame("今夭我们前往港口"); s.frame("今天我们前往港口"); s.hold("今天我们前往港口")
        expectEqual(s.joined, "今天我们前往港口")
        s = Scenario(); s.hold("今天我们前往港口。"); s.hold("今天我们将前往港口。")
        s.frame("今天我们将前往港口。那里有人。"); s.hold("今天我们将前往港口。那里有人。")
        expectEqual(s.joined, "今天我们前往港口。那里有人。")
        for (first, second) in [
            ("密码是1234，请牢记。", "密码是1235，请牢记。"),
            ("我们可以进入这个房间。", "我们不可以进入这个房间。"),
            ("速度设置为1.5倍，请确认。", "速度设置为15倍，请确认。"),
            ("速度设置为1.5倍，请确认。", "速度设置为-1.5倍，请确认。"),
            ("速度设置为1.5倍，请确认。", "速度设置为1.5%，请确认。")
        ] {
            s = Scenario(); s.hold(first); s.hold(second)
            expectEqual(s.joined, first + second)
        }
        s = Scenario(); s.hold("大家好。"); s.hold("大家好！")
        expectEqual(s.joined, "大家好。")
        s = Scenario(); s.hold("今天我们前往港口。"); s.frame("今天我们"); s.hold("今天我们前往港口。")
        expectEqual(s.joined, "今天我们前往港口。")
    }

    func testLatinNumbersUnicodeAndReset() {
        var s = Scenario()
        let text = Array("Hello extraordinary123 world.")
        for count in 1...text.count { s.frame(String(text.prefix(count))) }
        s.hold(String(text))
        expectTrue(s.output.joined(separator: " ").contains("extraordinary123"))
        expectEqual(s.joined.replacingOccurrences(of: " ", with: ""), String(text).replacingOccurrences(of: " ", with: ""))
        s = Scenario(); s.hold("请输入 12345678901234567890")
        expectTrue(s.output.contains { $0.contains("12345678901234567890") })
        for source in ["这里发现一个𠮷字之后继续朗读", "你好é世界之后继续朗读", "你好e\u{301}世界之后继续朗读"] {
            s = Scenario()
            let chars = Array(source)
            for count in 1...chars.count { s.frame(String(chars.prefix(count))) }
            s.hold(source)
            expectEqual(s.joined, source)
        }
        s = Scenario(); s.hold("现在准备出发。"); s.tracker.reset(); s.hold("现在准备出发。")
        expectEqual(s.joined, "现在准备出发。现在准备出发。")
        s = Scenario(); s.hold("你 好\r\n世界。")
        expectEqual(s.joined, "你好世界。")
    }

    func testRejectsStaleAndInvalidSamplesWithoutMutatingEvidence() {
        let tracker = SubtitleTracker()
        expectTrue(tracker.observe("不能重复计算稳定证据。", at: 100).isEmpty)
        expectTrue(tracker.observe("不能重复计算稳定证据。", at: 100).isEmpty)
        expectTrue(tracker.observe("不能重复计算稳定证据。", at: 99).isEmpty)
        expectTrue(tracker.observe(String(repeating: "字", count: SubtitleTracker.maximumTextLength + 1), at: 200).isEmpty)
        expectEqual(tracker.error, .textTooLong)
        expectEqual(tracker.currentText, "不能重复计算稳定证据。")
        expectTrue(tracker.observe("无效", at: -1).isEmpty)
        expectEqual(tracker.error, .negativeTimestamp)
        expectEqual(tracker.observe("不能重复计算稳定证据。", at: 200).joined(), "不能重复计算稳定证据。")
        expectNil(tracker.error)
        tracker.reset()
        expectEqual(tracker.currentText, "")
        expectNil(tracker.error)
    }

    func testCombinedEditsAndAppendedTail() {
        let original = Array("今天我们准备前往远方的港口。"), tail = "那里有人在等待。"
        for at in 0..<(original.count - 3) {
            let variants = [
                String(original.prefix(at)) + "夭" + String(original.dropFirst(at + 1)),
                String(original.prefix(at)) + "将" + String(original.dropFirst(at)),
                String(original.prefix(at)) + String(original.dropFirst(at + 1))
            ]
            for changed in variants {
                let s = Scenario(); s.hold(String(original)); s.hold(changed + tail)
                expectEqual(s.joined, String(original) + tail, "内部编辑位置 \(at)：\(changed)")
            }
        }
        for text in ["Hello world, how are you?", "前往B12仓库领取123456号物品", "这里有一个𠮷字，请保持完整", "速度很快但不能重复任何文字"] {
            let chars = Array(text)
            for step in 1...4 {
                let s = Scenario()
                for count in stride(from: step, to: chars.count, by: step) { s.frame(String(chars.prefix(count))) }
                s.hold(text)
                expectEqual(s.joined.filter { $0.isLetter || $0.isNumber }, text.filter { $0.isLetter || $0.isNumber })
            }
        }
    }

    func testPersistentJitterUsesBoundedObservedVoting() {
        let final = "今天我们要去港口找人集合出发"
        var s = Scenario()
        s.frame("今夭我们要去港口"); s.frame("今天我们要去港口找人"); s.frame("今夭我们要去港口找人集合")
        for i in 0..<12 { s.frame(i.isMultiple(of: 2) ? final : final.replacingOccurrences(of: "天", with: "夭")) }
        expectEqual(s.joined.count, final.count)
        expectEqual(String(s.joined.dropFirst(2)), String(final.dropFirst(2)))
        let votedCharacter = s.joined.dropFirst().first
        expectTrue(votedCharacter == "天" || votedCharacter == "夭")

        s = Scenario(); s.frame("今天我们要去港口"); s.frame("今天我们要去港口")
        s.frame("今夭我们要去港口找人"); s.frame("今天我们要去港口找人集合")
        for i in 0..<12 { s.frame(i.isMultiple(of: 2) ? final.replacingOccurrences(of: "天", with: "夭") : final) }
        expectEqual(s.joined, final)

        for frames in [
            ["今夭我们要去港口集合", "今天我们要去港口集合", "今夭我们要去港口集合", "今天我们要去港口集合", "今夭我们要去港口集合", "今天我们要去港口集合"],
            ["今天我们要去港口集合", "今夭我们要去港口集合", "今天我们要去港口集合", "今夭我们要去港口集合", "今天我们要去港口集合", "今天我们要去港口集合"]
        ] {
            s = Scenario(); for frame in frames { s.frame(frame) }; s.hold("今天我们要去港口集合")
            expectEqual(s.joined, "今天我们要去港口集合")
        }
    }

    func testPunctuationChangesDoNotReplayContent() {
        for changed in ["今天我们准备出发！下一站港口。", "今天我们准备出发下一站港口。", "今天我们准备，出发。下一站港口。"] {
            let s = Scenario(); s.hold("今天我们准备出发。"); s.hold(changed)
            expectEqual(s.joined, "今天我们准备出发。下一站港口。")
        }
        let s = Scenario(); s.hold("今天我们准备，出发。"); s.hold("今天我们准备出发！下一站港口。")
        expectEqual(s.joined, "今天我们准备，出发。下一站港口。")
    }

    func testInjectedWordBoundariesRespectTokensAndNaturalEndings() {
        let text = "今天我们准备前往远方港口寻找失踪同伴"
        var calls = 0
        var tracker = SubtitleTracker { _, desired in calls += 1; return min(6, desired) }
        tracker.observe(text, at: 200)
        let first = tracker.observe(text, at: 400)
        expectGreaterThan(calls, 0)
        expectEqual(first.first, String(text.prefix(6)))
        var combined = first.joined()
        for i in 3...8 { combined += tracker.observe(text, at: Int64(i * 200)).joined() }
        expectEqual(combined, text)

        calls = 0
        tracker = SubtitleTracker { _, _ in calls += 1; return 1 }
        tracker.observe("准备出发。", at: 200); tracker.observe("准备出发。", at: 400)
        expectEqual(calls, 0)
        tracker.reset()
        tracker.observe("准备出发", at: 200); tracker.observe("准备出发", at: 400); tracker.observe("准备出发", at: 600)
        expectEqual(calls, 0)
        tracker = SubtitleTracker { _, _ in 0 }; tracker.observe(text, at: 200)
        expectFalse(tracker.observe(text, at: 400).isEmpty)
        tracker = SubtitleTracker { _, _ in 3 }; tracker.observe("extraordinary123 world after", at: 200)
        expectTrue(tracker.observe("extraordinary123 world after", at: 400).isEmpty)
    }

    func testSystemWordBoundaryUsesCharacterOffsets() {
        expectEqual(SubtitleWordBoundary.find("", desired: 10), 0)
        expectEqual(SubtitleWordBoundary.find("准备出发", desired: 0), 0)
        let text = "𠮷字准备前往港口"
        for desired in 1...text.count {
            let boundary = SubtitleWordBoundary.find(text, desired: desired)
            expectGreaterThanOrEqual(boundary, 0)
            expectLessThanOrEqual(boundary, desired)
        }
    }
}
