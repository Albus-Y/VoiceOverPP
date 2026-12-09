import Foundation
import ReaderCore

final class InputAndSettingsTests {
    func testPhysicalCapsAndPairedRelease() {
        var state = HotkeyState()
        expectFalse(state.key(8, down: true).consume)
        expectFalse(state.caps(true, at: 0))
        expectEqual(state.key(8, down: true).command, .copy)
        expectNil(state.key(8, down: true, repeated: true).command)
        expectTrue(state.key(8, down: true, repeated: true).consume)
        expectFalse(state.caps(false, at: 0.2))
        expectTrue(state.copyChordHeld)
        expectTrue(state.key(8, down: false).consume)
        expectFalse(state.copyChordHeld)
        expectFalse(state.key(8, down: false).consume)
        expectFalse(state.key(8, down: true).consume)
        _ = state.caps(true, at: 1)
        expectEqual(state.key(0, down: true, shift: true).command, .setRegion)
        _ = state.key(0, down: false)
        expectEqual(state.key(12, down: true, shift: true).command, .autoSelect)
        _ = state.key(12, down: false)
        expectEqual(state.key(12, down: true).command, .autoPause)
        _ = state.key(12, down: false)
        expectFalse(state.key(8, down: true, shift: true).consume)
        expectFalse(state.key(8, down: true, otherModifiers: true).consume)
        expectFalse(state.key(99, down: true).consume)
        for fn in [false, true] {
            for (code, command): (UInt16, ReaderCommand) in [(123, .previous), (124, .next)] {
                expectFalse(state.key(code, down: true, shift: true, function: fn).consume)
                expectFalse(state.key(code, down: true, function: fn, otherModifiers: true).consume)
                expectEqual(state.key(code, down: true, function: fn).command, command)
                expectNil(state.key(code, down: true, repeated: true, function: fn).command)
                expectTrue(state.key(code, down: false, function: fn).consume)
            }
        }
        expectFalse(state.key(8, down: true, function: true).consume)
        state.reset()
        expectFalse(state.key(123, down: true, function: true).consume)
        expectFalse(state.capsDown)
        expectFalse(state.key(12, down: false).consume)
    }
    func testSystemShortcutsPassThrough() {
        for held in [false, true] {
            var state = HotkeyState()
            if held { _ = state.caps(true, at: 0) }
            for key: UInt16 in [24, 27, 28, 48, 123, 124] {
                let event = state.key(key, down: true, otherModifiers: true)
                expectFalse(event.consume); expectNil(event.command)
                expectFalse(state.key(key, down: false, otherModifiers: true).consume)
            }
        }
    }
    func testCapsDoubleTapAndChordIsolation() {
        var state = HotkeyState()
        _ = state.caps(true, at: 0)
        expectFalse(state.caps(false, at: 0.1))
        _ = state.caps(true, at: 0.2)
        expectTrue(state.caps(false, at: 0.3))
        expectFalse(state.caps(false, at: 0.31))
        _ = state.caps(true, at: 1)
        _ = state.key(8, down: true)
        _ = state.key(8, down: false)
        expectFalse(state.caps(false, at: 1.1))
        _ = state.caps(true, at: 1.2)
        expectFalse(state.caps(false, at: 1.3))
        _ = state.caps(true, at: 2)
        expectFalse(state.caps(false, at: 2.1))
    }
    func testSettingsMigrationAndInvalidRegion() {
        do {
            let settings = try JSONDecoder().decode(ReaderSettings.self, from: Data(#"{"engine":"future","speechRate":99,"volume":-1}"#.utf8))
            expectEqual(settings.engine, .tiny)
            let fresh = ReaderSettings()
            let missing = try JSONDecoder().decode(ReaderSettings.self, from: Data("{}".utf8))
            for defaults in [fresh, missing] {
                expectEqual(defaults.engine, .tiny)
                expectEqual(defaults.chineseVoice, "com.apple.voice.compact.zh-CN.Tingting")
                expectEqual(defaults.englishVoice, "com.apple.voice.compact.en-US.Samantha")
            }
            let explicit = try JSONDecoder().decode(ReaderSettings.self, from: Data(#"{"engine":"vision","chineseVoice":"","englishVoice":"my-voice"}"#.utf8))
            expectEqual(explicit.engine, .vision)
            expectEqual(explicit.chineseVoice, "")
            expectEqual(explicit.englishVoice, "my-voice")
            expectEqual(settings.copyShortcut, .commandC)
            var copy = settings; copy.copyShortcut = .controlInsert
            let restored = try JSONDecoder().decode(ReaderSettings.self, from: JSONEncoder().encode(copy))
            expectEqual(restored.copyShortcut, .controlInsert)
            let unknown = try JSONDecoder().decode(ReaderSettings.self, from: Data(#"{"copyShortcut":"unknown"}"#.utf8))
            expectEqual(unknown.copyShortcut, .commandC)
            expectEqual(settings.speechRate, 1)
            expectEqual(settings.volume, 0)
            expectEqual(settings.englishRate, 0.5)
            // 快捷键现在由有效权限决定；旧开、关字段均不影响其他偏好，也不再保存。
            for flag in [false, true] {
                let legacy = try JSONDecoder().decode(ReaderSettings.self, from: Data("{\"hotkeysEnabled\":\(flag),\"engine\":\"small\"}".utf8))
                expectEqual(legacy.engine, .small)
                let saved = try JSONSerialization.jsonObject(with: JSONEncoder().encode(legacy)) as? [String: Any]
                expectNotNil(saved); expectNil(saved?["hotkeysEnabled"])
            }
            expectTrue(settings.autoEnglish)
            var invalid = ReaderSettings()
            invalid.manualRegion = ReadingRegion(rect: CGRect(x: -100, y: 0, width: 0, height: 5), layout: "old")
            invalid.sanitize()
            let decoded = try JSONDecoder().decode(ReaderSettings.self, from: JSONEncoder().encode(invalid))
            expectNotNil(decoded.manualRegion, "损坏固定区域不能变成全屏")
            expectFalse(decoded.manualRegion!.isValid)
        } catch { expectTrue(false, "设置解码失败") }
    }
    func testSpeechPlanningPreservesTextAndDecimals() {
        expectEqual(TextPlan.sentences("价格 3.14 元。Hello!再见"), ["价格 3.14 元。", "Hello!", "再见"])
        expectEqual(TextPlan.sentences("\n \n"), [])
        let text = "中文 Hello 123，世界👨‍👩‍👧‍👦！"
        let parts = TextPlan.parts(text)
        expectEqual(parts.map(\.text).joined(), text)
        expectEqual(parts.map(\.english), [false, true, false])
        expectEqual(TextPlan.parts("123").first?.english, false)
        for word in ["É", "E\u{301}", "Ａ", "Ǣ"] {
            let planned = TextPlan.parts("中" + word + "中")
            expectEqual(planned.map(\.english), [false, true, false])
            expectEqual(planned.map(\.text).joined(), "中" + word + "中")
        }
        expectEqual(TextPlan.parts("Levent Alpöge").map(\.english), [true])
        expectEqual(TextPlan.parts("甲Ω中").map(\.supportsFallback), [true, false, true])
        expectEqual(TextPlan.parts("AΩB", autoEnglish: false).map(\.supportsFallback), [true, false, true])
        expectEqual(TextPlan.sentences("Dr. Smith is here. Next sentence!"), ["Dr. Smith is here.", "Next sentence!"])
        expectEqual(TextPlan.sentences("值为 3.14；“对吗？！”结束。"), ["值为 3.14；", "“对吗？！”", "结束。"])
        let long = String(repeating: "甲", count: 1100)
        let sentences = TextPlan.sentences(long)
        expectEqual(sentences.map(\.count), [240, 240, 240, 240, 140])
        expectEqual(sentences.joined(), long)
    }
}
