import AppKit
import ApplicationServices
import Combine
import ReaderCore

@MainActor protocol CaptureSource: AnyObject {
    func capture(region: CGRect?) async throws -> CGImage
    func stop() async
}
extension ScreenCaptureService: CaptureSource {}
@MainActor protocol SelectionSource {
    func select(image: CGImage, bounds: CGRect, mode: SelectionMode) async -> SelectionResult
    func cancel()
}
extension RegionSelection: SelectionSource {}

@MainActor
final class ReaderController: ObservableObject {
    @Published var settings = ReaderSettings() {
        didSet {
            speech.settings = settings
            if oldValue.engine != settings.engine {
                invalidateWork(releaseOCR: true)
                if state.selectionOrigin != nil { state.cancelAutoSelection() }
                if state.automatic != .stopped { pauseAutomatic(message: "识别引擎已切换。请按 CapsLock+Q 退出后重新开始。") }
                else { state.invalidate(); status = "识别引擎已切换" }
            }
        }
    }
    @Published private(set) var text = ""
    @Published private(set) var progress = (current: 0, total: 0, finished: 0)
    @Published var status = "就绪"
    @Published private(set) var state = ReaderState()
    @Published private(set) var busy = false
    @Published private(set) var selecting = false
    @Published private(set) var paused = false
    @Published private(set) var shortcutStatus: ShortcutStatus = .needsPermissions {
        didSet {
            if let message = shortcutStatus.failure { status = message }
            else if let previous = oldValue.failure, status == previous { status = "就绪" }
        }
    }
    @Published private(set) var grantedPermissions: Set<PrivacyPermission> = []
    @Published private(set) var requestingPermission: PrivacyPermission?
    @Published private var permissionSettingsFallbacks: Set<PrivacyPermission> = []
    var hidePanel: (() -> Void)?
    var showNotice: ((String) -> Void)?
    var dismissNotice: (() -> Void)?
    let speech: SpeechService
    private let selectionForegroundPID: () -> pid_t?
    private let copyResult: (() async throws -> CopyResult)?
    private var copyWork: Task<Void, Never>?
    private let capture: CaptureSource
    private let makeSnapshotCapture: @MainActor () -> CaptureSource
    private var snapshotCapture: CaptureSource?
    private let vision = VisionOcrService()
    private let portable: PortableOcrService
    private let clipboard = ClipboardService()
    private let selection: SelectionSource
    private let recognizeImage: ((CGImage) async throws -> String)?
    private var hotkeys: HotkeyListening?
    private let voiceOverRunning: () -> Bool
    private let audioDevice = AudioDeviceMonitor()
    private let tracker = SubtitleTracker(wordBoundary: SubtitleWordBoundary.find)
    private let store = SettingsStore()
    private var interludeSpeaking = false
    private var usesSubtitleNavigation: Bool { state.automatic != .stopped && state.interludeReturnsToRunning == nil }
    private var work: Task<Void, Never>?
    private var automaticWork: Task<Void, Never>?
    private var cleanup: Task<Void, Never>?
    private var lastExternal: NSRunningApplication?
    private var observers: [(NotificationCenter, NSObjectProtocol)] = []
    private var permissionTimer: Timer?
    private var settingsLoadFailed = false
    private var lastLayout = ScreenCaptureService.layoutSignature()
    var offlineAvailable: Bool { portable.available }
    init(capture: CaptureSource? = nil,
         makeSnapshotCapture: @escaping @MainActor () -> CaptureSource = { ScreenCaptureService() },
         selection: SelectionSource? = nil, speech: SpeechService? = nil, portable: PortableOcrService = PortableOcrService(),
         copyResult: (() async throws -> CopyResult)? = nil,
         recognizeImage: ((CGImage) async throws -> String)? = nil, monitorSystem: Bool = true,
         hotkeys: HotkeyListening? = nil, voiceOverRunning: @escaping () -> Bool = { HotkeyService.voiceOverRunning }) {
        self.speech = speech ?? SpeechService()
        self.portable = portable
        self.copyResult = copyResult
        self.selectionForegroundPID = monitorSystem ? { NSWorkspace.shared.frontmostApplication?.processIdentifier } : { nil }
        self.capture = capture ?? ScreenCaptureService(excludeReader: true)
        self.makeSnapshotCapture = makeSnapshotCapture
        self.selection = selection ?? RegionSelection()
        self.recognizeImage = recognizeImage
        self.hotkeys = hotkeys ?? (monitorSystem ? HotkeyService() : nil)
        self.voiceOverRunning = voiceOverRunning
        if monitorSystem {
            do { settings = try store.load() }
            catch { settingsLoadFailed = true; status = "设置文件无法读取，已使用语音默认值；请重新设置识别区域后保存。" }
        }
        self.speech.settings = settings
        self.speech.onProgress = { [weak self] current, total, finished in self?.progress = (current, total, finished) }
        self.speech.onStatus = { [weak self] message in
            guard let self else { return }
            self.paused = self.speech.paused
            if !self.busy && !self.selecting { self.status = message }
        }
        self.speech.onWarning = { [weak self] in self?.notify($0) }
        self.speech.onManualStarted = { [weak self] in self?.state.didStartManual($0) }
        self.speech.onFailure = { [weak self] message in
            guard let self else { return }
            if self.state.automatic != .stopped { self.pauseAutomatic(message: message) }
            self.paused = true
            self.notify(message)
        }
        self.hotkeys?.onCommand = { [weak self] command in self?.perform(command) }
        self.hotkeys?.onFailure = { [weak self] message in self?.shortcutStatus = .failed(message) }
        guard monitorSystem else { return }
        audioDevice.onChange = { [weak self] in
            guard let self, self.speech.isPlaying || self.state.automatic == .running else { return }
            if self.state.automatic != .stopped { self.pauseAutomatic(message: "音频输出设备已变化，请按 CapsLock+Q 退出后重新开始。") }
            else { self.speech.pause(); self.paused = true; self.status = "音频输出设备已变化，请确认设备后继续朗读。" }
        }
        audioDevice.start()
        lastExternal = NSWorkspace.shared.frontmostApplication
        observe(NSWorkspace.shared.notificationCenter, NSWorkspace.didActivateApplicationNotification) { [weak self] note in
            if let app = note.userInfo?[NSWorkspace.applicationUserInfoKey] as? NSRunningApplication,
               app.processIdentifier != getpid() { self?.lastExternal = app }
        }
        for name in [NSWorkspace.willSleepNotification, NSWorkspace.sessionDidResignActiveNotification] {
            observe(NSWorkspace.shared.notificationCenter, name) { [weak self] _ in self?.lock() }
        }
        for name in [NSWorkspace.didWakeNotification, NSWorkspace.sessionDidBecomeActiveNotification] {
            observe(NSWorkspace.shared.notificationCenter, name) { [weak self] _ in self?.unlock() }
        }
        let distributed = DistributedNotificationCenter.default()
        for name in ["com.apple.screenIsLocked", "com.apple.screensaver.didstart"] {
            observe(distributed, Notification.Name(name)) { [weak self] _ in self?.lock() }
        }
        for name in ["com.apple.screenIsUnlocked", "com.apple.screensaver.didstop"] {
            observe(distributed, Notification.Name(name)) { [weak self] _ in self?.unlock() }
        }
        observe(NotificationCenter.default, NSApplication.didChangeScreenParametersNotification) { [weak self] _ in
            guard let self else { return }
            let layout = ScreenCaptureService.layoutSignature()
            guard layout != self.lastLayout else { return }
            self.lastLayout = layout
            self.state.invalidate()
            self.invalidateWork()
            if self.state.selectionOrigin != nil { self.state.cancelAutoSelection() }
            if self.state.automatic != .stopped { self.pauseAutomatic(message: "显示器布局已变化，请重新框选自动区域。") }
            else { self.status = "显示器布局已变化；原固定区域需重新确认。" }
        }
        observe(NotificationCenter.default, NSApplication.didBecomeActiveNotification) { [weak self] _ in
            self?.refreshPermissions(retryHotkeys: true)
        }
        refreshPermissions()
        permissionTimer = Timer.scheduledTimer(withTimeInterval: 2, repeats: true) { [weak self] _ in
            Task { @MainActor in self?.refreshPermissions() }
        }
    }

    private func observe(_ center: NotificationCenter, _ name: Notification.Name, _ action: @escaping (Notification) -> Void) {
        let token = center.addObserver(forName: name, object: nil, queue: .main) { note in
            MainActor.assumeIsolated { action(note) }
        }
        observers.append((center, token))
    }

    func perform(_ command: ReaderCommand) {
        guard !state.locked || command == .stop else { status = "会话尚未恢复，请解锁后重试。"; return }
        switch command {
        case .copy: copySelection()
        case .select, .setRegion, .autoSelect: select(command)
        case .readRegion: readRegion()
        case .autoPause:
            copyWork?.cancel()
            if state.automatic != .stopped {
                stopReading("已退出字幕识别。")
            } else if !selecting {
                guard let region = state.autoRegion else { notify("请先按 CapsLock+Shift+Q 框选字幕区域。"); return }
                guard valid(region) else { notify("字幕区域已失效，请按 CapsLock+Shift+Q 重新框选。"); return }
                startAutomatic(region)
            }
        case .pause:
            if state.interludeReturnsToRunning != nil {
                guard interludeSpeaking else { return }
                speech.togglePause(); paused = speech.paused
                status = paused ? "插读语音已暂停" : "继续插读"
            } else if state.automatic == .running {
                state.toggleSubtitleSpeech()
                if state.subtitleSpeechPaused { speech.pause() } else { speech.resumePreservingProgress() }
                paused = speech.paused
                status = paused ? "字幕语音已暂停，继续识别并排队。" : "继续朗读字幕"
            } else if state.automatic == .paused {
                status = "字幕识别已挂起，按 CapsLock+Q 退出后重新开始。"
            } else {
                guard speech.isPlaying || speech.paused else { return }
                speech.togglePause()
                paused = speech.paused
                if !selecting { status = paused ? "已暂停" : "继续朗读" }
            }
        case .stop: stopReading("已停止")
        case .previous, .next:
            if usesSubtitleNavigation {
                guard state.automatic == .running else { return }
                if command == .previous {
                    if speech.previousCue() { status = "回听字幕中" }
                } else if speech.skipCue(observed: tracker.cue) {
                    status = speech.isPlaying ? "已前进到下一条字幕" : "已跳过当前字幕，等待新字幕。"
                }
            } else { speech.skip(command == .previous ? -1 : 1) }
        }
    }

    private func stopReading(_ message: String) {
        state.stop(); invalidateWork(releaseOCR: true); speech.stop(); tracker.reset()
        interludeSpeaking = false; paused = false; status = message
        dismissNotice?()
    }
    private func notify(_ message: String) { status = message; showNotice?(message) }
    func readClipboard() {
        guard !state.locked else { return }
        guard let value = NSPasteboard.general.string(forType: .string), !value.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else {
            _ = beginManual(); status = "剪贴板没有文本。"; return
        }
        readManual(value)
    }
    func openShortcutHelp(openInBrowser: (URL) async throws -> Void = { page in
        // 只用 HTTPS 协议查询默认浏览器，交给它打开的是随包的本地文件。
        let workspace = NSWorkspace.shared
        guard let browser = workspace.urlForApplication(toOpen: URL(string: "https://localhost")!) else {
            throw ReaderFailure.message("未找到默认浏览器。")
        }
        _ = try await workspace.open([page], withApplicationAt: browser, configuration: .init())
    }) async {
        let bundle = Bundle.main.bundleURL.pathExtension == "app" ? Bundle.main : Bundle.module
        guard let page = bundle.url(forResource: "shortcuts", withExtension: "html", subdirectory: "help") else {
            notify("未找到按键帮助，请重新解压完整应用。")
            return
        }
        do { try await openInBrowser(page) }
        catch { notify("无法打开按键帮助。" + error.localizedDescription) }
    }

    func testVoice() {
        guard !state.locked else { return }
        _ = beginManual()
        let sample = "当你为错过太阳而哭泣的时候，你也要再错过群星了。\r\nIf you shed tears when you miss the sun, you also miss the stars."
        text = sample; paused = false; status = "正在试听中英文声音"
        speech.read(sample, remember: false, bilingual: true)
    }

    private func beginManual() -> UInt64 {
        let wasAuto = state.automatic != .stopped
        let token = state.beginManual()
        invalidateWork()
        if wasAuto { speech.stop(); tracker.reset(); paused = false }
        return token
    }
    private func readManual(_ value: String) {
        guard !state.locked else { return }
        let value = value.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !value.isEmpty else { status = "没有可朗读的文字。"; return }
        guard value.count <= 500_000 else { status = "文本超过 50 万字，请分段朗读。"; return }
        _ = beginManual()
        text = value
        paused = false; status = "正在准备语音"
        speech.read(value)
    }
    private func copySelection() {
        copyWork?.cancel()
        if selecting || busy {
            let origin = state.selectionOrigin
            state.invalidate()
            invalidateWork()
            if let origin { restoreSelection(wasPlaying: origin == .running) }
            else { afterCancelledManualSelection() }
        }
        let token = state.generation
        let foreground = NSWorkspace.shared.frontmostApplication
        let target = foreground?.processIdentifier == getpid() ? lastExternal : foreground
        status = "正在复制选中文字"
        copyWork = Task { [weak self] in
            guard let self else { return }
            do {
                try self.check(token)
                let result: CopyResult
                if let copyResult = self.copyResult { result = try await copyResult() }
                else {
                    guard let target, target.processIdentifier != getpid(), !target.isTerminated else {
                        throw ReaderFailure.message("请先切换到有选中文字的应用。")
                    }
                    if NSWorkspace.shared.frontmostApplication?.processIdentifier == getpid() {
                        self.hidePanel?(); target.activate(options: [])
                        try await Task.sleep(nanoseconds: 180_000_000)
                    }
                    result = try await self.clipboard.copy(from: target, shortcut: self.settings.copyShortcut, waitForRelease: { self.hotkeys?.copyChordHeld ?? false })
                }
                try self.check(token)
                let value: String
                switch result {
                case .text(let copied): value = copied.trimmingCharacters(in: .whitespacesAndNewlines)
                case .noSelection: value = self.state.replayText
                }
                guard !value.isEmpty else { self.notify("没有可读的选区或本次运行的手动朗读历史。"); return }
                guard value.count <= 500_000 else { self.notify("文本超过 50 万字，请分段朗读。"); return }
                self.copyWork = nil
                if self.state.automatic != .stopped {
                    self.state.invalidate(); self.invalidateWork(); self.beginInterlude(); self.readInterlude(value)
                } else { self.readManual(value) }
            } catch {
                guard self.state.accepts(token), !Task.isCancelled else { return }
                self.notify(error.localizedDescription)
            }
        }
    }

    private func readRegion() {
        dismissNotice?()
        // A 已确定截图目标，无须像 S 一样等框选。替代重框或上一轮插读时保留原返回资格。
        if state.selectionOrigin != nil { state.cancelAutoSelection() }
        let isInterlude = state.automatic != .stopped
        let token: UInt64
        if isInterlude {
            token = state.invalidate(); invalidateWork(); beginInterlude()
        } else { token = beginManual() }
        if settingsLoadFailed || settings.manualRegion.map({ !valid($0) }) == true {
            if isInterlude { finishInterludeIfReady() }
            notify("固定区域已失效。请按 CapsLock+Shift+A 重新框选，或在框选时按 ⌘A 或 Ctrl+A 恢复全屏。")
            return
        }
        let region = settings.manualRegion?.rect
        busy = true; status = "正在识别屏幕"
        work = Task { [weak self] in
            guard let self else { return }
            do {
                let image = try await self.snapshot(region: region, token: token, stopBeforeSelection: false)
                try self.check(token)
                let result = try await self.recognize(image)
                try self.check(token)
                self.busy = false
                if isInterlude { self.readInterlude(result) } else { self.readManual(result) }
            } catch { self.report(error, token: token, finishInterlude: isInterlude) }
        }
    }

    private func select(_ command: ReaderCommand) {
        dismissNotice?()
        let restoringRunning = state.selectionOrigin == .running || state.automatic == .running
        let isAuto = command == .autoSelect
        let isInterlude = command == .select && state.automatic != .stopped
        let wasPlaying = restoringRunning
        let token: UInt64
        if isAuto {
            if state.interludeReturnsToRunning != nil { pauseAutomatic(message: "正在重选字幕区") }
            state.beginAutoSelection(); token = state.generation
            invalidateWork()
            if wasPlaying { speech.pause(); paused = speech.paused }
        } else if isInterlude {
            // 停采样防止遮罩进入字幕队列。拖选期间不碰语音或去重进度。
            token = state.invalidate(); invalidateWork()
        } else { token = beginManual() }
        selecting = true; busy = true
        status = "正在准备框选，Esc 取消"
        let originalPID = selectionForegroundPID()
        work = Task { [weak self] in
            guard let self else { return }
            do {
                let layout = ScreenCaptureService.layoutSignature()
                let bounds = ScreenCaptureService.desktopBounds()
                let image = try await self.snapshot(region: nil, token: token, stopBeforeSelection: true)
                try self.check(token)
                let mode: SelectionMode = isAuto ? .subtitle : command == .setRegion ? .fixed : .read
                let result: SelectionResult
                if self.selectionForegroundPID() == originalPID {
                    result = await self.selection.select(image: image, bounds: bounds, mode: mode)
                } else { result = .cancelled }
                try self.check(token)
                self.selecting = false; self.busy = false
                if result == .fullScreen, mode == .fixed { self.useFullScreen(); return }
                guard case .region(let selected) = result else {
                    if isAuto { self.restoreSelection(wasPlaying: wasPlaying) }
                    else if isInterlude { self.afterCancelledManualSelection() }
                    else { self.status = "已取消框选" }
                    return
                }
                let region = ReadingRegion(rect: selected, layout: layout)
                guard self.valid(region) else { throw ReaderFailure.message("显示器布局已变化，请重新框选。") }
                if isAuto {
                    if self.state.automatic != .stopped { self.speech.stop(); self.paused = false }
                    self.state.setAutoRegion(region); self.tracker.reset()
                    self.status = "字幕区域已设定，按 CapsLock+Q 开始朗读。"
                }
                else if command == .setRegion {
                    self.settings.manualRegion = region; self.settingsLoadFailed = false
                    self.status = "固定区域已设置，点击保存以便下次使用。"
                } else {
                    if isInterlude { self.beginInterlude() }
                    let crop = CGRect(x: (selected.minX - bounds.minX) * CGFloat(image.width) / bounds.width,
                                      y: (selected.minY - bounds.minY) * CGFloat(image.height) / bounds.height,
                                      width: selected.width * CGFloat(image.width) / bounds.width,
                                      height: selected.height * CGFloat(image.height) / bounds.height).integral
                    guard let portion = image.cropping(to: crop) else { throw ReaderFailure.message("无法读取框选图像，请重试。") }
                    self.busy = true
                    let result = try await self.recognize(portion)
                    try self.check(token)
                    self.busy = false
                    if isInterlude { self.readInterlude(result) } else { self.readManual(result) }
                }
            } catch {
                guard self.state.accepts(token), !Task.isCancelled else { return }
                self.invalidateWork()
                if isAuto { self.restoreSelection(wasPlaying: wasPlaying) }
                else if isInterlude { self.afterCancelledManualSelection() }
                self.notify(error.localizedDescription)
            }
        }
    }

    // 每次手动截图独占一个会话；旧 stop 不会阻塞或关闭新采集。
    private func snapshot(region: CGRect?, token: UInt64, stopBeforeSelection: Bool) async throws -> CGImage {
        try check(token)
        let screen = makeSnapshotCapture()
        snapshotCapture = screen
        do {
            let image = try await screen.capture(region: region)
            try check(token)
            snapshotCapture = nil
            if stopBeforeSelection { await screen.stop() }
            else { Task { await screen.stop() } }
            return image
        } catch {
            if snapshotCapture === screen {
                snapshotCapture = nil
                Task { await screen.stop() }
            }
            throw error
        }
    }

    private func restoreSelection(wasPlaying: Bool) {
        state.cancelAutoSelection()
        if wasPlaying && state.automatic == .running {
            guard speech.automatic, speech.paused else {
                pauseAutomatic(message: "原语音会话已结束，请按 CapsLock+Q 退出后重新开始。"); return
            }
            if !state.subtitleSpeechPaused { speech.resumePreservingProgress() }
        }
        paused = speech.paused || state.automatic == .paused
        status = "已取消框选，保留原区域和播放状态"
        if state.automatic == .running { launchAutomatic(token: state.generation) }
    }
    private func startAutomatic(_ region: ReadingRegion) {
        dismissNotice?(); invalidateWork()
        let token = state.startAuto(region)
        tracker.reset(); speech.beginAutomatic(); text = ""; paused = false
        status = "正在观察字幕"
        launchAutomatic(token: token)
    }
    private func beginInterlude() {
        state.beginInterlude(); interludeSpeaking = false
        speech.stop(); tracker.discardPending()
    }
    private func readInterlude(_ value: String) {
        let value = value.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !value.isEmpty, value.count <= 500_000 else {
            finishInterludeIfReady(); status = value.isEmpty ? "未识别到文字" : "识别文本过长，请缩小选区。"; return
        }
        interludeSpeaking = true; text = value; paused = false
        speech.read(value) { [weak self] in
            guard let self else { return }
            self.interludeSpeaking = false; self.finishInterludeIfReady()
        }
    }
    private func afterCancelledManualSelection() {
        status = "已取消框选，保留原朗读状态。"
        if state.interludeReturnsToRunning != nil { finishInterludeIfReady() }
        else if state.automatic == .running { launchAutomatic(token: state.generation) }
    }
    private func finishInterludeIfReady() {
        guard state.interludeReturnsToRunning != nil, !selecting, !interludeSpeaking else { return }
        state.finishInterlude()
        if state.automatic == .running {
            speech.beginAutomatic(paused: state.subtitleSpeechPaused); paused = speech.paused; text = tracker.currentText
            status = "插读结束，已返回原字幕区域。"; launchAutomatic(token: state.generation)
        } else { paused = true; status = "插读结束，字幕保持暂停。" }
    }
    private func launchAutomatic(token: UInt64) {
        automaticWork = Task { [weak self] in
            guard let self else { return }
            do {
                await self.cleanup?.value
                while self.state.accepts(token), self.state.automatic == .running, !Task.isCancelled {
                    guard let region = self.state.autoRegion, self.valid(region) else { throw ReaderFailure.message("自动区域已失效，请重新框选。") }
                    let start = ProcessInfo.processInfo.systemUptime
                    let image = try await self.capture.capture(region: region.rect)
                    let result = try await self.recognize(image)
                    try self.check(token)
                    let elapsed = ProcessInfo.processInfo.systemUptime - start
                    var sampled = start
                    var current = elapsed <= 3
                    if !current {
                        let latest = try await self.capture.capture(region: region.rect)
                        try self.check(token)
                        sampled = ProcessInfo.processInfo.systemUptime
                        current = ScreenCaptureService.samePixels(image, latest) && ProcessInfo.processInfo.systemUptime - sampled <= 3
                    }
                    if current {
                        let fragments = self.tracker.observeFragments(result, at: Int64(sampled * 1000), bufferedSeconds: self.speech.bufferedSeconds)
                        self.text = self.tracker.currentText
                        guard self.tracker.error == nil else { throw ReaderFailure.message("字幕内容超出安全范围，已暂停。请缩小区域后重试。") }
                        for fragment in fragments {
                            guard self.speech.append(fragment.text, cue: fragment.cue) else { return }
                        }
                    } else { self.status = "慢识别期间画面已变化，继续观察当前字幕" }
                    try await Task.sleep(nanoseconds: UInt64(max(0.01, 0.2 - elapsed) * 1_000_000_000))
                }
            } catch {
                guard self.state.accepts(token), !Task.isCancelled else { return }
                self.pauseAutomatic(message: error.localizedDescription)
                self.showNotice?(self.status)
            }
        }
    }
    private func pauseAutomatic(message: String) {
        state.pauseAuto()
        if state.selectionOrigin != nil { state.cancelAutoSelection() }
        invalidateWork(releaseOCR: true); interludeSpeaking = false; speech.stop(); paused = true; status = message
    }
    private func recognize(_ image: CGImage) async throws -> String {
        if let recognizeImage { return try await recognizeImage(image) }
        if settings.engine == .vision { return try await vision.recognize(image) }
        return try await portable.recognize(image, engine: settings.engine)
    }
    private func valid(_ region: ReadingRegion) -> Bool {
        region.isValid && region.layout == ScreenCaptureService.layoutSignature() && ScreenCaptureService.desktopBounds().contains(region.rect)
    }
    private func check(_ token: UInt64) throws {
        try Task.checkCancellation()
        guard state.accepts(token) else { throw CancellationError() }
    }
    private func invalidateWork(releaseOCR: Bool = false) {
        copyWork?.cancel(); copyWork = nil
        work?.cancel(); automaticWork?.cancel()
        work = nil; automaticWork = nil
        if let old = snapshotCapture {
            snapshotCapture = nil
            Task { await old.stop() }
        }
        if releaseOCR { portable.stop() }
        selection.cancel()
        selecting = false; busy = false
        let previous = cleanup
        cleanup = Task { [capture] in await previous?.value; await capture.stop() }
    }
    private func report(_ error: Error, token: UInt64, finishInterlude: Bool = false) {
        guard state.accepts(token), !Task.isCancelled else { return }
        busy = false
        let previous = cleanup
        cleanup = Task { [capture] in await previous?.value; await capture.stop() }
        if finishInterlude { finishInterludeIfReady() }
        notify(error.localizedDescription)
    }
    func lock() {
        let wasAuto = state.automatic != .stopped
        state.setLocked(true)
        if state.selectionOrigin != nil { state.cancelAutoSelection() }
        invalidateWork(releaseOCR: true); dismissNotice?(); hotkeys?.reset()
        if wasAuto { speech.stop(); interludeSpeaking = false } else { speech.pause() }; paused = true
        status = "会话已暂停；解锁后请主动恢复朗读。"
    }
    func unlock() { state.setLocked(false); hotkeys?.reset() }

    func useFullScreen() { settings.manualRegion = nil; settingsLoadFailed = false; status = "已切换为所有显示器，点击保存以便下次使用。" }
    func saveSettings() {
        settings.sanitize()
        do { try store.save(settings); status = "设置已保存" }
        catch { status = "无法保存设置：\(error.localizedDescription)" }
    }
    func refreshPermissions(retryHotkeys: Bool = false, probe: (PrivacyPermission) -> Bool = { $0.isGranted }) {
        let current = Set(PrivacyPermission.allCases.filter(probe))
        if grantedPermissions != current { grantedPermissions = current }
        if !permissionSettingsFallbacks.isDisjoint(with: current) { permissionSettingsFallbacks.subtract(current) }
        guard let hotkeys else { return }
        let blocked: ShortcutStatus? = current.count != PrivacyPermission.allCases.count ? .needsPermissions
            : (voiceOverRunning() ? .voiceOver : nil)
        if let blocked {
            if shortcutStatus == .enabled { hotkeys.stop() }
            if shortcutStatus != blocked { shortcutStatus = blocked }
            return
        }
        // 注册失败只在切回应用或条件变化时重试，不在每次定时检查里反复创建监听。
        guard shortcutStatus != .enabled, shortcutStatus.failure == nil || retryHotkeys else { return }
        do { try hotkeys.start(); shortcutStatus = .enabled }
        catch { shortcutStatus = .failed(error.localizedDescription) }
    }
    func offersPermissionSettings(_ permission: PrivacyPermission) -> Bool {
        grantedPermissions.contains(permission) || permissionSettingsFallbacks.contains(permission)
    }
    func requestPermission(_ permission: PrivacyPermission,
                           probe: (PrivacyPermission) -> Bool = { $0.isGranted },
                           request: @MainActor (PrivacyPermission) async -> Void = { await $0.requestAccess() }) async {
        guard requestingPermission == nil else { return }
        refreshPermissions(probe: probe)
        guard !offersPermissionSettings(permission) else { return }
        requestingPermission = permission
        defer { requestingPermission = nil }
        await request(permission)
        // 请求可能在用户确认之前就返回；只认预检，不能据此判断已授权或被拒绝。
        refreshPermissions(probe: probe)
        if !grantedPermissions.contains(permission) { permissionSettingsFallbacks.insert(permission) }
    }
    func openPermissionSettings(_ permission: PrivacyPermission, open: (URL) -> Bool = { NSWorkspace.shared.open($0) }) {
        guard open(permission.settingsURL) else {
            status = "无法打开设置，请手动前往：系统设置 → 隐私与安全性 → \(permission.title)。"
            return
        }
    }
    func shutdown() {
        permissionTimer?.invalidate()
        for (center, token) in observers { center.removeObserver(token) }
        observers.removeAll()
        state.stop(); invalidateWork(releaseOCR: true); speech.stop(); audioDevice.stop()
        hotkeys?.stop(); hotkeys = nil  // 已入队的权限刷新不能在退出后重开监听。
    }
}
