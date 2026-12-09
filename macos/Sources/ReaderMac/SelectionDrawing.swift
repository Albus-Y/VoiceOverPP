import AppKit

enum SelectionMode {
    case read, fixed, subtitle

    var title: String {
        switch self {
        case .read: return "拖动框选，松开朗读"
        case .fixed: return "拖动设定固定区域"
        case .subtitle: return "拖动设定字幕区域"
        }
    }

    var instructions: String {
        switch self {
        case .read: return "Esc 或右键取消"
        case .fixed: return "松开后按 CapsLock+A 朗读 · Esc 或右键取消\n⌘A 或 Ctrl+A 选择全屏"
        case .subtitle: return "松开后按 CapsLock+Q 开始 · Esc 或右键取消"
        }
    }
}

enum SelectionResult: Equatable {
    case cancelled, fullScreen, region(CGRect)
}

enum SelectionDrawing {
    // 拼接图已统一像素密度。按共享边界舍入，相邻屏幕不会重复或遗漏一列像素。
    static func pixelRect(for screen: CGRect, in desktop: CGRect, pixels: CGSize) -> CGRect {
        func x(_ value: CGFloat) -> CGFloat { ((value - desktop.minX) * pixels.width / desktop.width).rounded() }
        func y(_ value: CGFloat) -> CGFloat { ((value - desktop.minY) * pixels.height / desktop.height).rounded() }
        return CGRect(x: x(screen.minX), y: y(screen.minY), width: x(screen.maxX) - x(screen.minX), height: y(screen.maxY) - y(screen.minY))
    }

    // 矩形差集最多四条。留出描边及抗锯齿的余量，重叠的内部无需刷新。
    static func damage(from old: CGRect?, to new: CGRect?) -> [CGRect] {
        guard old != new else { return [] }
        func subtract(_ source: CGRect?, _ other: CGRect?) -> [CGRect] {
            guard let source, !source.isEmpty else { return [] }
            guard let other, source.intersects(other) else { return [source] }
            let i = source.intersection(other)
            return [
                CGRect(x: source.minX, y: source.minY, width: source.width, height: i.minY - source.minY),
                CGRect(x: source.minX, y: i.maxY, width: source.width, height: source.maxY - i.maxY),
                CGRect(x: source.minX, y: i.minY, width: i.minX - source.minX, height: i.height),
                CGRect(x: i.maxX, y: i.minY, width: source.maxX - i.maxX, height: i.height)
            ].filter { !$0.isEmpty }
        }
        return (subtract(old, new) + subtract(new, old)).map { $0.insetBy(dx: -3, dy: -3).integral }
    }

    static func draw(in context: CGContext, bounds: CGRect, selection: CGRect?, dirty: CGRect) {
        context.saveGState()
        defer { context.restoreGState() }
        context.clip(to: dirty)
        context.clear(dirty)
        context.addRect(bounds)
        if let selection, selection.intersects(bounds) {
            context.addRect(selection.intersection(bounds))
        }
        context.setFillColor(gray: 0, alpha: 0.52)
        context.fillPath(using: .evenOdd)
        if let selection, selection.width >= 2, selection.height >= 2 {
            context.setStrokeColor(red: 0.31, green: 0.75, blue: 1, alpha: 1)
            context.stroke(selection.insetBy(dx: 1, dy: 1), width: 2)
        }
    }

    static func hintFrame(in work: CGRect, size: CGSize, bottom: Bool) -> CGRect {
        let inset = min(16, min(work.width, work.height) / 8)
        let width = min(size.width, work.width - 2 * inset), height = min(size.height, work.height - 2 * inset)
        return CGRect(x: work.minX + inset, y: bottom ? work.minY + inset : work.maxY - inset - height,
                      width: width, height: height)
    }
}

final class SelectionHint: NSView {
    let size: CGSize
    private let title: NSAttributedString
    private let detail: NSAttributedString
    init(mode: SelectionMode) {
        title = NSAttributedString(string: mode.title, attributes: [.font: NSFont.systemFont(ofSize: 16, weight: .semibold), .foregroundColor: NSColor.white])
        detail = NSAttributedString(string: mode.instructions, attributes: [.font: NSFont.systemFont(ofSize: 13), .foregroundColor: NSColor(white: 0.85, alpha: 1)])
        size = CGSize(width: ceil(max(title.size().width, detail.size().width)) + 30, height: ceil(title.size().height + detail.size().height) + 25)
        super.init(frame: CGRect(origin: .zero, size: size))
        wantsLayer = true
        layer?.cornerRadius = 10
        layer?.backgroundColor = NSColor(srgbRed: 0.12, green: 0.15, blue: 0.19, alpha: 0.97).cgColor
        layer?.borderColor = NSColor(white: 0.6, alpha: 0.55).cgColor
        layer?.borderWidth = 1
        isHidden = true
        setAccessibilityElement(false)
    }
    required init?(coder: NSCoder) { fatalError() }
    override func hitTest(_ point: NSPoint) -> NSView? { nil }
    override func draw(_ dirtyRect: NSRect) {
        title.draw(at: CGPoint(x: 15, y: bounds.height - title.size().height - 10))
        detail.draw(at: CGPoint(x: 15, y: 10))
    }

    func move(to target: CGRect, animate: Bool, travel: CGFloat) {
        guard let layer else { return }
        let from = layer.animation(forKey: "slide") == nil ? layer.position : (layer.presentation()?.position ?? layer.position)
        layer.removeAnimation(forKey: "slide")
        frame = target
        if animate && !NSWorkspace.shared.accessibilityDisplayShouldReduceMotion {
            let animation = CABasicAnimation(keyPath: "position")
            animation.fromValue = from
            animation.toValue = layer.position
            animation.duration = min(0.27, max(0.09, 0.27 * abs(layer.position.y - from.y) / max(1, travel)))
            animation.timingFunction = CAMediaTimingFunction(name: .easeInEaseOut)
            layer.add(animation, forKey: "slide")
        }
        isHidden = false
    }
}
