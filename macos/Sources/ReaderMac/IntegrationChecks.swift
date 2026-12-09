import AppKit
import AVFoundation
import ReaderCore

/// 仅使用程序内生成的公开测试文字，不读取剪贴板或桌面，也不申请权限。
@MainActor
enum IntegrationChecks {
    static func run() async -> Int32 {
        var failures = 0
        func check(_ condition: Bool, _ name: String) {
            print("\(condition ? "PASS" : "FAIL") \(name)")
            if !condition { failures += 1 }
        }
        print("Permissions (preflight only): accessibility=\(HotkeyService.hasAccessibility), screen=\(CGPreflightScreenCaptureAccess()), input=\(HotkeyService.hasInputMonitoring)")
        check(!SpeechService.voices.isEmpty, "系统可枚举语音")
        let defaults = ReaderSettings()
        for (identifier, language) in [(defaults.chineseVoice, "zh-CN"), (defaults.englishVoice, "en-US")] {
            let systemVoice = AVSpeechSynthesisVoice(language: language)?.identifier
            let installed = SpeechService.voices.contains { $0.identifier == identifier }
            check(SpeechService.voice(identifier: identifier, language: language)?.identifier == (installed ? identifier : systemVoice),
                  "默认声音按标识选择或按语言回退（\(language)）")
            for value in ["", "nonexistent.test.voice"] {
                check(SpeechService.voice(identifier: value, language: language)?.identifier == systemVoice,
                      "系统默认或不可用声音遵循语言（\(language)）")
            }
        }
        checkWindowMenu(check)
        await checkPermissions(check)
        await PanelIntegrationChecks.run(check)
        SelectionIntegrationChecks.run(check)
        let image = makeImage("持续朗读测试 Hello 123")
        let vision = VisionOcrService()
        do {
            let text = try await vision.recognize(image)
            check(text.contains("Hello") && text.contains("123") && text.contains("朗读"), "Vision 中英文合成图识别")
            let pending = Task { try await vision.recognize(image) }
            pending.cancel()
            do { _ = try await pending.value; check(false, "Vision 取消") }
            catch is CancellationError { check(true, "Vision 取消") }
            catch { check(false, "Vision 取消错误类型") }
        } catch { check(false, "Vision 识别：\(error.localizedDescription)") }
        let arguments = CommandLine.arguments
        let root = arguments.firstIndex(of: "--ocr-root").flatMap { $0 + 1 < arguments.count ? URL(fileURLWithPath: arguments[$0 + 1]) : nil }
        let portable = PortableOcrService(root: root)
        check(portable.available, "自带离线运行库")
        if portable.available {
            for engine in [OcrEngine.tiny, .small] {
                do {
                    let start = ProcessInfo.processInfo.systemUptime
                    let text = try await portable.recognize(image, engine: engine)
                    check(text.contains("Hello") && text.contains("123") && text.contains("朗读"), "\(engine.title) 中英文合成图识别")
                    print("\(engine.title) coldSeconds=\(String(format: "%.3f", ProcessInfo.processInfo.systemUptime - start))")
                    let warmStart = ProcessInfo.processInfo.systemUptime
                    _ = try await portable.recognize(image, engine: engine)
                    print("\(engine.title) warmSeconds=\(String(format: "%.3f", ProcessInfo.processInfo.systemUptime - warmStart))")
                } catch { check(false, "\(engine.title)：\(error.localizedDescription)") }
            }
        }
        portable.stop()
        if portable.available { await SubtitleIntegrationChecks.checkWorkerReuse(image, root: root, check: check) }
        // 音量为零，验证真实系统回调和停止后的迟到回调隔离，不进行听感验收。
        let speech = SpeechService()
        speech.settings.volume = 0
        speech.settings.speechRate = 1
        var starts: [String] = []
        speech.onManualStarted = { starts.append($0) }
        speech.read("朗读测试。Hello.")
        let deadline = ProcessInfo.processInfo.systemUptime + 12
        while starts.isEmpty && ProcessInfo.processInfo.systemUptime < deadline { try? await Task.sleep(nanoseconds: 50_000_000) }
        check(starts.count == 1, "手动语音开始回调只记录一次历史")
        speech.pause()
        check(speech.paused, "语音暂停状态")
        speech.stop()
        let count = starts.count
        try? await Task.sleep(nanoseconds: 300_000_000)
        check(!speech.isPlaying && starts.count == count, "停止后回调不能重启语音")
        speech.beginAutomatic()
        check(speech.append("自动字幕测试。"), "自动字幕追加")
        try? await Task.sleep(nanoseconds: 400_000_000)
        check(starts.count == count, "自动语音不污染手动历史")
        speech.stop()
        speech.beginAutomatic()
        _ = speech.append(String(repeating: "旧字幕。", count: 15), cue: 1)
        _ = speech.append("旧字幕补字。", cue: 1)
        _ = speech.append(String(repeating: "新的字幕。", count: 10), cue: 2)
        check(speech.skipCue(observed: 2), "立即跳过第一整条字幕")
        _ = speech.append("迟到的旧补字。", cue: 1)
        func playing(_ cue: Int) async -> Bool {
            let deadline = ProcessInfo.processInfo.systemUptime + 5
            while speech.playingCue != cue && ProcessInfo.processInfo.systemUptime < deadline { try? await Task.sleep(nanoseconds: 20_000_000) }
            return speech.playingCue == cue
        }
        check(await playing(2), "跳过旧条后 AVSpeechSynthesizer 开始播放排队的下一条")
        check(speech.skipCue(observed: 2) && !speech.skipCue(observed: 2), "重复跳过不消耗未来字幕")
        _ = speech.append("第二条补字。", cue: 2)
        check(!speech.isPlaying, "跳过后同条补字不会出声")
        speech.stop()
        // 从第二条回到第一条。已读前缀、同条尾和新的实时字幕各出现一次。
        speech.beginAutomatic()
        let first = "第一条。", tail = "补字。", second = "接下来。", third = "仍接收新条。"
        _ = speech.append(first, cue: 1); _ = speech.append(tail, cue: 1); _ = speech.append(second, cue: 2)
        check(!speech.previousCue(), "首条之前无回听，不改变播放")
        check(speech.skipCue(observed: 2) && speech.previousCue(), "未收到语音开始回调也能连续右、左导航")
        _ = speech.append(third, cue: 3)
        let characters = Double((first + tail + second + third).count)
        check(abs(speech.bufferedSeconds * 12 - characters) < 0.001, "回听队列含整条补字与新字幕，不丢失或重复")
        check(await playing(1), "原生语音开始回听上一条")
        check(speech.skipCue(observed: 3), "回听时向右只跳过正在听的条目")
        check(await playing(2), "前进落到第二条而非最新观察到的第三条")
        check(await playing(3), "回听期间到达的新字幕按顺序自然播放")
        check(speech.skipCue(observed: 3) && !speech.skipCue(observed: 3) && !speech.isPlaying, "等待时连按右键不吞未来条目")
        check(speech.previousCue(), "等待新条时可重听最近一条")
        check(await playing(3), "等待时回听落到最近一条")
        check(speech.previousCue() && speech.previousCue() && !speech.previousCue(), "连按左键逐条回到首条并停在边界")
        _ = speech.append("未来的字幕。", cue: 4)
        check(speech.skipCue(observed: 4) && speech.skipCue(observed: 4) && speech.skipCue(observed: 4), "连按前进不受旧跳过编号阻塞")
        check(await playing(4), "保留未来字幕，迟到的语音回调不清空新队列")
        speech.stop(); speech.beginAutomatic()
        check(!speech.previousCue() && !speech.isPlaying && starts.count == count, "停止、重开不带入回听历史或污染手动历史")
        speech.stop()
        await SpeechRecoveryChecks.run(check)
        await SubtitleIntegrationChecks.run(image, changed: makeImage("不同内容"), check: check)
        print("Integration failures: \(failures)")
        return failures == 0 ? 0 : 1
    }

    private final class MenuWindow: NSWindow {
        var received: [String] = []
        override func performClose(_ sender: Any?) { received.append("w") }
        override func performMiniaturize(_ sender: Any?) { received.append("m") }
    }
    private static func checkWindowMenu(_ check: (Bool, String) -> Void) {
        let delegate = ReaderAppDelegate(), menus = delegate.makeMainMenu()
        let reading = menus.main.item(withTitle: "朗读")?.submenu
        let titles = ["开始 / 退出字幕", "朗读剪贴板", "复制选区并朗读", "上一句／上一条字幕", "下一句／下一条字幕", "改为全屏"]
        check(titles.allSatisfy { title in
            guard let item = reading?.item(withTitle: title), let action = item.action else { return false }
            return item.target === delegate && delegate.responds(to: action)
        }, "移出面板的朗读、导航和恢复全屏仍有菜单入口")
        // 使用实际菜单与无目标的 AppKit 响应链，不抢前台、不向其他应用发送按键。
        let window = MenuWindow(contentRect: .zero, styleMask: [.titled, .closable, .miniaturizable], backing: .buffered, defer: true)
        let original = NSApp.nextResponder
        NSApp.nextResponder = window
        defer { NSApp.nextResponder = original }
        for (key, code): (String, UInt16) in [("w", 13), ("m", 46)] {
            let event = NSEvent.keyEvent(with: .keyDown, location: .zero, modifierFlags: .command, timestamp: 0,
                                         windowNumber: 0, context: nil, characters: key, charactersIgnoringModifiers: key,
                                         isARepeat: false, keyCode: code)!
            check(menus.main.performKeyEquivalent(with: event) && window.received.last == key, "⌘\(key.uppercased()) 通过菜单转发给窗口")
        }
        check(menus.main.items.contains { $0.submenu === menus.windows } && !delegate.windowShouldClose(window)
              && !delegate.applicationShouldTerminateAfterLastWindowClosed(NSApp), "窗口菜单已挂接，关闭控制面板不退出应用")
    }

    private static func checkPermissions(_ check: (Bool, String) -> Void) async {
        let model = ReaderController(monitorSystem: false)
        let pages: [(PrivacyPermission, String)] = [(.accessibility, "Privacy_Accessibility"),
                                                  (.inputMonitoring, "Privacy_ListenEvent"),
                                                  (.screenRecording, "Privacy_ScreenCapture")]
        check(PrivacyPermission.allCases == pages.map(\.0), "面板包含三个独立权限入口")
        for (permission, anchor) in pages {
            var grants: Set<PrivacyPermission> = [], requests: [PrivacyPermission] = []
            let probe: (PrivacyPermission) -> Bool = { grants.contains($0) }
            model.refreshPermissions(probe: probe)
            check(!PrivacyPermission.allCases.contains(where: model.offersPermissionSettings), "未授权时三个按钮均可申请")
            await model.requestPermission(permission, probe: probe) { item in
                requests.append(item)
                check(model.requestingPermission == item, "申请中显示对应项目：\(item.title)")
                let other: PrivacyPermission = item == .accessibility ? .inputMonitoring : .accessibility
                for duplicate in [item, other] {
                    await model.requestPermission(duplicate, probe: probe) { requests.append($0) }
                }
            }
            check(requests == [permission] && model.requestingPermission == nil, "只请求点击的一项，未返回时不叠加申请：\(permission.title)")
            check(model.grantedPermissions.isEmpty && PrivacyPermission.allCases.filter(model.offersPermissionSettings) == [permission],
                  "未生效不算授权，仅该项提供设置后备：\(permission.title)")
            await model.requestPermission(permission, probe: probe) { requests.append($0) }
            check(requests == [permission], "不重复触发已经申请过的系统提示：\(permission.title)")
            var opened: [URL] = []
            model.openPermissionSettings(permission) { opened.append($0); return true }
            check(opened.map(\.absoluteString) == ["x-apple.systempreferences:com.apple.preference.security?\(anchor)"],
                  "设置按钮指向对应的隐私页面：\(permission.title)")
            check(NSWorkspace.shared.urlForApplication(toOpen: permission.settingsURL) != nil, "系统可处理设置链接：\(permission.title)")
            model.openPermissionSettings(permission) { _ in false }
            check(model.grantedPermissions.isEmpty && model.status.contains("隐私与安全性 → \(permission.title)"),
                  "系统设置打不开时说明手动路径，不改变授权：\(permission.title)")

            grants.insert(permission); model.refreshPermissions(probe: probe)
            await model.requestPermission(permission, probe: probe) { requests.append($0) }
            check(model.grantedPermissions == [permission] && requests == [permission], "切回后识别已授予，不再申请：\(permission.title)")
            grants.remove(permission); model.refreshPermissions(probe: probe)
            check(!model.offersPermissionSettings(permission), "已生效的权限撤销后可以再次申请：\(permission.title)")
            await model.requestPermission(permission, probe: probe) { requests.append($0); grants.insert($0) }
            check(model.grantedPermissions == [permission] && requests == [permission, permission],
                  "同一次请求中生效也按预检刷新：\(permission.title)")
        }
    }

    private static func makeImage(_ text: String) -> CGImage {
        let width = 1000, height = 180
        let context = CGContext(data: nil, width: width, height: height, bitsPerComponent: 8, bytesPerRow: 0,
                                space: CGColorSpaceCreateDeviceRGB(), bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue)!
        context.setFillColor(CGColor(gray: 1, alpha: 1)); context.fill(CGRect(x: 0, y: 0, width: width, height: height))
        NSGraphicsContext.saveGraphicsState()
        NSGraphicsContext.current = NSGraphicsContext(cgContext: context, flipped: false)
        text.draw(at: CGPoint(x: 35, y: 60), withAttributes: [.font: NSFont.systemFont(ofSize: 48, weight: .bold), .foregroundColor: NSColor.black])
        NSGraphicsContext.restoreGraphicsState()
        return context.makeImage()!
    }
}
