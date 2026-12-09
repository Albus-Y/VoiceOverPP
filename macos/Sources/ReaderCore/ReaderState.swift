import Foundation
import CoreGraphics

public enum OcrEngine: String, Codable, CaseIterable, Sendable {
    case vision, tiny, small

    public var title: String {
        switch self {
        case .vision: return "Apple Vision"
        case .tiny: return "Tiny"
        case .small: return "Small"
        }
    }
}

/// 使用 Quartz 全局逻辑坐标；屏幕布局签名防止显示器变化后误读。
public struct ReadingRegion: Codable, Equatable, Sendable {
    public var x: Double
    public var y: Double
    public var width: Double
    public var height: Double
    public var layout: String

    public init(rect: CGRect, layout: String) {
        x = rect.minX; y = rect.minY; width = rect.width; height = rect.height
        self.layout = layout
    }

    public var rect: CGRect { CGRect(x: x, y: y, width: width, height: height) }
    public var isValid: Bool {
        [x, y, width, height].allSatisfy(\.isFinite) && width >= 8 && height >= 8 && !layout.isEmpty
    }
}

public enum CopyShortcut: String, Codable, CaseIterable, Sendable {
    case commandC = "Command+C", controlInsert = "Ctrl+Insert", controlC = "Ctrl+C"
}

public struct ReaderSettings: Codable, Sendable {
    public var copyShortcut: CopyShortcut = .commandC
    public var engine: OcrEngine = .tiny
    public var chineseVoice = "com.apple.voice.compact.zh-CN.Tingting"
    public var englishVoice = "com.apple.voice.compact.en-US.Samantha"
    // 显示实际系统 rate，不伪装为 Windows 倍速。
    public var speechRate: Float = 0.6
    public var englishRate: Float = 0.5
    public var volume: Float = 0.7
    public var autoEnglish = true
    public var manualRegion: ReadingRegion?

    public init() {}

    private enum CodingKeys: String, CodingKey {
        case copyShortcut, engine, chineseVoice, englishVoice, speechRate, englishRate, volume, autoEnglish, manualRegion
    }

    public init(from decoder: Decoder) throws {
        self.init()
        let values = try decoder.container(keyedBy: CodingKeys.self)
        copyShortcut = CopyShortcut(rawValue: try values.decodeIfPresent(String.self, forKey: .copyShortcut) ?? "") ?? .commandC
        if let saved = try values.decodeIfPresent(String.self, forKey: .engine), let known = OcrEngine(rawValue: saved) { engine = known }
        chineseVoice = try values.decodeIfPresent(String.self, forKey: .chineseVoice) ?? chineseVoice
        englishVoice = try values.decodeIfPresent(String.self, forKey: .englishVoice) ?? englishVoice
        speechRate = try values.decodeIfPresent(Float.self, forKey: .speechRate) ?? 0.6
        englishRate = try values.decodeIfPresent(Float.self, forKey: .englishRate) ?? 0.5
        volume = try values.decodeIfPresent(Float.self, forKey: .volume) ?? 0.7
        autoEnglish = try values.decodeIfPresent(Bool.self, forKey: .autoEnglish) ?? true
        manualRegion = try values.decodeIfPresent(ReadingRegion.self, forKey: .manualRegion)
        sanitize()
    }

    public mutating func sanitize() {
        speechRate = speechRate.isFinite ? min(1, max(0.1, speechRate)) : 0.6
        englishRate = englishRate.isFinite ? min(1, max(0.1, englishRate)) : 0.5
        volume = volume.isFinite ? min(1, max(0, volume)) : 0.7
        // 无效固定区域交给 UI 明确要求重选，不能静默退回全屏。
    }
}

public enum ReaderCommand: Equatable, Sendable {
    case copy, select, readRegion, setRegion, autoSelect, autoPause, pause, stop, previous, next
}

public enum AutomaticState: Equatable {
    case stopped, running, paused
}

/// 所有状态只在 UI actor 操作；代号同时用于丢弃异步复制/截图/OCR 的迟到结果。
public struct ReaderState {
    public private(set) var generation: UInt64 = 0
    public private(set) var automatic: AutomaticState = .stopped
    public private(set) var subtitleSpeechPaused = false
    public private(set) var autoRegion: ReadingRegion?
    public private(set) var replayText = ""
    public private(set) var locked = false
    public private(set) var selectionOrigin: AutomaticState?

    // nil 表示当前没有插读；false 表示结束后保持暂停。
    public private(set) var interludeReturnsToRunning: Bool?

    public init() {}

    public mutating func setAutoRegion(_ region: ReadingRegion) {
        _ = beginManual()
        autoRegion = region
    }
    public mutating func beginInterlude() {
        guard automatic != .stopped else { return }
        if interludeReturnsToRunning == nil { interludeReturnsToRunning = automatic == .running }
        automatic = .paused
    }
    public mutating func toggleSubtitleSpeech() {
        guard automatic == .running, interludeReturnsToRunning == nil else { return }
        subtitleSpeechPaused.toggle()
    }
    public mutating func finishInterlude() {
        guard let resume = interludeReturnsToRunning else { return }
        interludeReturnsToRunning = nil
        automatic = resume && !locked ? .running : .paused
    }

    @discardableResult
    public mutating func invalidate() -> UInt64 {
        generation &+= 1
        return generation
    }

    public func accepts(_ token: UInt64) -> Bool { token == generation && !locked }

    public mutating func beginManual() -> UInt64 {
        automatic = .stopped
        subtitleSpeechPaused = false
        interludeReturnsToRunning = nil
        selectionOrigin = nil
        return invalidate()
    }

    public mutating func didStartManual(_ text: String) {
        if !text.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty { replayText = text }
    }

    public mutating func stop() { _ = beginManual() }

    public mutating func startAuto(_ region: ReadingRegion) -> UInt64 {
        autoRegion = region
        subtitleSpeechPaused = false
        interludeReturnsToRunning = nil
        automatic = .running
        selectionOrigin = nil
        return invalidate()
    }

    public mutating func pauseAuto() {
        interludeReturnsToRunning = nil
        if automatic != .stopped { automatic = .paused }
        if selectionOrigin == .running { selectionOrigin = .paused }
        _ = invalidate()
    }

    public mutating func resumeAuto() -> UInt64? {
        guard automatic == .paused, autoRegion != nil, !locked else { return nil }
        automatic = .running
        return invalidate()
    }

    public mutating func beginAutoSelection() {
        if selectionOrigin == nil { selectionOrigin = automatic }
        if automatic == .running { automatic = .paused }
        _ = invalidate()
    }

    public mutating func cancelAutoSelection() {
        if let origin = selectionOrigin { automatic = locked && origin == .running ? .paused : origin }
        selectionOrigin = nil
        _ = invalidate()
    }

    public mutating func setLocked(_ value: Bool) {
        locked = value
        if value {
            interludeReturnsToRunning = nil
            if automatic != .stopped { automatic = .paused }
            if selectionOrigin == .running { selectionOrigin = .paused }
            _ = invalidate()
        }
    }
}
