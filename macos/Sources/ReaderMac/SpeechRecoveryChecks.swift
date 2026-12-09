import AVFoundation

@MainActor
enum SpeechRecoveryChecks {
    private final class Renderer: SpeechRendering {
        let native = SpeechAudioRenderer()
        var requests: [(String, String)] = []
        var respond: ((AVSpeechUtterance, @escaping (Result<Data?, Error>) -> Void) -> Void)?
        func render(_ utterance: AVSpeechUtterance, completion: @escaping (Result<Data?, Error>) -> Void) {
            requests.append((utterance.speechString, utterance.voice?.identifier ?? ""))
            if let respond { respond(utterance, completion) } else { native.render(utterance, completion: completion) }
        }
        func cancel() { native.cancel() }
    }

    static func run(_ check: (Bool, String) -> Void) async {
        let renderer = Renderer(), speech = SpeechService(renderer: renderer)
        speech.settings.volume = 0; speech.settings.speechRate = 1
        var messages: [String] = [], history: [String] = [], failures = 0
        speech.onStatus = { messages.append($0) }; speech.onManualStarted = { history.append($0) }
        speech.onFailure = { _ in failures += 1 }
        defer { speech.stop() }
        renderer.respond = { [weak renderer] utterance, reply in
            if utterance.speechString == "乙。" { renderer?.native.render(utterance, completion: reply) }
            else { reply(.success(nil)) }
        }
        let sample = "甲。乙。"
        var progress: [(Int, Int, Int)] = []
        speech.onProgress = { progress.append(($0, $1, $2)) }
        var completed = false
        speech.read(sample) { completed = true }
        let deadline = ProcessInfo.processInfo.systemUptime + 8
        while !completed && ProcessInfo.processInfo.systemUptime < deadline { try? await Task.sleep(nanoseconds: 20_000_000) }
        let attempts = renderer.requests.filter { $0.0 == "甲。" }.map(\.1)
        let hasBackup = SpeechService.voices.contains { $0.language.hasPrefix("zh") && $0.identifier != attempts.first }
        check(attempts.count == (hasBackup ? 2 : 1) && Set(attempts).count == attempts.count &&
              attempts.allSatisfy { AVSpeechSynthesisVoice(identifier: $0)?.language.hasPrefix("zh") == true }, "实际空帧只尝试一次不同的同语种备用声音")
        check(completed && history == [sample] && messages.last?.contains("跳过 1 个无音频片段，首处在第 1 句") == true && failures == 0,
              "缺音片段后实际播放下一句，报告漏读数和首处句号")
        check(progress.contains { $0 == (2, 2, 1) } && progress.last.map { $0 == (2, 2, 2) } == true,
              "最后一段开始时进度未满，实际播完后达到末尾")
        speech.read("丙。")
        check(history == [sample] && !speech.isPlaying, "全部无音频的手动任务保留上次有效全文")
        renderer.requests = []; speech.read("……")
        check(renderer.requests.count == 1 && messages.last == "没有可发音的内容" && history == [sample], "纯符号零帧明确提示没有可发音内容")
        speech.beginAutomatic()
        _ = speech.append("Ω", cue: 1)
        check(messages.last?.contains("等待新字幕，跳过 1 个") == true && speech.automatic && failures == 0, "其他文字无声单独计数，字幕继续等待")
        var delayed: ((Result<Data?, Error>) -> Void)?
        renderer.respond = { _, reply in delayed = reply }
        speech.read("取消。"); let count = renderer.requests.count
        speech.stop(); delayed?(.success(nil))
        check(renderer.requests.count == count && !speech.isPlaying && failures == 0, "停止后迟到的空帧不重试")
        renderer.respond = { _, reply in reply(.failure(ReaderFailure.message("模拟语音引擎错误"))) }
        speech.read("异常。")
        check(failures == 1 && messages.last == "模拟语音引擎错误" && history == [sample], "引擎故障单独报告")
        renderer.respond = { _, reply in reply(.success(Data([0, 1, 2, 3]))) }
        speech.read("异常。")
        check(failures == 2 && messages.last?.contains("语音播放失败") == true && !speech.isPlaying, "音频解码故障不会计作文字漏读")

        var recovered = false, rates: [Float] = [], warnings: [String] = []
        speech.onWarning = { warnings.append($0) }
        renderer.respond = { [weak renderer] utterance, reply in
            rates.append(utterance.rate)
            if utterance.speechString == "甲。" && !recovered { reply(.success(nil)) }
            else { renderer?.native.render(utterance, completion: reply) }
        }
        completed = false
        let retryText = "甲。现在可以回到第一句话。"
        speech.read(retryText) { completed = true }
        let playingDeadline = ProcessInfo.processInfo.systemUptime + 8
        while history.last != retryText && ProcessInfo.processInfo.systemUptime < playingDeadline { try? await Task.sleep(nanoseconds: 10_000_000) }
        recovered = true
        speech.settings.speechRate = 0.35
        speech.skip(-1)
        let recoveryDeadline = ProcessInfo.processInfo.systemUptime + 8
        while !completed && ProcessInfo.processInfo.systemUptime < recoveryDeadline { try? await Task.sleep(nanoseconds: 20_000_000) }
        check(completed && messages.last == "朗读完毕" && warnings.isEmpty && history.filter { $0 == retryText }.count == 1,
              "回跳补读成功后清除漏读并只记录一次历史")
        check(rates.allSatisfy { $0 == 1 }, "改设置后回跳和重播保持会话原语速")
        rates = []
        renderer.respond = { utterance, reply in rates.append(utterance.rate); reply(.success(nil)) }
        speech.beginAutomatic()
        speech.settings.speechRate = 0.8
        _ = speech.append("新。", cue: 1)
        check(!rates.isEmpty && rates.allSatisfy { $0 == 0.35 }, "字幕使用开始时的设置，后续追加和备用声音保持同一语速")
        rates = []
        speech.read("再读。")
        check(!rates.isEmpty && rates.allSatisfy { $0 == 0.8 }, "下一次手动朗读使用更新后的设置")
    }
}
