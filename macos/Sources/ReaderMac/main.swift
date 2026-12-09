import AppKit
import SwiftUI

@MainActor
final class ReaderAppDelegate: NSObject, NSApplicationDelegate, NSWindowDelegate {
    private var controller: ReaderController!
    private var window: NSWindow!
    private var statusItem: NSStatusItem!
    private let tray = NSMenu()
    private var notice: NSPanel?
    private var noticeMessage: String?
    private var dismissTask: Task<Void, Never>?
    private static let reopen = Notification.Name("org.albusy.ContinuousReader.showPanel")

    func applicationDidFinishLaunching(_ notification: Notification) {
        let identifier = Bundle.main.bundleIdentifier ?? "org.albusy.ContinuousReader"
        if let existing = NSRunningApplication.runningApplications(withBundleIdentifier: identifier).first(where: { $0.processIdentifier != getpid() }) {
            DistributedNotificationCenter.default().postNotificationName(Self.reopen, object: nil, userInfo: nil, deliverImmediately: true)
            if existing.activationPolicy == .regular { existing.activate(options: []) }
            NSApp.terminate(nil)
            return
        }
        controller = ReaderController()
        let menus = makeMainMenu()
        NSApp.mainMenu = menus.main
        NSApp.windowsMenu = menus.windows
        setupWindowAndTray()
        DistributedNotificationCenter.default().addObserver(self, selector: #selector(showPanel), name: Self.reopen, object: nil)
    }

    func makeMainMenu() -> (main: NSMenu, windows: NSMenu) {
        let menu = NSMenu()
        let appItem = NSMenuItem()
        let appMenu = NSMenu()
        appMenu.addItem(withTitle: "关于 VoiceOver++", action: #selector(NSApplication.orderFrontStandardAboutPanel(_:)), keyEquivalent: "")
        appMenu.addItem(.separator())
        appMenu.addItem(withTitle: "退出 VoiceOver++", action: #selector(quit), keyEquivalent: "q").target = self
        appItem.submenu = appMenu
        menu.addItem(appItem)
        let fileMenu = NSMenu(title: "文件")
        fileMenu.addItem(withTitle: "关闭窗口", action: #selector(NSWindow.performClose(_:)), keyEquivalent: "w")
        let file = NSMenuItem(title: "文件", action: nil, keyEquivalent: "")
        file.submenu = fileMenu; menu.addItem(file)
        let edit = NSMenuItem()
        let editMenu = NSMenu(title: "编辑")
        for (title, action, key) in [("撤销", Selector(("undo:")), "z"), ("剪切", #selector(NSText.cut(_:)), "x"),
                                     ("复制", #selector(NSText.copy(_:)), "c"), ("粘贴", #selector(NSText.paste(_:)), "v"),
                                     ("全选", #selector(NSText.selectAll(_:)), "a")] {
            editMenu.addItem(withTitle: title, action: action, keyEquivalent: key)
        }
        edit.submenu = editMenu; menu.addItem(edit)
        let reading = NSMenuItem(title: "朗读", action: nil, keyEquivalent: "")
        let readingMenu = NSMenu(title: "朗读")
        for (title, action) in [("朗读剪贴板", #selector(readClipboard)), ("复制选区并朗读", #selector(copySelection))] {
            readingMenu.addItem(withTitle: title, action: action, keyEquivalent: "").target = self
        }
        addReadingCommands(to: readingMenu)
        readingMenu.addItem(.separator())
        readingMenu.addItem(withTitle: "上一句／上一条字幕", action: #selector(previous), keyEquivalent: "").target = self
        readingMenu.addItem(withTitle: "下一句／下一条字幕", action: #selector(next), keyEquivalent: "").target = self
        readingMenu.addItem(.separator())
        readingMenu.addItem(withTitle: "改为全屏", action: #selector(useFullScreen), keyEquivalent: "").target = self
        reading.submenu = readingMenu; menu.addItem(reading)
        let windows = NSMenuItem(title: "窗口", action: nil, keyEquivalent: "")
        let windowsMenu = NSMenu(title: "窗口")
        windowsMenu.addItem(withTitle: "最小化", action: #selector(NSWindow.performMiniaturize(_:)), keyEquivalent: "m")
        windows.submenu = windowsMenu; menu.addItem(windows)
        return (menu, windowsMenu)
    }

    func makePanel(for controller: ReaderController) -> NSWindow {
        let window = NSWindow(contentRect: NSRect(origin: .zero, size: ReaderPanelSize.initial),
                              styleMask: [.titled, .closable, .miniaturizable, .resizable], backing: .buffered, defer: false)
        window.title = "VoiceOver++ · 控制面板"
        window.appearance = NSAppearance(named: .darkAqua)
        window.isReleasedWhenClosed = false
        window.delegate = self
        window.contentView = NSHostingView(rootView: ReaderView(model: controller))
        window.contentMinSize = ReaderPanelSize.minimum
        window.setContentSize(ReaderPanelSize.initial)
        return window
    }
    private func setupWindowAndTray() {
        window = makePanel(for: controller)
        window.center()
        controller.hidePanel = { [weak self] in self?.hidePanel() }
        controller.showNotice = { [weak self] message in self?.showNotice(message) }
        controller.dismissNotice = { [weak self] in self?.hideNotice() }
        statusItem = NSStatusBar.system.statusItem(withLength: NSStatusItem.squareLength)
        if let button = statusItem.button {
            button.image = NSImage(systemSymbolName: "waveform", accessibilityDescription: "VoiceOver++")
            button.toolTip = "VoiceOver++"
            button.target = self; button.action = #selector(statusClick(_:))
            button.sendAction(on: [.leftMouseUp, .rightMouseUp])
            button.setAccessibilityCustomActions([NSAccessibilityCustomAction(name: "打开朗读操作菜单") { [weak self, weak button] in
                guard let self, let button else { return false }
                self.openTray(button); return true
            }])
        }
        tray.addItem(withTitle: "显示控制面板", action: #selector(showPanel), keyEquivalent: "").target = self
        tray.addItem(withTitle: "朗读剪贴板", action: #selector(readClipboard), keyEquivalent: "").target = self
        tray.addItem(withTitle: "复制选区并朗读", action: #selector(copySelection), keyEquivalent: "").target = self
        addReadingCommands(to: tray)
        tray.addItem(.separator())
        tray.addItem(withTitle: "退出 VoiceOver++", action: #selector(quit), keyEquivalent: "q").target = self
        showPanel()
    }
    private func addReadingCommands(to menu: NSMenu) {
        for (title, action) in [("框选朗读", #selector(readSelection)), ("识别固定区域 / 全屏", #selector(readRegion)),
                                ("设定固定区域", #selector(setRegion)), ("设定字幕区域", #selector(setSubtitleRegion)),
                                ("开始 / 退出字幕", #selector(toggleSubtitle)), ("暂停 / 恢复语音", #selector(togglePause)), ("停止", #selector(stop))] {
            menu.addItem(withTitle: title, action: action, keyEquivalent: "").target = self
        }
    }
    @objc private func statusClick(_ button: NSStatusBarButton) {
        if NSApp.currentEvent?.type == .rightMouseUp || NSApp.currentEvent?.modifierFlags.contains(.control) == true { openTray(button) }
        else { showPanel() }
    }
    private func openTray(_ button: NSStatusBarButton) {
        tray.popUp(positioning: nil, at: NSPoint(x: 0, y: button.bounds.minY), in: button)
    }
    @objc func showPanel() {
        hideNotice()
        if NSApp.activationPolicy() != .regular { NSApp.setActivationPolicy(.regular) }
        if window?.isMiniaturized == true { window?.deminiaturize(nil) }
        NSApp.activate(ignoringOtherApps: true)
        window?.makeKeyAndOrderFront(nil)
    }
    private func hidePanel() {
        window?.orderOut(nil)
        if NSApp.activationPolicy() == .regular { NSApp.setActivationPolicy(.accessory) }
    }
    private func hideNotice() {
        dismissTask?.cancel(); dismissTask = nil
        notice?.orderOut(nil); notice?.close(); notice = nil; noticeMessage = nil
    }
    private func showNotice(_ message: String) {
        if notice?.isVisible == true, noticeMessage == message { return }
        NSAccessibility.post(element: NSApplication.shared, notification: .announcementRequested,
                             userInfo: [.announcement: message, .priority: NSAccessibilityPriorityLevel.high.rawValue])
        guard window?.isKeyWindow != true,
              let screen = NSScreen.screens.first(where: { $0.frame.contains(NSEvent.mouseLocation) }) ?? NSScreen.main else { return }
        hideNotice()
        let label = NSTextField(wrappingLabelWithString: message)
        label.font = .systemFont(ofSize: 14, weight: .medium)
        let width = min(360, screen.visibleFrame.width - 32)
        label.preferredMaxLayoutWidth = width - 28
        let height = max(48, label.fittingSize.height + 24)
        let frame = NSRect(x: screen.visibleFrame.maxX - width - 12, y: screen.visibleFrame.maxY - height - 12, width: width, height: height)
        let panel = NSPanel(contentRect: frame, styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
        panel.isReleasedWhenClosed = false; panel.isFloatingPanel = true; panel.hidesOnDeactivate = false
        panel.level = .statusBar; panel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .ignoresCycle]
        panel.animationBehavior = .none
        panel.ignoresMouseEvents = true; panel.appearance = NSAppearance(named: .darkAqua)
        label.frame = CGRect(x: 14, y: 12, width: width - 28, height: height - 24)
        panel.contentView?.addSubview(label)
        notice = panel; noticeMessage = message; panel.orderFrontRegardless()
        dismissTask = Task { [weak self] in
            do { try await Task.sleep(nanoseconds: 4_000_000_000) } catch { return }
            self?.hideNotice()
        }
    }
    @objc private func readClipboard() { controller?.readClipboard() }
    @objc private func copySelection() { controller?.perform(.copy) }
    @objc private func previous() { controller?.perform(.previous) }
    @objc private func next() { controller?.perform(.next) }
    @objc private func useFullScreen() { controller?.useFullScreen() }
    @objc private func readSelection() { controller?.perform(.select) }
    @objc private func readRegion() { controller?.perform(.readRegion) }
    @objc private func setRegion() { controller?.perform(.setRegion) }
    @objc private func setSubtitleRegion() { controller?.perform(.autoSelect) }
    @objc private func toggleSubtitle() { controller?.perform(.autoPause) }
    @objc private func togglePause() { controller?.perform(.pause) }
    @objc private func stop() { controller?.perform(.stop) }
    @objc private func quit() { NSApp.terminate(nil) }
    func windowShouldClose(_ sender: NSWindow) -> Bool {
        if sender === window { hidePanel() } else { sender.orderOut(nil) }
        return false
    }
    func windowDidMiniaturize(_ notification: Notification) {
        if let sender = notification.object as? NSWindow, sender === window { hidePanel() }
    }
    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool { false }
    func applicationShouldHandleReopen(_ sender: NSApplication, hasVisibleWindows flag: Bool) -> Bool { showPanel(); return true }
    func applicationWillTerminate(_ notification: Notification) {
        DistributedNotificationCenter.default().removeObserver(self)
        hideNotice(); controller?.shutdown()
    }
}

MainActor.assumeIsolated {
    let app = NSApplication.shared
    if CommandLine.arguments.contains("--self-test") {
        app.setActivationPolicy(.prohibited)
        Task { @MainActor in exit(await IntegrationChecks.run()) }
        app.run()
    } else {
        let delegate = ReaderAppDelegate()
        app.delegate = delegate
        app.setActivationPolicy(.regular)
        withExtendedLifetime(delegate) { app.run() }
    }
}
