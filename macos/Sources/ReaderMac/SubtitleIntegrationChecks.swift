import AppKit
import ReaderCore

/// Exercise the production controller and native (muted) speech callbacks without
/// touching the desktop, clipboard, preferences or privacy permissions.
@MainActor
enum SubtitleIntegrationChecks {
    private final class Screen: CaptureSource {
        var image: CGImage
        private(set) var regions: [CGRect?] = []
        var areaCaptures: Int { regions.compactMap { $0 }.count }
        var onCapture: (() async -> Void)?
        var onStop: (() async -> Void)?
        init(_ image: CGImage) { self.image = image }
        func capture(region: CGRect?) async throws -> CGImage {
            regions.append(region)
            await onCapture?()
            return image
        }
        func stop() async { await onStop?() }
    }
    private final class Selection: SelectionSource {
        var reply: CheckedContinuation<SelectionResult, Never>?
        var presentations = 0
        var mode: SelectionMode?
        func select(image: CGImage, bounds: CGRect, mode: SelectionMode) async -> SelectionResult {
            self.mode = mode
            presentations += 1
            return await withCheckedContinuation { reply = $0 }
        }
        func finish(_ rect: CGRect?) { let old = reply; reply = nil; old?.resume(returning: rect.map(SelectionResult.region) ?? .cancelled) }
        func cancel() { finish(nil) }
    }
    private static func wait(_ timeout: Double = 4, _ predicate: () -> Bool) async -> Bool {
        let deadline = ProcessInfo.processInfo.systemUptime + timeout
        while !predicate() && ProcessInfo.processInfo.systemUptime < deadline {
            try? await Task.sleep(nanoseconds: 20_000_000)
        }
        return predicate()
    }
    private static func workerPIDs() -> [pid_t] {
        var pids = [pid_t](repeating: 0, count: 64)
        let count = proc_listchildpids(getpid(), &pids, Int32(pids.count * MemoryLayout<pid_t>.stride))
        return pids.prefix(max(0, Int(count))).filter { pid in
            var name = [CChar](repeating: 0, count: 256)
            return proc_name(pid, &name, UInt32(name.count)) > 0 && String(cString: name) == "ReaderOcr"
        }
    }

    static func checkWorkerReuse(_ image: CGImage, root: URL?, check: (Bool, String) -> Void) async {
        let service = PortableOcrService(root: root)
        let picker = Selection(), screen = Screen(image)
        let model = ReaderController(capture: screen, makeSnapshotCapture: { screen }, selection: picker,
                                     portable: service, monitorSystem: false)
        model.settings.volume = 0
        defer { model.shutdown() }
        var starts = 0
        model.speech.onManualStarted = { _ in starts += 1 }
        func read(_ command: ReaderCommand) async -> Bool {
            let previous = starts
            model.perform(command)
            if command == .select {
                guard await wait(4, { picker.reply != nil }) else { return false }
                picker.finish(ScreenCaptureService.desktopBounds())
            }
            return await wait(12) { starts > previous }
        }

        guard await wait(4, { workerPIDs().isEmpty }), await read(.select), let pid = workerPIDs().first else {
            check(false, "首轮 S 播放后保留工作进程"); return
        }
        check(await read(.select) && workerPIDs() == [pid], "连续两次 S 播放复用同一进程")
        check(await read(.readRegion) && workerPIDs() == [pid], "A 读取和 S 共享热模型")

        // 暂停本测试自己的子进程，使第二个请求可确定地在串行队列里等待。
        guard kill(pid, SIGSTOP) == 0 else { check(false, "准备排队取消测试"); return }
        let first = Task { try await service.recognize(image, engine: .tiny) }
        try? await Task.sleep(nanoseconds: 80_000_000)
        let queued = Task { try await service.recognize(image, engine: .tiny) }
        try? await Task.sleep(nanoseconds: 80_000_000)
        queued.cancel()
        kill(pid, SIGCONT)
        do {
            let text = try await first.value
            check(text.contains("123"), "取消排队请求保留正在执行的识别")
        } catch { check(false, "取消排队请求保留正在执行的识别") }
        do { _ = try await queued.value; check(false, "丢弃已取消的排队请求") }
        catch { check(error is CancellationError && workerPIDs() == [pid], "丢弃已取消的排队请求并保留健康进程") }

        guard kill(pid, SIGSTOP) == 0 else { check(false, "准备在途取消测试"); return }
        let inFlight = Task { try await service.recognize(image, engine: .tiny) }
        try? await Task.sleep(nanoseconds: 100_000_000)
        inFlight.cancel()
        kill(pid, SIGCONT)
        let replacement = Task { try await service.recognize(image, engine: .tiny) }
        do { _ = try await inFlight.value; check(false, "取消在途 OCR") }
        catch { check(error is CancellationError, "取消在途 OCR") }
        do { check(try await replacement.value.contains("123"), "在途取消后的下一请求立即恢复识别") }
        catch { check(false, "在途取消后的下一请求立即恢复识别"); return }
        guard let replacementPID = workerPIDs().first, replacementPID != pid else {
            check(false, "在途取消后使用新的工作进程"); return
        }
        let crashed = kill(replacementPID, SIGKILL) == 0
        let exited = await wait { !workerPIDs().contains(replacementPID) }
        let recovered = await read(.select)
        check(crashed && exited && recovered, "空闲工作进程意外退出后下一次 S 自动重建")
        model.perform(.stop)
        check(await wait { workerPIDs().isEmpty }, "X 释放空闲工作进程")
        check(await read(.readRegion) && workerPIDs().count == 1, "显式停止后下一次识别重建进程")
        model.settings.engine = .vision
        check(await wait { workerPIDs().isEmpty }, "切换引擎释放旧模型")
        model.settings.engine = .tiny
        guard await read(.readRegion) else { check(false, "锁屏前建立热模型"); return }
        model.lock()
        check(await wait { workerPIDs().isEmpty }, "锁屏释放热模型")

        do {
            _ = try await service.recognize(image, engine: .tiny)
            service.memoryPressureChanged(.warning)
            check(await wait { workerPIDs().isEmpty }, "系统内存告警回收空闲模型")
            check(try await service.recognize(image, engine: .tiny).contains("123"), "持续告警期间仍可按需识别")
            check(await wait { workerPIDs().isEmpty }, "持续告警期间识别后释放模型")

            service.memoryPressureChanged(.normal)
            _ = try await service.recognize(image, engine: .tiny)
            guard let warmPID = workerPIDs().first else { check(false, "内存恢复后重新保留模型"); return }
            service.memoryPressureChanged(.normal)
            _ = try await service.recognize(image, engine: .tiny)
            check(workerPIDs() == [warmPID], "内存恢复后连续识别复用模型")

            guard kill(warmPID, SIGSTOP) == 0 else { check(false, "准备识别中内存告警测试"); return }
            let recognizing = Task { try await service.recognize(image, engine: .tiny) }
            try? await Task.sleep(nanoseconds: 100_000_000)
            service.memoryPressureChanged(.critical)
            kill(warmPID, SIGCONT)
            check(try await recognizing.value.contains("123"), "严重内存告警保留正在识别的结果")
            check(await wait { workerPIDs().isEmpty }, "严重内存告警在识别完成后回收进程")
        } catch { check(false, "内存压力期间识别及回收：\(error.localizedDescription)") }
    }

    private static func checkSelectionStartup(_ image: CGImage, region: CGRect, check: (Bool, String) -> Void) async {
        let shared = Screen(image), first = Screen(image), picker = Selection()
        var cleanup: CheckedContinuation<Void, Never>?, frame: CheckedContinuation<Void, Never>?
        var hold = true, firstReturned = false, firstStopped = false
        shared.onStop = { if hold { await withCheckedContinuation { cleanup = $0 } } }
        first.onCapture = {
            if hold { await withCheckedContinuation { frame = $0 } }
            firstReturned = true
        }
        first.onStop = { firstStopped = true }
        var sessions = 0, hides = 0
        let model = ReaderController(capture: shared, makeSnapshotCapture: {
            sessions += 1
            return sessions == 1 ? first : Screen(image)
        }, selection: picker, monitorSystem: false)
        model.hidePanel = { hides += 1 }
        defer { model.shutdown() }

        model.perform(.select)
        check(await wait { cleanup != nil && frame != nil }, "旧采集仍在清理时，S 已开始取帧")
        model.perform(.autoSelect)
        check(await wait { firstStopped && picker.reply != nil }, "Shift+Q 不等上次 S 的迟到帧即可框选")
        hold = false; cleanup?.resume(); frame?.resume()
        check(await wait { firstReturned }, "已取消的 S 截图迟到返回")
        picker.finish(region)
        check(await wait { model.state.autoRegion?.rect == region } && picker.presentations == 1,
              "仅最新框选显示，旧截图不覆盖新字幕区域")
        check(hides == 0, "S 和 Shift+Q 框选均未隐藏控制面板")
    }

    private static func checkManualCapture(_ image: CGImage, region: CGRect, check: (Bool, String) -> Void) async {
        let shared = Screen(image), first = Screen(image), second = Screen(image)
        var cleanup: CheckedContinuation<Void, Never>?, frame: CheckedContinuation<Void, Never>?
        var secondStop: CheckedContinuation<Void, Never>?, slowOCR: CheckedContinuation<String, Never>?
        var hold = true, frameReturned = false, firstStopped = false, ocrReturned = false
        shared.onStop = { if hold { await withCheckedContinuation { cleanup = $0 } } }
        first.onCapture = { if hold { await withCheckedContinuation { frame = $0 } }; frameReturned = true }
        first.onStop = { firstStopped = true }
        second.onStop = { if hold { await withCheckedContinuation { secondStop = $0 } } }
        var sessions = 0, recognitions = 0, hides = 0
        let model = ReaderController(capture: shared, makeSnapshotCapture: {
            sessions += 1
            switch sessions { case 1: return first; case 2: return second; default: return Screen(image) }
        }, recognizeImage: { _ in
            recognitions += 1
            if !hold {
                let result = await withCheckedContinuation { slowOCR = $0 }
                ocrReturned = true
                return result
            }
            return "全屏测试。"
        }, monitorSystem: false)
        model.settings.volume = 0; model.hidePanel = { hides += 1 }
        defer { model.shutdown() }

        model.settings.manualRegion = ReadingRegion(rect: region, layout: ScreenCaptureService.layoutSignature())
        model.perform(.readRegion)
        check(await wait { cleanup != nil && frame != nil } && first.regions == [region], "A 不等上次清理就请求指定固定区")
        model.useFullScreen(); model.perform(.readRegion)
        check(await wait { firstStopped && secondStop != nil && model.text == "全屏测试。" } && second.regions == [nil],
              "连按 A 全屏结果可用，不等旧帧或本次采集停止")
        hold = false; cleanup?.resume(); frame?.resume(); secondStop?.resume()
        check(await wait { frameReturned } && recognitions == 1 && hides == 0, "A 不隐藏面板，迟到的固定区帧不参与识别")

        model.perform(.readRegion)
        check(await wait { slowOCR != nil }, "A 进入可取消的识别")
        model.perform(.stop); slowOCR?.resume(returning: "已取消的识别。")
        check(await wait { ocrReturned } && model.text == "全屏测试。" && !model.speech.isPlaying, "停止后迟到的 A 识别不替换文字、不重启语音")
        model.settings.manualRegion = ReadingRegion(rect: region, layout: "不匹配的测试布局")
        model.perform(.readRegion)
        check(sessions == 3 && model.status.contains("固定区域已失效"), "失效的固定区不启动全屏截图")
    }

    private static func checkRegionInterludes(_ image: CGImage, snapshot: CGImage, region: CGRect, check: (Bool, String) -> Void) async {
        let subtitles = Screen(image), manual = Screen(snapshot), picker = Selection()
        let fixed = region.insetBy(dx: region.width / 4, dy: region.height / 4)
        var caption = "字幕测试正在播放。", shows = 0, hides = 0
        var readSnapshot: () async throws -> String = { "" }
        let model = ReaderController(capture: subtitles, makeSnapshotCapture: { manual }, selection: picker, recognizeImage: { frame in
            if frame === image { return caption }
            return try await readSnapshot()
        }, monitorSystem: false)
        model.settings.volume = 0; model.settings.speechRate = 1
        model.showNotice = { _ in shows += 1 }; model.hidePanel = { hides += 1 }
        defer { model.shutdown() }

        func select(_ command: ReaderCommand, _ rect: CGRect) async -> Bool {
            model.perform(command)
            guard await wait(4, { picker.reply != nil }) else { return false }
            picker.finish(rect)
            return await wait { !model.selecting }
        }
        let configured = await select(.setRegion, fixed)
        check(configured && model.settings.manualRegion?.rect == fixed && shows == 0 && hides == 0,
              "Shift+A 确认后固定区立即生效，不显示、还原或隐藏面板")
        _ = await select(.autoSelect, region); model.perform(.autoPause)
        check(await wait { model.speech.playingCue == 1 }, "A 插读前原字幕正在播放")

        for target: CGRect? in [fixed, nil] {
            let name = target == nil ? "全屏" : "固定区"
            if target == nil { model.useFullScreen() }
            let words = name + "。第二句仍在朗读。这才是最后一句。"
            readSnapshot = { words }
            let frames = subtitles.areaCaptures, shots = manual.regions.count
            model.perform(.readRegion)
            guard model.state.interludeReturnsToRunning == true else { check(false, "字幕中的 A 保留返回资格"); return }
            // bufferedSeconds 在真实 didFinish 时扣除片段长度。首句结束时仍不能恢复字幕。
            let midSpeech = await wait(8) {
                model.state.replayText == words && !model.speech.automatic && model.speech.isPlaying
                    && model.speech.bufferedSeconds < Double(words.count) / 12
            }
            check(midSpeech && model.text == words && model.state.automatic == .paused && subtitles.areaCaptures == frames
                  && manual.regions.dropFirst(shots).elementsEqual([target]), "A 插读\(name)：首句读完仍在读后续句，字幕不采样")
            if target == nil { caption = "切换到新的台词。" }
            let resumed = await wait(12) {
                model.state.automatic == .running && model.speech.automatic && subtitles.areaCaptures >= frames + 3 && model.text == caption
            }
            check(resumed && model.state.interludeReturnsToRunning == nil && model.state.autoRegion?.rect == region
                  && subtitles.regions.allSatisfy { $0 == region }, "A 插读\(name)：自然读完后只采原字幕区")
            if target == nil {
                check(await wait { model.speech.playingCue == 2 }, "全屏插读后新字幕沿用原条目编号")
            } else {
                check(!model.speech.isPlaying && !model.speech.previousCue(), "固定区插读后不重读未变化的字幕")
            }
        }

        let shots = manual.regions.count
        model.settings.manualRegion = ReadingRegion(rect: fixed, layout: "已失效")
        model.perform(.readRegion)
        check(model.status.contains("固定区域已失效") && model.state.automatic == .running && manual.regions.count == shots,
              "无效固定区提示重选，不打断字幕或读取全屏")
        model.useFullScreen()
        for fail in [false, true] {
            readSnapshot = { if fail { throw ReaderFailure.message("测试识别失败") }; return "  " }
            model.perform(.readRegion)
            let message = fail ? "测试识别失败" : "未识别到文字"
            check(await wait { model.state.automatic == .running && model.status == message }, "A 插读无可播内容时返回原字幕：\(message)")
        }

        // 第二次 A 替代仍在说话的第一次 A；第三次又替代仍在 OCR 的第二次。
        let longText = String(repeating: "正在朗读。", count: 8), newest = "最后收到的指令。"
        readSnapshot = { longText }; model.perform(.readRegion)
        check(await wait { model.state.replayText == longText }, "连续 A 从已开始的原生语音插读接管")
        var pending: CheckedContinuation<String, Never>?, returned = false
        let slow: () async -> String = {
            let result = await withCheckedContinuation { pending = $0 }
            returned = true; return result
        }
        let beforeReplacement = subtitles.areaCaptures
        readSnapshot = slow; model.perform(.readRegion)
        guard await wait(4, { pending != nil }) else { check(false, "第二次 A 进入识别"); return }
        check(model.state.interludeReturnsToRunning == true && model.state.automatic == .paused
              && !model.speech.isPlaying && subtitles.areaCaptures == beforeReplacement, "替代上一轮 A 时，字幕在新 OCR 期间保持暂停")
        readSnapshot = { newest }; model.perform(.readRegion)
        pending?.resume(returning: "过期识别。"); pending = nil
        check(await wait(12) { returned && model.state.replayText == newest && model.state.automatic == .running },
              "连续 A 只在最新插读结束后返回，旧语音和迟到 OCR 不接管字幕")

        for (label, expected, interrupt): (String, AutomaticState, () -> Void) in [
            ("X", .stopped, { model.perform(.stop) }), ("Q", .stopped, { model.perform(.autoPause) }),
            ("换引擎", .paused, { model.settings.engine = .vision })
        ] {
            if model.state.automatic == .paused { model.perform(.autoPause) }
            if model.state.automatic == .stopped { model.perform(.autoPause) }
            returned = false; readSnapshot = slow; model.perform(.readRegion)
            guard await wait(4, { pending != nil }) else { check(false, "A 进入可取消的插读识别"); return }
            interrupt(); pending?.resume(returning: "过期识别。"); pending = nil
            check(await wait { returned } && model.state.automatic == expected && model.state.interludeReturnsToRunning == nil
                  && !model.speech.isPlaying && model.state.replayText == newest, "A 插读中\(label)后，迟到结果不能播放或重启字幕")
        }
        if model.state.automatic != .stopped { model.perform(.autoPause) }
        readSnapshot = { "普通手动朗读。" }; model.perform(.readRegion)
        check(await wait(12) { model.state.replayText == "普通手动朗读。" && !model.speech.isPlaying }
              && model.state.automatic != .running && !model.speech.automatic, "原本未播放字幕的 A 读完不会启动字幕")

        model.perform(.autoPause); model.perform(.autoSelect)
        guard await wait(4, { picker.reply != nil }) else { check(false, "字幕运行时进入重框"); return }
        readSnapshot = { "替代重框。" }; model.perform(.readRegion)
        check(await wait(12) { model.state.replayText == "替代重框。" && model.state.automatic == .running }
              && model.state.autoRegion?.rect == region && model.state.selectionOrigin == nil && picker.reply == nil,
              "A 替代字幕重框时取消遮罩，读完仍回原字幕区")
    }

    private static func checkOverlappingCommands(_ image: CGImage, region: CGRect, check: (Bool, String) -> Void) async {
        let screen = Screen(image), picker = Selection()
        var copy: CheckedContinuation<CopyResult, Error>?, ocr: CheckedContinuation<String, Never>?
        var slow = false, returned = false
        let model = ReaderController(capture: screen, makeSnapshotCapture: { Screen(image) }, selection: picker,
            copyResult: { try await withCheckedThrowingContinuation { copy = $0 } },
            recognizeImage: { _ in
                guard slow else { return "" }
                let result = await withCheckedContinuation { ocr = $0 }
                returned = true
                return result
            }, monitorSystem: false)
        model.settings.volume = 0
        defer { model.shutdown() }
        model.perform(.setRegion)
        guard await wait(4, { picker.reply != nil }) else { check(false, "等待固定区框选"); return }
        model.perform(.pause)
        check(model.selecting && picker.reply != nil, "固定区框选按空格保留选区和窗口")
        model.perform(.copy)
        check(!model.selecting && picker.reply == nil, "C 按下即撤掉旧框选")
        guard await wait(4, { copy != nil }) else { check(false, "等待框选后复制"); return }
        model.settings.manualRegion = ReadingRegion(rect: region, layout: "旧屏幕")
        model.perform(.readRegion)
        copy?.resume(returning: .text("旧复制")); copy = nil
        await Task.yield()
        check(model.text != "旧复制" && model.status.contains("Ctrl+A"), "失效固定区也取消旧复制并提示全屏入口")
        model.useFullScreen()
        slow = true
        model.perform(.readRegion)
        guard await wait(4, { ocr != nil }) else { check(false, "等待固定区识别"); return }
        model.perform(.copy)
        guard await wait(4, { copy != nil }) else { check(false, "等待 OCR 后复制"); ocr?.resume(returning: ""); return }
        ocr?.resume(returning: "旧识别"); slow = false
        check(await wait { returned } && model.text != "旧识别" && !model.speech.isPlaying, "C 等待期间旧 OCR 返回也不能发声")
        copy?.resume(returning: .text("新复制")); copy = nil
        check(await wait { model.state.replayText == "新复制" }, "旧 OCR 已返回后最新 C 仍然有效")
        model.perform(.stop)
        model.perform(.autoSelect)
        guard await wait(4, { picker.reply != nil }) else { check(false, "建立字幕区"); return }
        picker.finish(region)
        guard await wait(4, { model.state.autoRegion != nil }) else { check(false, "保存字幕区"); return }
        model.perform(.autoPause)
        model.perform(.pause)
        for command in [ReaderCommand.select, .autoSelect] {
            model.perform(command)
            guard await wait(4, { picker.reply != nil }) else { check(false, "进入字幕中的框选"); return }
            model.perform(.copy)
            guard await wait(4, { copy != nil }) else { check(false, "字幕中框选后 C 开始复制"); return }
            let frames = screen.areaCaptures
            copy?.resume(throwing: ReaderFailure.message("复制失败")); copy = nil
            check(await wait { screen.areaCaptures > frames } && picker.reply == nil &&
                  model.state.automatic == .running && model.state.subtitleSpeechPaused && model.speech.paused,
                  "字幕中 C 替代框选后复制失败，仍在原区静音采样")
        }
    }

    private static func checkCopyAndPausedQueue(_ image: CGImage, region: CGRect, check: (Bool, String) -> Void) async {
        let screen = Screen(image), picker = Selection()
        var caption = "甲正在朗读一段字幕。", reply: CheckedContinuation<CopyResult, Error>?
        let model = ReaderController(capture: screen, makeSnapshotCapture: { Screen(image) }, selection: picker,
            copyResult: { try await withCheckedThrowingContinuation { reply = $0 } },
            recognizeImage: { _ in caption }, monitorSystem: false)
        model.settings.volume = 0; model.settings.speechRate = 1
        defer { model.shutdown() }
        var played: [Int] = []
        let originalStatus = model.speech.onStatus
        model.speech.onStatus = { message in
            originalStatus?(message)
            if message == "自动朗读中", let cue = model.speech.playingCue { played.append(cue) }
        }
        model.perform(.autoSelect)
        guard await wait(4, { picker.reply != nil }) else { check(false, "准备字幕测试区域"); return }
        picker.finish(region)
        _ = await wait { !model.selecting }
        model.perform(.autoPause)
        check(await wait { model.speech.playingCue == 1 }, "字幕甲开始播放")
        model.perform(.pause)
        for line in ["乙的台词。", "丙的台词。"] {
            caption = line
            check(await wait { model.text == line }, "语音暂停期间采样并观察" + line.first!.description)
            try? await Task.sleep(nanoseconds: 650_000_000)
        }
        check(model.state.automatic == .running && model.speech.paused && played == [1], "字幕静音积累期间原播放位置保留")
        model.perform(.pause)
        check(await wait(8) { played == [1, 2, 3] }, "继续原句后按顺序播放乙、丙各一次")

        func requestCopy() async -> Bool {
            reply = nil; model.perform(.copy)
            return await wait { reply != nil }
        }
        model.perform(.copy)
        model.perform(.stop)
        await Task.yield()
        check(reply == nil && !model.speech.isPlaying, "同一轮事件中取消的 C 不开始复制")
        model.perform(.autoPause)
        guard await requestCopy() else { check(false, "进入可控复制等待"); return }
        let captures = screen.areaCaptures
        check(await wait { screen.areaCaptures > captures } && model.speech.automatic, "C 等待复制时继续采样，不接管语音")
        var framesAtCopyError: Int?
        model.showNotice = { message in
            if message == "模拟复制失败" { framesAtCopyError = screen.areaCaptures }
        }
        reply?.resume(throwing: ReaderFailure.message("模拟复制失败"))
        check(await wait {
            guard let framesAtCopyError else { return false }
            return model.state.automatic == .running && screen.areaCaptures > framesAtCopyError
        }, "复制失败后字幕持续运行")
        guard await requestCopy(), let oldCopy = reply, await requestCopy() else { check(false, "重复 C 等待"); return }
        oldCopy.resume(returning: .text("过期复制"))
        try? await Task.sleep(nanoseconds: 100_000_000)
        check(model.speech.automatic && model.text != "过期复制", "重复 C 后先前结果不接管语音")
        let words = "新选中的文字。"
        reply?.resume(returning: .text(words))
        check(await wait { model.state.replayText == words && model.state.interludeReturnsToRunning == true }, "C 成功播放才更新手动历史")
        check(await wait(8) { model.speech.automatic && model.state.automatic == .running }, "C 自然完成后回到字幕区")
        guard await requestCopy() else { check(false, "历史重读等待"); return }
        reply?.resume(returning: .noSelection)
        check(await wait { model.text == words && model.state.interludeReturnsToRunning == true }, "确认无选区后从手动历史插读")
        model.perform(.autoPause)
        for change in ["X", "Q", "锁屏", "引擎"] {
            if model.state.automatic == .paused { model.perform(.autoPause) }
            if model.state.automatic == .stopped { model.perform(.autoPause) }
            guard await requestCopy() else { check(false, "进入可取消的复制"); return }
            switch change {
            case "X": model.perform(.stop)
            case "Q": model.perform(.autoPause)
            case "锁屏": model.lock(); model.unlock()
            default: model.settings.engine = .vision
            }
            reply?.resume(returning: .text("不应播放"))
            try? await Task.sleep(nanoseconds: 100_000_000)
            check(model.state.automatic != .running && !model.speech.isPlaying && model.state.replayText == words && model.text != "不应播放",
                  change + " 后的迟到复制不能重新发声")
        }

        model.perform(.stop)
        model.settings.manualRegion = ReadingRegion(rect: region, layout: ScreenCaptureService.layoutSignature())
        model.perform(.setRegion)
        guard await wait(4, { picker.reply != nil }) else { check(false, "进入固定区取消"); return }
        picker.finish(nil)
        check(await wait { !model.selecting } && model.settings.manualRegion?.rect == region, "Esc 保留原固定区")
        model.perform(.setRegion)
        guard await wait(4, { picker.reply != nil }) else { check(false, "进入固定区选全屏"); return }
        let pending = picker.reply; picker.reply = nil; pending?.resume(returning: .fullScreen)
        check(await wait { !model.selecting } && picker.mode == .fixed && model.settings.manualRegion == nil, "明确选择全屏后立即清除固定区")
    }

    static func run(_ image: CGImage, changed: CGImage, check: (Bool, String) -> Void) async {
        let screen = Screen(image), picker = Selection()
        let desktop = ScreenCaptureService.desktopBounds()
        let region = CGRect(x: desktop.midX - desktop.width / 4, y: desktop.midY - desktop.height / 4,
                            width: desktop.width / 2, height: desktop.height / 2)
        await checkCopyAndPausedQueue(image, region: region, check: check)
        await checkOverlappingCommands(image, region: region, check: check)
        await checkSelectionStartup(image, region: region, check: check)
        await checkManualCapture(image, region: region, check: check)
        await checkRegionInterludes(image, snapshot: changed, region: region, check: check)
        var caption = "第一条。", selectedText = "插读。", fail = false
        var slowResult: CheckedContinuation<String, Never>?
        var slowOnce = false, delayFollowingFrame = false
        let model = ReaderController(capture: screen, makeSnapshotCapture: { Screen(image) }, selection: picker, recognizeImage: { sample in
            if sample.width == image.width {
                if slowOnce {
                    slowOnce = false
                    return await withCheckedContinuation { slowResult = $0 }
                }
                if delayFollowingFrame { try await Task.sleep(nanoseconds: 300_000_000) }
                return caption
            }
            if fail { throw ReaderFailure.message("模拟空识别错误") }
            return selectedText
        }, monitorSystem: false)
        model.settings.volume = 0; model.settings.speechRate = 1
        defer { model.shutdown() }
        func choose(_ command: ReaderCommand, _ rect: CGRect?) async {
            model.perform(command)
            check(await wait { picker.reply != nil }, "进入模拟框选")
            picker.finish(rect)
            _ = await wait { !model.selecting }
        }
        var notice = ""
        model.showNotice = { notice = $0 }
        model.perform(.autoPause)
        check(notice.contains("Shift+Q"), "未设字幕区时通过非激活提示说明按键")
        check(model.state.autoRegion == nil && model.state.automatic == .stopped, "未设区 Q 不启动")
        await choose(.autoSelect, region)
        check(screen.areaCaptures == 0 && model.state.automatic == .stopped, "设区后不自动推理")
        model.perform(.autoPause)
        check(await wait { model.text == caption && model.speech.isPlaying }, "字幕进入原生语音队列")
        caption = String(repeating: "长台词。", count: 10)
        check(await wait { model.speech.playingCue == 2 }, "控制器识别并开始播放第二条字幕")
        model.perform(.previous)
        check(await wait { model.speech.playingCue == 1 }, "控制器左键回听第一条")
        model.perform(.next)
        check(await wait { model.speech.playingCue == 2 }, "控制器右键从回听前进到第二条")
        model.perform(.select); _ = await wait { picker.reply != nil }
        check(model.state.automatic == .running && model.speech.automatic && !model.speech.paused, "S 拖选不打断字幕流")
        picker.finish(nil); _ = await wait { !model.selecting }
        await choose(.select, region)
        caption = "新的台词。"
        check(await wait(12) { model.state.automatic == .running && model.text == caption }, "插读自然完成返回最新画面")
        selectedText = ""; await choose(.select, region)
        check(await wait { model.state.automatic == .running }, "空结果返回字幕")
        fail = true; await choose(.select, region); fail = false
        check(await wait { model.state.automatic == .running }, "OCR 出错返回字幕")
        selectedText = String(repeating: "测试。", count: 20)
        await choose(.select, region)
        check(await wait { model.state.interludeReturnsToRunning == true }, "有效插读保留返回资格")
        await choose(.select, nil)
        check(model.state.interludeReturnsToRunning == true, "连续 S 取消不结束仍在播放的插读")
        model.perform(.pause)
        check(model.speech.paused && model.state.interludeReturnsToRunning == true, "插读中的空格只暂停插读")
        model.perform(.pause)
        check(!model.speech.paused && model.state.interludeReturnsToRunning == true, "插读中的空格从暂停处恢复")
        model.perform(.autoPause)
        check(model.state.automatic == .stopped && !model.speech.isPlaying, "插读中 Q 退出并保留区域")
        model.perform(.autoPause); model.perform(.pause)
        selectedText = "短句。"; await choose(.select, region)
        check(await wait(12) { model.state.interludeReturnsToRunning == nil && model.state.automatic == .running && model.speech.paused },
              "字幕语音原本暂停时，插读完成后继续采样且保持静音")
        await choose(.select, region); model.perform(.stop)
        check(model.state.autoRegion != nil && model.state.automatic == .stopped && !model.speech.isPlaying, "停止保留区域且取消返回")

        for changedDuringInference in [false, true] {
            screen.image = image; slowOnce = true; delayFollowingFrame = true; caption = "当前帧。"
            model.perform(.autoPause)
            check(await wait { slowResult != nil }, "启动模拟慢推理")
            try? await Task.sleep(nanoseconds: 3_050_000_000)
            if changedDuringInference { screen.image = changed }
            let count = screen.areaCaptures
            slowResult?.resume(returning: "慢字幕。"); slowResult = nil
            check(await wait { screen.areaCaptures > count }, "慢 OCR 后重新取样")
            check(changedDuringInference ? model.text != "慢字幕。" : model.text == "慢字幕。", "慢 OCR 根据实际像素决定是否接纳")
            model.perform(.stop)
        }
    }
}
