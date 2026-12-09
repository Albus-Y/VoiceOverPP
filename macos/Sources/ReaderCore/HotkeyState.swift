import Foundation

public struct HotkeyResult {
    public var consume: Bool
    public var command: ReaderCommand?
}

/// 物理 CapsLock 按住状态来自 HID，不能用系统大小写锁定标志代替。
public struct HotkeyState {
    public private(set) var capsDown = false
    public var copyChordHeld: Bool { capsDown || pressed.contains(8) }
    private var chordUsed = false
    private var pressed: Set<UInt16> = []
    private var lastTap: TimeInterval?
    public init() {}

    /// 返回 true 表示一次完整、未组合的双击，应切换大小写。
    public mutating func caps(_ down: Bool, at time: TimeInterval) -> Bool {
        guard down != capsDown else { return false }
        capsDown = down
        if down { chordUsed = false; return false }
        guard !chordUsed else { lastTap = nil; return false }
        if let previous = lastTap, time >= previous, time - previous <= 0.4 {
            lastTap = nil
            return true
        }
        lastTap = time
        return false
    }

    public mutating func key(_ code: UInt16, down: Bool, repeated: Bool = false,
                             shift: Bool = false, function: Bool = false, otherModifiers: Bool = false) -> HotkeyResult {
        if !down { return HotkeyResult(consume: pressed.remove(code) != nil) }
        if pressed.contains(code) { return HotkeyResult(consume: true) }
        guard capsDown else { return HotkeyResult(consume: false) }
        chordUsed = true
        // 普通方向键事件也可能带系统的 Fn 标志；只对左右方向键容许它。
        guard !otherModifiers, !repeated, !function || code == 123 || code == 124 else { return HotkeyResult(consume: false) }
        let command: ReaderCommand?
        switch code {
        case 8: command = shift ? nil : .copy
        case 1: command = shift ? nil : .select
        case 0: command = shift ? .setRegion : .readRegion
        case 12: command = shift ? .autoSelect : .autoPause
        case 49: command = shift ? nil : .pause
        case 7: command = shift ? nil : .stop
        case 123: command = shift ? nil : .previous
        case 124: command = shift ? nil : .next
        default: command = nil
        }
        guard let command else { return HotkeyResult(consume: false) }
        pressed.insert(code)
        return HotkeyResult(consume: true, command: command)
    }

    public mutating func reset() { self = HotkeyState() }
}
