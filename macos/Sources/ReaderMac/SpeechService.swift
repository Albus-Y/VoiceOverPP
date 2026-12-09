import AppKit
import AVFoundation
import ReaderCore

@MainActor
final class SpeechService: NSObject, AVAudioPlayerDelegate {
    var onStatus: ((String) -> Void)?
    var onManualStarted: ((String) -> Void)?
    var onWarning: ((String) -> Void)?
    var onFailure: ((String) -> Void)?
    var settings = ReaderSettings()
    private var sessionSettings = ReaderSettings()
    private(set) var paused = false
    private(set) var automatic = false
    var onProgress: ((Int, Int, Int) -> Void)?
    // 当前片段开始播放后只预合成接下来的一段，中文与英文交替时无需等待重新合成。
    private final class PreparedAudio {
        let utterance: AVSpeechUtterance
        var result: Result<Data?, Error>?
        var consume: ((Result<Data?, Error>) -> Void)?
        init(_ utterance: AVSpeechUtterance) { self.utterance = utterance }
    }
    private var prepared: PreparedAudio?
    private let renderer: SpeechRendering
    private var player: AVAudioPlayer?
    private var playbackStarted = false
    private var missedSubtitleParts = 0
    private var missedManualParts: [Int: Int] = [:]
    private typealias QueuedPart = (part: SpeechPart, index: Int, replay: Bool)
    private var pending: [QueuedPart] = []
    // 只记已交给语音或已跳过的部分；新字幕即使大量排队也不挤掉当前的上一条。
    private var cueHistory: [(cue: Int, parts: [SpeechPart], characters: Int)] = []
    private var forgottenThrough = 0
    private var historyCharacters = 0
    private var pendingIndex = 0
    private var active: QueuedPart?
    private var activePartNumber = 0
    private var token: UInt64 = 0
    private var skippedCue = 0
    private(set) var playingCue: Int?
    private var completed: (() -> Void)?
    var bufferedSeconds: Double { Double(characterCount) / (12 * Double(max(0.1, sessionSettings.speechRate))) }
    private var fullText = ""
    private var bilingualTest = false
    private var manualStarted = false
    private var historyDelivered = false
    private var sentences: [String] = []
    private var sentenceIndex = 0
    private var characterCount = 0
    private let characterLimit = 500_000

    init(renderer: SpeechRendering? = nil) {
        self.renderer = renderer ?? SpeechAudioRenderer()
        super.init()
    }

    static var voices: [AVSpeechSynthesisVoice] { AVSpeechSynthesisVoice.speechVoices() }
    static func voice(identifier: String, language: String) -> AVSpeechSynthesisVoice? {
        // 某些系统在标识无效时仍返回全局声音，而不是 nil。
        if !identifier.isEmpty, let selected = AVSpeechSynthesisVoice(identifier: identifier), selected.identifier == identifier {
            return selected
        }
        return AVSpeechSynthesisVoice(language: language)
    }
    var isPlaying: Bool { !paused && (active != nil || pendingIndex < pending.count) }

    func stop() {
        token &+= 1
        skippedCue = 0; playingCue = nil; completed = nil
        cueHistory.removeAll(); forgottenThrough = 0; historyCharacters = 0
        pending.removeAll()
        pendingIndex = 0
        cancelAudio()
        characterCount = 0
        paused = false
        automatic = false; bilingualTest = false
        historyDelivered = false; manualStarted = false
        missedSubtitleParts = 0; missedManualParts.removeAll()
        onProgress?(0, 0, 0)
    }

    func read(_ text: String, remember: Bool = true, bilingual: Bool = false, onFinished: (() -> Void)? = nil) {
        stop()
        sessionSettings = settings
        bilingualTest = bilingual
        completed = onFinished
        historyDelivered = !remember
        fullText = text
        sentences = TextPlan.sentences(text)
        sentenceIndex = 0
        enqueueSentences(from: 0)
    }

    func beginAutomatic(paused: Bool = false) {
        stop()
        sessionSettings = settings
        automatic = true
        self.paused = paused
    }

    @discardableResult
    func append(_ text: String, cue: Int = 1) -> Bool {
        guard automatic else { return false }
        guard cue > skippedCue else { return true }
        guard text.count <= 8192, characterCount + text.count <= characterLimit else {
            pause()
            let message = "待朗读内容超过安全上限，已暂停。请缩小字幕区域并重新开始。"
            onStatus?(message); onFailure?(message)
            return false
        }
        let added = parts(text)
        characterCount += added.reduce(0) { $0 + $1.text.count }
        pending.append(contentsOf: added.map { ($0, cue, false) })
        pump(); prepareNextPart()
        return true
    }

    private func remember(_ part: SpeechPart, cue: Int) {
        guard cue > forgottenThrough else { return }
        if cueHistory.last?.cue != cue { cueHistory.append((cue, [], 0)) }
        let index = cueHistory.count - 1, length = part.text.count
        cueHistory[index].parts.append(part)
        cueHistory[index].characters += length; historyCharacters += length
        while cueHistory.count > 64 || historyCharacters > 64_000 {
            let oldest = cueHistory.removeFirst()
            historyCharacters -= oldest.characters; forgottenThrough = oldest.cue
        }
    }

    // 合成中的片段也参与导航，连续按键不必等音频开始。
    private var navigationCue: Int? {
        active?.index ?? pending.dropFirst(pendingIndex).first?.index
    }

    @discardableResult
    func previousCue() -> Bool {
        guard automatic, !paused else { return false }
        let before = navigationCue ?? Int.max
        guard let start = cueHistory.lastIndex(where: { $0.cue < before }) else { return false }
        var replay: [QueuedPart] = []
        for item in cueHistory[start...] { replay.append(contentsOf: item.parts.map { ($0, item.cue, true) }) }
        // 未播放的新片段只保留一次；回听期间 OCR 仍可在末尾追加。
        replay.append(contentsOf: pending.dropFirst(pendingIndex).filter { !$0.replay })
        return replaceAutomaticQueue(replay)
    }

    @discardableResult
    func skipCue(observed: Int) -> Bool {
        guard automatic, !paused else { return false }
        let current = navigationCue, cue = current ?? observed
        guard cue > 0, current != nil || cue > skippedCue else { return false }
        skippedCue = max(skippedCue, cue)
        let tail = pending.dropFirst(pendingIndex)
        for item in tail.prefix(while: { $0.index <= cue }) where !item.replay {
            remember(item.part, cue: item.index)
        }
        return replaceAutomaticQueue(Array(tail.drop(while: { $0.index <= cue })))
    }

    private func replaceAutomaticQueue(_ queue: [QueuedPart]) -> Bool {
        let count = queue.reduce(0) { $0 + $1.part.text.count }
        guard count <= characterLimit else { return false }
        token &+= 1; cancelAudio(); playingCue = nil
        pending = queue; pendingIndex = 0; characterCount = count
        pump()
        return true
    }

    func pause() {
        guard !paused else { return }
        paused = true
        player?.pause()
    }

    func resumePreservingProgress() {
        guard paused else { return }
        paused = false
        if player != nil { startPlayer() } else { pump() }
    }

    func togglePause() {
        guard paused || isPlaying else { return }
        if paused { resumePreservingProgress() } else { pause() }
    }

    func skip(_ offset: Int) {
        guard !automatic, manualStarted, isPlaying, !sentences.isEmpty else { return }
        let destination = min(sentences.count - 1, max(0, sentenceIndex + offset))
        guard destination != sentenceIndex else { return }
        let text = fullText
        let savedSentences = sentences, finish = completed, missed = missedManualParts
        let usingBothVoices = bilingualTest
        stop()
        completed = finish; bilingualTest = usingBothVoices
        missedManualParts = missed
        fullText = text
        sentences = savedSentences
        sentenceIndex = destination; manualStarted = true
        historyDelivered = true
        enqueueSentences(from: destination)
    }

    private func enqueueSentences(from start: Int) {
        for index in 0..<sentences.count {
            pending.append(contentsOf: parts(sentences[index]).map { ($0, index, false) })
        }
        pendingIndex = pending.firstIndex(where: { $0.index >= start }) ?? pending.count
        characterCount = pending.dropFirst(pendingIndex).reduce(0) { $0 + $1.part.text.count }
        if pending.isEmpty { onStatus?("没有可朗读的文字。"); let finish = completed; completed = nil; finish?() }
        else { pump() }
    }

    private func parts(_ text: String) -> [SpeechPart] {
        TextPlan.parts(text, autoEnglish: bilingualTest || sessionSettings.autoEnglish).filter { !$0.text.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty }
    }

    private func cancelAudio() {
        prepared = nil
        renderer.cancel()
        player?.delegate = nil; player?.stop(); player = nil
        active = nil; playbackStarted = false
    }

    private func pump() {
        guard !paused, active == nil, pendingIndex < pending.count else { return }
        let item = pending[pendingIndex]
        if automatic && !item.replay { remember(item.part, cue: item.index) }
        activePartNumber = pendingIndex
        pendingIndex += 1
        if automatic && pendingIndex >= 1024 && pendingIndex * 2 >= pending.count {
            pending.removeFirst(pendingIndex); pendingIndex = 0
        }
        active = item
        guard let voice = selectedVoice(for: item.part) else { fail("系统缺少所需语种的声音。"); return }
        render(item.part, voice: voice, retry: false)
    }

    private func selectedVoice(for part: SpeechPart) -> AVSpeechSynthesisVoice? {
        Self.voice(identifier: part.english ? sessionSettings.englishVoice : sessionSettings.chineseVoice, language: part.english ? "en-US" : "zh-CN")
    }

    private func utterance(for part: SpeechPart, voice: AVSpeechSynthesisVoice) -> AVSpeechUtterance {
        let utterance = AVSpeechUtterance(string: part.text)
        utterance.voice = voice
        utterance.rate = min(AVSpeechUtteranceMaximumSpeechRate, max(AVSpeechUtteranceMinimumSpeechRate, part.english ? sessionSettings.englishRate : sessionSettings.speechRate))
        return utterance
    }

    private func prepareNextPart() {
        guard playbackStarted, !paused, prepared == nil, pendingIndex < pending.count else { return }
        let part = pending[pendingIndex].part
        guard let voice = selectedVoice(for: part) else { return }
        let next = PreparedAudio(utterance(for: part, voice: voice))
        prepared = next
        renderer.render(next.utterance) { result in
            if let consume = next.consume { next.consume = nil; consume(result) }
            else { next.result = result }
        }
    }

    private func render(_ part: SpeechPart, voice: AVSpeechSynthesisVoice, retry: Bool) {
        let generation = token
        let target = utterance(for: part, voice: voice)
        let consume: (Result<Data?, Error>) -> Void = { [weak self] result in
            guard let self, self.token == generation, let item = self.active else { return }
            switch result {
            case .failure(let error): self.fail(error.localizedDescription)
            case .success(nil):
                let readable = part.text.contains { $0.isLetter || $0.isNumber }
                if readable && part.supportsFallback && !retry {
                    let language = part.english ? "en" : "zh"
                    let candidates = Self.voices.filter { $0.identifier != voice.identifier && $0.language.split(separator: "-").first == Substring(language) }
                    if let fallback = candidates.first(where: { $0.language == voice.language }) ?? candidates.first {
                        self.render(part, voice: fallback, retry: true)
                        return
                    }
                }
                if readable {
                    if self.automatic { self.missedSubtitleParts += 1 }
                    else { self.missedManualParts[self.activePartNumber] = item.index + 1 }
                }
                self.partFinished()
            case .success(let data?):
                do {
                    let player = try AVAudioPlayer(data: data, fileTypeHint: AVFileType.wav.rawValue)
                    player.volume = self.sessionSettings.volume
                    player.delegate = self
                    self.player = player
                    if !self.paused { self.startPlayer() }
                } catch { self.fail("语音播放失败，" + error.localizedDescription) }
            }
        }
        let next = prepared
        prepared = nil
        if !retry, let next, next.utterance.speechString == target.speechString,
           next.utterance.voice?.identifier == voice.identifier, next.utterance.rate == target.rate {
            if let result = next.result { consume(result) } else { next.consume = consume }
        } else { renderer.render(target, completion: consume) }
    }

    private func startPlayer() {
        guard let player, let item = active else { return }
        guard player.play() else { fail("音频设备未能开始播放，请确认输出设备。"); return }
        guard !playbackStarted else { return }
        playbackStarted = true
        sentenceIndex = item.index
        playingCue = automatic ? item.index : nil
        if !automatic {
            manualStarted = true
            missedManualParts.removeValue(forKey: activePartNumber)
            onProgress?(sentenceIndex + 1, sentences.count, sentenceIndex)
            if !historyDelivered { historyDelivered = true; onManualStarted?(fullText) }
        }
        onStatus?(automatic ? "自动朗读中" : "正在朗读")
        prepareNextPart()
    }

    private func partFinished() {
        guard let item = active else { return }
        player?.delegate = nil; player = nil; active = nil; playbackStarted = false; playingCue = nil
        characterCount = max(0, characterCount - item.part.text.count)
        if !automatic && (pendingIndex == pending.count || pending[pendingIndex].index != item.index) {
            onProgress?(item.index + 1, sentences.count, item.index + 1)
        }
        if pendingIndex < pending.count { pump(); return }
        pending.removeAll(); pendingIndex = 0
        let missedParts = automatic ? missedSubtitleParts : missedManualParts.count
        var message = automatic ? "等待新字幕" : (manualStarted ? "朗读完毕" : "没有可发音的内容")
        if missedParts > 0 {
            message += "，跳过 \(missedParts) 个无音频片段"
            if !automatic, let firstMissedSentence = missedManualParts.values.min() { message += "，首处在第 \(firstMissedSentence) 句" }
        }
        let warn = missedParts > 0 && !automatic
        let finish = completed; completed = nil
        onStatus?(message)
        finish?()
        if warn { onWarning?(message) }
    }

    private func fail(_ message: String) {
        token &+= 1; cancelAudio(); pending.removeAll(); pendingIndex = 0; characterCount = 0
        completed = nil; paused = true; playingCue = nil
        onStatus?(message); onFailure?(message)
    }

    nonisolated func audioPlayerDidFinishPlaying(_ player: AVAudioPlayer, successfully success: Bool) {
        Task { @MainActor in
            guard self.player === player else { return }
            if success { self.partFinished() } else { self.fail("音频设备中断了语音播放，请确认后重新朗读。") }
        }
    }
    nonisolated func audioPlayerDecodeErrorDidOccur(_ player: AVAudioPlayer, error: Error?) {
        Task { @MainActor in
            guard self.player === player else { return }
            self.fail("语音解码失败，" + (error?.localizedDescription ?? "请重新朗读。"))
        }
    }
}
