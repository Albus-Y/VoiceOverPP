import AppKit
import PDFKit
import ReaderCore

/// 用可控监听和未显示的生产窗口验证面板，不接触桌面、剪贴板或真实授权。
@MainActor
enum PanelIntegrationChecks {
    private final class Listener: HotkeyListening {
        var onCommand: ((ReaderCommand) -> Void)?
        var onFailure: ((String) -> Void)?
        let copyChordHeld = false
        var starts = 0, stops = 0, running = false, refuse = false
        func start() throws {
            starts += 1
            if refuse { throw ReaderFailure.message("模拟注册失败") }
            running = true
        }
        func stop() { stops += 1; running = false }
        func reset() {}
        func loseListener() { running = false; onFailure?("模拟监听中断") }
    }

    static func run(_ check: (Bool, String) -> Void) async {
        await checkListener(check)
        await checkPanel(check)
    }

    private static func checkListener(_ check: (Bool, String) -> Void) async {
        let listener = Listener()
        var voiceOver = false, grants = Set<PrivacyPermission>()
        let model = ReaderController(monitorSystem: false, hotkeys: listener, voiceOverRunning: { voiceOver })
        func refresh(retry: Bool = false) { model.refreshPermissions(retryHotkeys: retry, probe: grants.contains) }
        refresh()
        check(model.shortcutStatus == .needsPermissions && listener.starts == 0, "无权限不尝试注册监听")
        grants = [.accessibility, .inputMonitoring]; refresh(retry: true)
        check(model.shortcutStatus == .needsPermissions && listener.starts == 0, "仅有两项权限，切回也不注册")
        await model.requestPermission(.screenRecording, probe: { grants.contains($0) }) { _ in grants.insert(.screenRecording) }
        check(model.shortcutStatus == .enabled && listener.running && listener.starts == 1, "最后一项授权生效即自动开启，无需保存或点击开关")
        refresh(); refresh(retry: true)
        check(listener.starts == 1 && listener.stops == 0, "权限轮询和重复激活不重装健康的监听")
        listener.onCommand?(.stop)
        check(model.status == "已停止", "自动启动的监听仍分派原有朗读命令")
        for item in PrivacyPermission.allCases {
            let starts = listener.starts, stops = listener.stops
            grants.remove(item); refresh(); refresh()
            check(model.shortcutStatus == .needsPermissions && !listener.running && listener.stops == stops + 1 && listener.starts == starts,
                  "撤销\(item.title)后只停一次")
            grants.insert(item); refresh()
            check(model.shortcutStatus == .enabled && listener.running && listener.starts == starts + 1, "补回\(item.title)后自动恢复")
        }
        let starts = listener.starts, stops = listener.stops
        voiceOver = true; refresh(); refresh(retry: true)
        check(model.shortcutStatus == .voiceOver && !listener.running && listener.starts == starts && listener.stops == stops + 1,
              "VoiceOver 占用时停止监听，激活不争抢")
        voiceOver = false; listener.refuse = true; refresh()
        check(model.shortcutStatus == .failed("模拟注册失败") && model.status == "模拟注册失败" && !listener.running, "系统注册失败不显示已开启")
        listener.refuse = false; refresh(); refresh()
        check(listener.starts == starts + 1 && !listener.running, "注册失败不随轮询反复申请监听")
        refresh(retry: true)
        check(model.shortcutStatus == .enabled && listener.running && model.status != "模拟注册失败", "切回应用重试成功，消除过时的错误提示")
        listener.loseListener(); refresh()
        check(!listener.running && model.shortcutStatus == .failed("模拟监听中断"), "运行中丢失监听即转为未开启，不在轮询中重装")
        model.perform(.stop); grants.remove(.inputMonitoring); refresh(); grants.insert(.inputMonitoring); refresh()
        check(listener.running && model.shortcutStatus == .enabled && model.status == "已停止", "授权条件变化可从失败恢复，不覆盖较新的朗读状态")
        let finalStarts = listener.starts
        model.shutdown(); refresh(retry: true)
        check(!listener.running && listener.starts == finalStarts, "退出清理后，已入队的刷新不能重新启动监听")
    }

    private static func checkPanel(_ check: (Bool, String) -> Void) async {
        let model = ReaderController(monitorSystem: false, hotkeys: Listener(), voiceOverRunning: { false })
        let delegate = ReaderAppDelegate(), window = delegate.makePanel(for: model)
        defer { window.close(); model.shutdown() }
        guard let view = window.contentView else { check(false, "面板需要内容视图"); return }
        check(view.bounds.size == ReaderPanelSize.initial && window.contentMinSize == ReaderPanelSize.minimum && !window.isVisible,
              "实际窗口以紧凑默认尺寸创建，设置可调整下限（不显示测试窗口）")
        let message = String(repeating: "这是一条较长的状态提示，请确认后切回应用。", count: 3) + "检查完毕。"
        for (size, ready) in [(ReaderPanelSize.initial, false), (ReaderPanelSize.minimum, true)] {
            model.refreshPermissions(probe: { _ in ready }); model.status = ready ? message : "就绪"
            window.setContentSize(size)
            await Task.yield(); view.layoutSubtreeIfNeeded(); window.displayIfNeeded()
            guard let document = PDFDocument(data: view.dataWithPDF(inside: view.bounds)), let page = document.page(at: 0) else {
                check(false, "无法离屏排版控制面板"); continue
            }
            let tag = "\(Int(size.width))×\(Int(size.height))", area = page.bounds(for: .mediaBox).insetBy(dx: 3, dy: 3)
            func boxes(_ text: String) -> [CGRect] {
                let matches = document.findString(text, withOptions: []).map { $0.bounds(for: page) }
                if !matches.isEmpty { return matches }
                // macOS PDF 字体可能将“音”导出为同形康熙部首。保留原字符位置进行测量。
                let raw = page.string ?? "", normalized = raw.precomposedStringWithCompatibilityMapping
                guard normalized.utf16.count == raw.utf16.count, let range = normalized.range(of: text),
                      let match = page.selection(for: NSRange(range, in: normalized)) else { return [] }
                return [match.bounds(for: page)]
            }
            let expected = ["VoiceOver++", "按键帮助", "朗读内容", "语音设置", "识别与复制", "中文声音", "英文声音", "中文语速", "英文语速", "音量", "中英自动切换", "复制组合", "识别引擎", "测试声音", "保存设置"]
            let missing = expected.filter { !boxes($0).contains(where: area.contains) }
            check(view.bounds.size == size && missing.isEmpty, "\(tag) 正文与完整语音设置在内容边界内\(missing.isEmpty ? "" : "：" + missing.joined(separator: "、"))")
            let names = PrivacyPermission.allCases.compactMap { boxes($0.title).first }
            let actions = boxes(ready ? "打开设置" : "申请权限").sorted { $0.minX < $1.minX }
            let aligned = zip(names, actions).allSatisfy { label, action in
                area.contains(label) && area.contains(action) && label.maxX <= action.minX && abs(label.midY - action.midY) < 18
            }
            check(names.count == 3 && actions.count == 3 && aligned && zip(actions, names.dropFirst()).allSatisfy { $0.maxX < $1.minX },
                  "\(tag) 三个权限及各自按钮从左到右完整排列、互不重叠")
            let shortcut = boxes("CapsLock").first, badge = boxes(ready ? "已开启" : "请先设置权限").first
            let footer = boxes(ready ? "检查完毕" : "就绪").first
            if let shortcut, let badge, let footer, let save = boxes("保存设置").first, let first = actions.first {
                check([shortcut, badge, footer].allSatisfy(area.contains) && shortcut.maxX < badge.minX && abs(shortcut.midY - badge.midY) < 5
                      && footer.minY > shortcut.maxY && shortcut.minY > first.maxY && first.minY > save.maxY,
                      "\(tag) 状态在快捷键右侧；预览状态末字、权限、底部按钮不裁切或重叠")
            } else { check(false, "\(tag) 快捷键状态、权限或页脚缺失") }
            let plain = (page.string ?? "").filter { !$0.isWhitespace }
            let removed = ["复制选区", "框选朗读", "朗读屏幕", "上一条字幕", "下一条字幕", "上一句", "下一句", "朗读文本", "朗读剪贴板", "固定区域", "改为全屏", "系统权限", "请在macOS", "按住CapsLock", "关闭窗口后"]
            check(!removed.contains(where: plain.contains) && !window.isVisible, "\(tag) 面板没有旧工具条、区域行或指导文案")
        }

        var openedPage: URL?
        await model.openShortcutHelp { openedPage = $0 }
        let html = openedPage.flatMap { try? String(contentsOf: $0, encoding: .utf8) }
        check(openedPage?.isFileURL == true && openedPage?.lastPathComponent == "shortcuts.html" &&
              html?.contains("<title>按键帮助 · VoiceOver++</title>") == true, "按键帮助将随包的本地网页交给浏览器")
        await model.openShortcutHelp { _ in throw ReaderFailure.message("模拟浏览器启动失败") }
        check(model.status.contains("模拟浏览器启动失败"), "打开帮助失败时显示原因")
        model.settings.volume = 0
        model.testVoice()
        let lines = model.text.components(separatedBy: "\r\n")
        check(lines == ["当你为错过太阳而哭泣的时候，你也要再错过群星了。",
                        "If you shed tears when you miss the sun, you also miss the stars."], "测试声音使用 Windows 中英文原文和换行")
    }
}
