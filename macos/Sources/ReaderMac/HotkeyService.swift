import AppKit
import ApplicationServices
import IOKit.hid
import IOKit.hidsystem
import ReaderCore

protocol HotkeyListening: AnyObject {
    var onCommand: ((ReaderCommand) -> Void)? { get set }
    var onFailure: ((String) -> Void)? { get set }
    var copyChordHeld: Bool { get }
    func start() throws
    func stop()
    func reset()
}

enum ShortcutStatus: Equatable {
    case needsPermissions, enabled, voiceOver, failed(String)

    var title: String {
        switch self {
        case .needsPermissions: return "请先设置权限"
        case .enabled: return "已开启"
        case .voiceOver: return "系统旁白使用中"
        case .failed: return "监听未开启"
        }
    }
    var failure: String? {
        if case let .failed(message) = self { return message }
        return nil
    }
}

final class HotkeyService: HotkeyListening {
    var onCommand: ((ReaderCommand) -> Void)?
    var onFailure: ((String) -> Void)?
    private(set) var enabled = false
    private var state = HotkeyState()
    private var manager: IOHIDManager?
    private var tap: CFMachPort?
    private var source: CFRunLoopSource?
    private var connection: io_connect_t = 0
    private var desiredCaps = false
    private var restoring = false
    private var generation: UInt64 = 0
    static let injectedMarker: Int64 = 0x43524D4143

    static var hasAccessibility: Bool { AXIsProcessTrusted() }
    static var hasInputMonitoring: Bool { CGPreflightListenEventAccess() }
    static var voiceOverRunning: Bool {
        NSWorkspace.shared.isVoiceOverEnabled || NSWorkspace.shared.runningApplications.contains { $0.bundleIdentifier == "com.apple.VoiceOver" }
    }
    var copyChordHeld: Bool { state.copyChordHeld }

    func start() throws {
        stop()
        guard Self.hasAccessibility, Self.hasInputMonitoring else {
            throw ReaderFailure.message("启用快捷键需要辅助功能和输入监控权限。请在系统设置授权后重试。")
        }
        guard !Self.voiceOverRunning else {
            throw ReaderFailure.message("系统旁白正在使用 CapsLock；朗读操作仍可从菜单访问。")
        }
        let service = IOServiceGetMatchingService(kIOMainPortDefault, IOServiceMatching("IOHIDSystem"))
        guard service != 0 else { throw ReaderFailure.message("无法访问键盘状态服务。") }
        defer { IOObjectRelease(service) }
        guard IOServiceOpen(service, mach_task_self_, UInt32(kIOHIDParamConnectType), &connection) == KERN_SUCCESS else {
            throw ReaderFailure.message("无法管理 CapsLock 状态，快捷键未启用。")
        }
        guard IOHIDGetModifierLockState(connection, Int32(kIOHIDCapsLockState), &desiredCaps) == KERN_SUCCESS else {
            stop(); throw ReaderFailure.message("无法读取 CapsLock 状态，快捷键未启用。")
        }
        let mask = (1 << CGEventType.keyDown.rawValue) | (1 << CGEventType.keyUp.rawValue) | (1 << CGEventType.flagsChanged.rawValue)
        let context = Unmanaged.passUnretained(self).toOpaque()
        tap = CGEvent.tapCreate(tap: .cgSessionEventTap, place: .headInsertEventTap, options: .defaultTap,
                               eventsOfInterest: CGEventMask(mask), callback: { _, type, event, context in
            guard let context else { return Unmanaged.passUnretained(event) }
            return Unmanaged<HotkeyService>.fromOpaque(context).takeUnretainedValue().handle(type, event)
        }, userInfo: context)
        guard let tap else { stop(); throw ReaderFailure.message("系统拒绝全局快捷键监听，请检查辅助功能权限。") }
        guard let source = CFMachPortCreateRunLoopSource(kCFAllocatorDefault, tap, 0) else {
            stop(); throw ReaderFailure.message("无法启动快捷键监听；切回应用会重试。")
        }
        self.source = source
        CFRunLoopAddSource(CFRunLoopGetMain(), source, .commonModes)
        let manager = IOHIDManagerCreate(kCFAllocatorDefault, IOOptionBits(kIOHIDOptionsTypeNone))
        IOHIDManagerSetDeviceMatching(manager, [kIOHIDDeviceUsagePageKey: kHIDPage_GenericDesktop,
                                               kIOHIDDeviceUsageKey: kHIDUsage_GD_Keyboard] as CFDictionary)
        // 只接收 CapsLock 的物理状态，不收集普通输入。
        IOHIDManagerSetInputValueMatching(manager, [kIOHIDElementUsagePageKey: kHIDPage_KeyboardOrKeypad,
                                                   kIOHIDElementUsageKey: kHIDUsage_KeyboardCapsLock] as CFDictionary)
        IOHIDManagerRegisterInputValueCallback(manager, { context, _, _, value in
            guard let context else { return }
            let owner = Unmanaged<HotkeyService>.fromOpaque(context).takeUnretainedValue()
            let element = IOHIDValueGetElement(value)
            guard IOHIDElementGetUsagePage(element) == kHIDPage_KeyboardOrKeypad,
                  IOHIDElementGetUsage(element) == kHIDUsage_KeyboardCapsLock else { return }
            if owner.state.caps(IOHIDValueGetIntegerValue(value) != 0, at: ProcessInfo.processInfo.systemUptime) {
                owner.desiredCaps.toggle()
            }
            owner.restoreCaps()
        }, context)
        IOHIDManagerScheduleWithRunLoop(manager, CFRunLoopGetMain(), CFRunLoopMode.commonModes.rawValue)
        guard IOHIDManagerOpen(manager, IOOptionBits(kIOHIDOptionsTypeNone)) == kIOReturnSuccess else {
            IOHIDManagerUnscheduleFromRunLoop(manager, CFRunLoopGetMain(), CFRunLoopMode.commonModes.rawValue)
            stop(); throw ReaderFailure.message("无法读取物理 CapsLock 状态，请检查输入监控权限。")
        }
        self.manager = manager
        CGEvent.tapEnable(tap: tap, enable: true)
        guard CGEvent.tapIsEnabled(tap: tap) else {
            stop(); throw ReaderFailure.message("系统未启用快捷键监听；切回应用会重试。")
        }
        enabled = true
    }

    func reset() { generation &+= 1; state.reset() }

    func stop() {
        generation &+= 1
        enabled = false
        if let manager {
            IOHIDManagerRegisterInputValueCallback(manager, nil, nil)
            IOHIDManagerUnscheduleFromRunLoop(manager, CFRunLoopGetMain(), CFRunLoopMode.commonModes.rawValue)
            IOHIDManagerClose(manager, IOOptionBits(kIOHIDOptionsTypeNone))
        }
        manager = nil
        if let source { CFRunLoopRemoveSource(CFRunLoopGetMain(), source, .commonModes) }
        source = nil
        if let tap { CGEvent.tapEnable(tap: tap, enable: false); CFMachPortInvalidate(tap) }
        tap = nil
        if connection != 0 { IOServiceClose(connection); connection = 0 }
        state.reset()
    }

    private func restoreCaps() {
        guard connection != 0, !restoring else { return }
        var current = desiredCaps
        guard IOHIDGetModifierLockState(connection, Int32(kIOHIDCapsLockState), &current) == KERN_SUCCESS,
              current != desiredCaps else { return }
        restoring = true
        let result = IOHIDSetModifierLockState(connection, Int32(kIOHIDCapsLockState), desiredCaps)
        restoring = false
        if result != KERN_SUCCESS {
            stop()
            onFailure?("系统未能保持 CapsLock 状态，停止监听。需要朗读时仍可使用菜单。")
        }
    }

    private func handle(_ type: CGEventType, _ event: CGEvent) -> Unmanaged<CGEvent>? {
        if type == .tapDisabledByTimeout || type == .tapDisabledByUserInput {
            state.reset()
            if enabled, let tap, Self.hasAccessibility, Self.hasInputMonitoring, !Self.voiceOverRunning {
                CGEvent.tapEnable(tap: tap, enable: true)
                if CGEvent.tapIsEnabled(tap: tap) { return Unmanaged.passUnretained(event) }
            }
            stop(); onFailure?("系统已停止快捷键监听；请确认权限，切回应用后会重试。")
            return Unmanaged.passUnretained(event)
        }
        guard event.getIntegerValueField(.eventSourceUserData) != Self.injectedMarker else { return Unmanaged.passUnretained(event) }
        let code = UInt16(event.getIntegerValueField(.keyboardEventKeycode))
        if type == .flagsChanged {
            if code == 57 { restoreCaps(); return nil }
            return Unmanaged.passUnretained(event)
        }
        let flags = event.flags
        let result = state.key(code, down: type == .keyDown,
                               repeated: event.getIntegerValueField(.keyboardEventAutorepeat) != 0,
                               shift: flags.contains(.maskShift),
                               function: flags.contains(.maskSecondaryFn),
                               otherModifiers: !flags.intersection([.maskCommand, .maskControl, .maskAlternate]).isEmpty)
        if let command = result.command {
            let token = generation
            DispatchQueue.main.async { [weak self] in
                guard let self, self.enabled, self.generation == token else { return }
                self.onCommand?(command)
            }
        }
        return result.consume ? nil : Unmanaged.passUnretained(event)
    }
}
