import AppKit
import ApplicationServices

enum PrivacyPermission: String, CaseIterable, Sendable {
    case accessibility = "Privacy_Accessibility"
    case inputMonitoring = "Privacy_ListenEvent"
    case screenRecording = "Privacy_ScreenCapture"

    var title: String {
        switch self {
        case .accessibility: return "辅助功能"
        case .inputMonitoring: return "输入监控"
        case .screenRecording: return "屏幕录制"
        }
    }

    // 只查询当前进程的有效权限，不弹出授权提示。
    var isGranted: Bool {
        switch self {
        case .accessibility: return HotkeyService.hasAccessibility
        case .inputMonitoring: return HotkeyService.hasInputMonitoring
        case .screenRecording: return CGPreflightScreenCaptureAccess()
        }
    }

    // 仅按钮调用。部分系统请求会等待用户；在非主 actor 的异步入口执行。
    func requestAccess() async {
        switch self {
        case .accessibility:
            let prompt = kAXTrustedCheckOptionPrompt.takeUnretainedValue() as String
            _ = AXIsProcessTrustedWithOptions([prompt: true] as CFDictionary)
        case .inputMonitoring: _ = CGRequestListenEventAccess()
        case .screenRecording: _ = CGRequestScreenCaptureAccess()
        }
    }

    var settingsURL: URL {
        URL(string: "x-apple.systempreferences:com.apple.preference.security?\(rawValue)")!
    }
}
