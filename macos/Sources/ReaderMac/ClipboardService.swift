import AppKit
import ApplicationServices
import ReaderCore

enum CopyResult { case text(String), noSelection }

@MainActor
final class ClipboardService {
    func copy(from application: NSRunningApplication, shortcut: CopyShortcut, waitForRelease: () -> Bool) async throws -> CopyResult {
        try Task.checkCancellation()
        guard AXIsProcessTrusted() else { throw ReaderFailure.message("复制选中文本需要辅助功能权限；也可手动复制，再从“朗读”菜单选择“朗读剪贴板”。") }
        guard application.processIdentifier != getpid(), !application.isTerminated else { throw ReaderFailure.message("请先在其他应用中选中文字，再使用 CapsLock+C。") }
        let pid = application.processIdentifier
        guard NSWorkspace.shared.frontmostApplication?.processIdentifier == pid else { throw ReaderFailure.message("前台窗口已改变，已取消复制。") }
        let deadline = ProcessInfo.processInfo.systemUptime + 2
        while waitForRelease() || !CGEventSource.flagsState(.combinedSessionState).intersection([.maskCommand, .maskControl, .maskAlternate, .maskShift]).isEmpty {
            try Task.checkCancellation()
            guard ProcessInfo.processInfo.systemUptime < deadline else { throw ReaderFailure.message("请松开快捷键后重试。") }
            try await Task.sleep(nanoseconds: 20_000_000)
        }
        guard NSWorkspace.shared.frontmostApplication?.processIdentifier == pid else { throw ReaderFailure.message("前台窗口已改变，已取消复制。") }
        var focus: CFTypeRef?
        let app = AXUIElementCreateApplication(pid)
        AXUIElementSetMessagingTimeout(app, 0.3)
        var originalWindow: CFTypeRef?
        _ = AXUIElementCopyAttributeValue(app, kAXFocusedWindowAttribute as CFString, &originalWindow)
        func checkWindow() throws {
            guard NSWorkspace.shared.frontmostApplication?.processIdentifier == pid else {
                throw ReaderFailure.message("复制期间前台窗口改变，已取消本次朗读。")
            }
            if let originalWindow {
                var current: CFTypeRef?
                guard AXUIElementCopyAttributeValue(app, kAXFocusedWindowAttribute as CFString, &current) == .success,
                      let current, CFEqual(originalWindow, current) else {
                    throw ReaderFailure.message("复制期间前台窗口改变，已取消本次朗读。")
                }
            }
        }
        var knownEmpty = false
        if AXUIElementCopyAttributeValue(app, kAXFocusedUIElementAttribute as CFString, &focus) == .success,
           let focus, CFGetTypeID(focus) == AXUIElementGetTypeID() {
            let element = unsafeBitCast(focus, to: AXUIElement.self)
            AXUIElementSetMessagingTimeout(element, 0.3)
            var selected: CFTypeRef?
            if AXUIElementCopyAttributeValue(element, kAXSelectedTextAttribute as CFString, &selected) == .success,
               let text = selected as? String { knownEmpty = text.isEmpty }
        }
        let board = NSPasteboard.general
        let before = board.changeCount
        try checkWindow()
        let key: CGKeyCode = shortcut == .controlInsert ? 114 : 8 // extended keyboard Help/Insert or C
        guard let source = CGEventSource(stateID: .privateState),
              let down = CGEvent(keyboardEventSource: source, virtualKey: key, keyDown: true),
              let up = CGEvent(keyboardEventSource: source, virtualKey: key, keyDown: false) else {
            throw ReaderFailure.message("无法发送复制快捷键。")
        }
        try Task.checkCancellation()
        for event in [down, up] {
            event.flags = shortcut == .commandC ? .maskCommand : .maskControl
            event.setIntegerValueField(.eventSourceUserData, value: HotkeyService.injectedMarker)
            event.post(tap: .cgSessionEventTap)
        }
        let copyDeadline = ProcessInfo.processInfo.systemUptime + 2
        repeat {
            try Task.checkCancellation()
            try checkWindow()
            if board.changeCount != before {
                let version = board.changeCount
                guard let text = board.string(forType: .string), board.changeCount == version,
                      !text.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else {
                    throw ReaderFailure.message("剪贴板未返回可朗读的文本。")
                }
                return .text(text)
            }
            try await Task.sleep(nanoseconds: 25_000_000)
        } while ProcessInfo.processInfo.systemUptime < copyDeadline
        if knownEmpty, let focus {
            // 等待复制期间，用户可能在同一窗口里改了选区；不能沿用旧的空选区证据。
            var current: CFTypeRef?
            var selected: CFTypeRef?
            if AXUIElementCopyAttributeValue(app, kAXFocusedUIElementAttribute as CFString, &current) == .success,
               let current, CFEqual(focus, current), CFGetTypeID(current) == AXUIElementGetTypeID(),
               AXUIElementCopyAttributeValue(unsafeBitCast(current, to: AXUIElement.self), kAXSelectedTextAttribute as CFString, &selected) == .success,
               let value = selected as? String, value.isEmpty {
                return .noSelection
            }
        }
        throw ReaderFailure.message("应用未返回新的复制文本，无法确认是否无选区；本次未重读旧内容。")
    }
}
