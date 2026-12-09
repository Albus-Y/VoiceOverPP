import AppKit

final class SelectionWindow: NSPanel {
    var onResignKey: (() -> Void)?
    init(frame: CGRect) {
        super.init(contentRect: frame, styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
        level = .screenSaver
        collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .stationary, .ignoresCycle]
        hidesOnDeactivate = false
        isReleasedWhenClosed = false
        acceptsMouseMovedEvents = true
        isOpaque = true
        hasShadow = false
        animationBehavior = .none
        isExcludedFromWindowsMenu = true
        setFrame(frame, display: false)
    }
    required init?(coder: NSCoder) { fatalError() }
    override func resignKey() { super.resignKey(); onResignKey?() }
    override var canBecomeKey: Bool { true }
    override var canBecomeMain: Bool { false }
    override func constrainFrameRect(_ frameRect: NSRect, to screen: NSScreen?) -> NSRect { frameRect }
    override func performKeyEquivalent(with event: NSEvent) -> Bool {
        if let view = firstResponder as? SelectionView, view.chooseFullScreen(event) { return true }
        return super.performKeyEquivalent(with: event)
    }
}

class SelectionView: NSView {
    weak var session: RegionSelection?
    let screenFrame: CGRect
    let workArea: CGRect
    let mode: SelectionMode
    private let hint: SelectionHint
    private var hintAtBottom = false
    private var selected: CGRect?
    private var cursorArea: NSTrackingArea?
    private var motionArea: NSTrackingArea?

    init(frame: CGRect, screen: CGRect, work: CGRect, mode: SelectionMode) {
        self.mode = mode
        screenFrame = screen
        workArea = work.offsetBy(dx: -screen.minX, dy: -screen.minY)
        hint = SelectionHint(mode: mode)
        super.init(frame: frame)
        wantsLayer = true
        layerContentsRedrawPolicy = .onSetNeedsDisplay
        addSubview(hint)
        setAccessibilityElement(true)
        setAccessibilityRole(.group)
        setAccessibilityLabel(mode.title + "。" + mode.instructions + "。方向键移动，Shift 加方向键调整大小，回车确认。")
    }
    required init?(coder: NSCoder) { fatalError() }
    override var acceptsFirstResponder: Bool { true }
    override var needsPanelToBecomeKey: Bool { true }
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }

    override func updateTrackingAreas() {
        super.updateTrackingAreas()
        if let cursorArea { removeTrackingArea(cursorArea) }
        if let motionArea { removeTrackingArea(motionArea) }
        let cursor = NSTrackingArea(rect: .zero, options: [.cursorUpdate, .activeInKeyWindow, .inVisibleRect], owner: self, userInfo: nil)
        // 非键窗口也要处理跨屏移动。AppKit 的 activeAlways 不派发 cursorUpdate。
        let motion = NSTrackingArea(rect: .zero, options: [.mouseEnteredAndExited, .mouseMoved, .activeAlways, .inVisibleRect, .enabledDuringMouseDrag], owner: self, userInfo: nil)
        addTrackingArea(cursor); addTrackingArea(motion)
        cursorArea = cursor; motionArea = motion
    }
    override func cursorUpdate(with event: NSEvent) {
        if session != nil { NSCursor.crosshair.set() }
    }
    private func pointer(_ event: NSEvent) -> CGPoint {
        window!.convertPoint(toScreen: event.locationInWindow)
    }
    override func mouseEntered(with event: NSEvent) { mouseMoved(with: event) }
    override func mouseMoved(with event: NSEvent) {
        guard let session else { return }
        NSCursor.crosshair.set()
        session.hover(pointer(event))
    }
    override func mouseDown(with event: NSEvent) { session?.startDrag(at: pointer(event)) }
    override func mouseDragged(with event: NSEvent) {
        guard let session else { return }
        NSCursor.crosshair.set()
        session.drag(to: pointer(event))
    }
    override func mouseUp(with event: NSEvent) {
        guard let session else { return }
        session.drag(to: pointer(event)); session.confirm()
    }
    // 按下时保留遮罩，直到它自己收到松开事件，避免将半次点击交给原应用。
    override func rightMouseDown(with event: NSEvent) {}
    override func rightMouseDragged(with event: NSEvent) { mouseMoved(with: event) }
    override func rightMouseUp(with event: NSEvent) { cancelOperation(nil) }
    override func cancelOperation(_ sender: Any?) { session?.cancel() }
    func chooseFullScreen(_ event: NSEvent) -> Bool {
        let modifiers = event.modifierFlags.intersection([.command, .control, .option, .shift])
        guard mode == .fixed, event.charactersIgnoringModifiers?.lowercased() == "a",
              modifiers == .command || modifiers == .control, let session else { return false }
        session.complete(.fullScreen)
        return true
    }
    override func keyDown(with event: NSEvent) {
        if chooseFullScreen(event) { return }
        switch event.keyCode {
        case 53: session?.cancel()
        case 36, 76: session?.confirm()
        case 123...126 where event.modifierFlags.intersection([.command, .control, .option]).isEmpty:
            session?.adjust(key: event.keyCode, resize: event.modifierFlags.contains(.shift), on: screenFrame)
        default: super.keyDown(with: event)
        }
    }

    func updateSelection(_ global: CGRect?, damage: [CGRect]) {
        selected = global?.offsetBy(dx: -screenFrame.minX, dy: -screenFrame.minY)
        for region in damage where region.intersects(screenFrame) {
            setNeedsDisplay(region.intersection(screenFrame).offsetBy(dx: -screenFrame.minX, dy: -screenFrame.minY))
        }
    }
    override func draw(_ dirtyRect: NSRect) {
        guard let context = NSGraphicsContext.current?.cgContext else { return }
        var rects: UnsafePointer<NSRect>?, count = 0
        getRectsBeingDrawn(&rects, count: &count)
        if let rects, count > 1 {
            context.saveGState()
            context.clip(to: Array(UnsafeBufferPointer(start: rects, count: count)))
            SelectionDrawing.draw(in: context, bounds: bounds, selection: selected, dirty: dirtyRect)
            context.restoreGState()
        } else { SelectionDrawing.draw(in: context, bounds: bounds, selection: selected, dirty: dirtyRect) }
    }

    func updateHint(at global: CGPoint) {
        guard screenFrame.contains(global) else { hint.isHidden = true; return }
        let point = CGPoint(x: global.x - screenFrame.minX, y: global.y - screenFrame.minY)
        let wasHidden = hint.isHidden
        if wasHidden { hintAtBottom = false }
        let destination = SelectionDrawing.hintFrame(in: workArea, size: hint.size, bottom: hintAtBottom)
        let opposite = SelectionDrawing.hintFrame(in: workArea, size: hint.size, bottom: !hintAtBottom)
        let avoid = destination.insetBy(dx: -16, dy: -16).contains(point) && !opposite.insetBy(dx: -16, dy: -16).contains(point)
        guard wasHidden || avoid else { return }
        if avoid { hintAtBottom.toggle() }
        hint.move(to: avoid ? opposite : destination, animate: !wasHidden, travel: abs(opposite.minY - destination.minY))
    }
}

@MainActor
final class RegionSelection {
    private var panels: [SelectionWindow] = []
    private var views: [SelectionView] = []
    private var continuation: CheckedContinuation<SelectionResult, Never>?
    private var observer: NSObjectProtocol?
    private var desktop = CGRect.zero
    private var primaryHeight: CGFloat = 0
    private var anchor: CGPoint?
    private var selected: CGRect?
    private var cursorPushed = false
    private var pointerDisplay: Int?

    func select(image: CGImage, bounds: CGRect, mode: SelectionMode) async -> SelectionResult {
        guard continuation == nil, !bounds.isEmpty else { return .cancelled }
        primaryHeight = CGDisplayBounds(CGMainDisplayID()).height
        desktop = flipped(bounds)
        return await withCheckedContinuation { reply in
            continuation = reply
            let pointer = NSEvent.mouseLocation
            for screen in NSScreen.screens {
                let frame = screen.frame
                let crop = SelectionDrawing.pixelRect(for: flipped(frame), in: bounds, pixels: CGSize(width: image.width, height: image.height))
                guard let portion = image.cropping(to: crop) else { cancel(); return }
                let panel = SelectionWindow(frame: frame)
                panel.title = mode.title
                let local = CGRect(origin: .zero, size: frame.size)
                let backdrop = NSImageView(frame: local)
                backdrop.image = NSImage(cgImage: portion, size: frame.size)
                backdrop.imageScaling = .scaleAxesIndependently
                backdrop.wantsLayer = true
                let view = SelectionView(frame: local, screen: frame, work: screen.visibleFrame, mode: mode)
                view.session = self
                let content = NSView(frame: local)
                content.wantsLayer = true
                content.addSubview(backdrop)
                content.addSubview(view)
                panel.contentView = content
                panel.makeFirstResponder(view)
                panel.onResignKey = { [weak self, weak view] in
                    // 跨屏时另一块面板可在同一轮事件里接过键盘焦点。
                    Task { @MainActor in
                        guard let self, view?.session === self, !self.panels.contains(where: \.isKeyWindow) else { return }
                        self.cancel()
                    }
                }
                panels.append(panel); views.append(view)
            }
            guard !panels.isEmpty else { cancel(); return }
            let originalPID = NSWorkspace.shared.frontmostApplication?.processIdentifier
            observer = NSWorkspace.shared.notificationCenter.addObserver(forName: NSWorkspace.didActivateApplicationNotification, object: nil, queue: .main) { [weak self, weak firstView = views.first] note in
                MainActor.assumeIsolated {
                    guard let application = note.userInfo?[NSWorkspace.applicationUserInfoKey] as? NSRunningApplication,
                          self?.views.first === firstView, firstView != nil, application.processIdentifier != originalPID else { return }
                    self?.cancel()
                }
            }
            for panel in panels { panel.orderFrontRegardless() }
            let initialDisplay = panels.firstIndex { $0.frame.contains(pointer) } ?? 0
            pointerDisplay = initialDisplay
            panels[initialDisplay].makeKeyAndOrderFront(nil)
            NSCursor.crosshair.push()
            cursorPushed = true
            hover(pointer)
        }
    }
    private func flipped(_ rect: CGRect) -> CGRect {
        CGRect(x: rect.minX, y: primaryHeight - rect.maxY, width: rect.width, height: rect.height)
    }
    func hover(_ point: CGPoint) {
        for (index, view) in views.enumerated() {
            view.updateHint(at: point)
            if anchor == nil, view.screenFrame.contains(point), pointerDisplay != index {
                pointerDisplay = index
                panels[index].makeKey()
                panels[index].makeFirstResponder(view)
            }
        }
    }
    func startDrag(at point: CGPoint) { anchor = point; update(nil); hover(point) }
    func drag(to point: CGPoint) {
        guard let anchor else { return }
        update(CGRect(x: min(point.x, anchor.x), y: min(point.y, anchor.y), width: abs(point.x - anchor.x), height: abs(point.y - anchor.y)).intersection(desktop))
        hover(point)
    }
    private func update(_ rect: CGRect?) {
        let damage = SelectionDrawing.damage(from: selected, to: rect)
        selected = rect
        for view in views { view.updateSelection(rect, damage: damage) }
    }
    func adjust(key: UInt16, resize: Bool, on screen: CGRect) {
        var rect = selected ?? CGRect(x: screen.midX - 150, y: screen.midY - 50, width: 300, height: 100)
        let dx: CGFloat = key == 123 ? -10 : key == 124 ? 10 : 0
        let dy: CGFloat = key == 125 ? -10 : key == 126 ? 10 : 0
        if resize {
            rect.size.width = min(desktop.width, max(8, rect.width + dx))
            rect.size.height = min(desktop.height, max(8, rect.height + dy))
        } else { rect = rect.offsetBy(dx: dx, dy: dy) }
        rect.origin.x = max(desktop.minX, min(rect.minX, desktop.maxX - rect.width))
        rect.origin.y = max(desktop.minY, min(rect.minY, desktop.maxY - rect.height))
        update(rect)
        for view in views { view.setAccessibilityValue("左 \(Int(rect.minX))，下 \(Int(rect.minY))，宽 \(Int(rect.width))，高 \(Int(rect.height))") }
    }
    func confirm() {
        guard let selected, selected.width >= 8, selected.height >= 8 else { cancel(); return }
        complete(.region(flipped(selected)))
    }
    func cancel() { complete(.cancelled) }
    func complete(_ result: SelectionResult) {
        guard let reply = continuation else { return }
        continuation = nil
        if let observer { NSWorkspace.shared.notificationCenter.removeObserver(observer) }
        observer = nil
        for view in views { view.session = nil }
        if cursorPushed { NSCursor.pop(); cursorPushed = false }
        for panel in panels { panel.orderOut(nil); panel.close() }
        views.removeAll(); panels.removeAll(); selected = nil; anchor = nil; pointerDisplay = nil
        reply.resume(returning: result)
    }
}
