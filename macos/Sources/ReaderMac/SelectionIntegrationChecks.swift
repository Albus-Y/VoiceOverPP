import AppKit

/// 在独立位图和未显示的面板上走实际绘制路径。测试不会设置系统指针。
@MainActor
enum SelectionIntegrationChecks {
    private final class CancellationProbe: SelectionView {
        var cancellations = 0
        override func cancelOperation(_ sender: Any?) { cancellations += 1 }
    }

    static func run(_ check: (Bool, String) -> Void) {
        let screen = CGRect(x: -1536, y: 110, width: 1536, height: 864)
        let work = screen.insetBy(dx: 0, dy: 24)
        let probe = CancellationProbe(frame: screen, screen: screen, work: work, mode: .read)
        func rightClick(_ type: NSEvent.EventType) -> NSEvent {
            NSEvent.mouseEvent(with: type, location: .zero, modifierFlags: [], timestamp: 0, windowNumber: 0,
                               context: nil, eventNumber: 0, clickCount: 1, pressure: 1)!
        }
        probe.rightMouseDown(with: rightClick(.rightMouseDown))
        check(probe.cancellations == 0, "右键按住期间继续框选")
        probe.rightMouseUp(with: rightClick(.rightMouseUp))
        check(probe.cancellations == 1, "右键松开时取消一次")
        for mode: SelectionMode in [.read, .fixed, .subtitle] {
            let panel = SelectionWindow(frame: screen)
            let view = SelectionView(frame: CGRect(origin: .zero, size: screen.size), screen: screen, work: work, mode: mode)
            panel.contentView = view
            view.updateTrackingAreas()
            let areas = view.trackingAreas.map(\.options)
            check(!panel.isVisible && panel.animationBehavior == .none && panel.styleMask.contains(.nonactivatingPanel) && panel.canBecomeKey && !panel.canBecomeMain &&
                  areas.contains { $0.isSuperset(of: [.cursorUpdate, .inVisibleRect, .activeInKeyWindow]) } &&
                  areas.contains { $0.isSuperset(of: [.mouseMoved, .activeAlways, .enabledDuringMouseDrag]) }, "框选面板和全视图十字跟踪，" + mode.title)
            let session = RegionSelection()
            view.session = session
            for flags: NSEvent.ModifierFlags in [.command, .control, [.command, .shift]] {
                let event = NSEvent.keyEvent(with: .keyDown, location: .zero, modifierFlags: flags, timestamp: 0, windowNumber: 0,
                                             context: nil, characters: "a", charactersIgnoringModifiers: "a", isARepeat: false, keyCode: 0)!
                check(view.chooseFullScreen(event) == (mode == .fixed && !flags.contains(.shift)), "全屏组合键只路由到固定区")
            }
            let hint = view.subviews.compactMap { $0 as? SelectionHint }.first!
            view.updateHint(at: CGPoint(x: screen.midX, y: screen.midY))
            let top = hint.frame
            let near = CGPoint(x: screen.minX + top.midX, y: screen.minY + top.midY)
            view.updateHint(at: near)
            let lower = hint.frame
            if !NSWorkspace.shared.accessibilityDisplayShouldReduceMotion {
                let slide = hint.layer?.animation(forKey: "slide") as? CABasicAnimation
                let from = (slide?.fromValue as? NSValue)?.pointValue, to = (slide?.toValue as? NSValue)?.pointValue
                check(slide != nil && from != nil && to != nil && from != to && (slide?.duration ?? 0) > 0, "提示卡有实际位移和持续时间")
            }
            view.updateHint(at: near)
            check(lower.maxY < top.minY && lower == hint.frame && hint.hitTest(.zero) == nil, "停在提示卡原处不反弹且可穿透点击")
            view.updateHint(at: CGPoint(x: screen.minX + lower.midX, y: screen.minY + lower.midY))
            check(hint.frame == top, "靠近另一端提示卡可平滑返回")
            view.updateHint(at: CGPoint(x: screen.maxX + 1, y: screen.midY))
            check(hint.isHidden && mode.instructions.contains("选择全屏") == (mode == .fixed), "跨屏移走提示，仅固定区显示全屏入口")
            panel.close()
        }

        let virtual = CGRect(x: -1512, y: -64, width: 3432, height: 1144)
        let pixels = CGSize(width: 5293, height: 1764)
        let left = SelectionDrawing.pixelRect(for: CGRect(x: -1512, y: -64, width: 1512, height: 982), in: virtual, pixels: pixels)
        let right = SelectionDrawing.pixelRect(for: CGRect(x: 0, y: 0, width: 1920, height: 1080), in: virtual, pixels: pixels)
        check(left.minX == 0 && left.minY == 0 && left.maxX == right.minX && right.maxX == pixels.width &&
              right.minY > 0 && right.maxY == pixels.height, "负坐标和不等高屏幕的冻结像素首尾相接")
        let bounds = CGRect(x: 0, y: 0, width: 400, height: 235)
        let states: [CGRect?] = [nil, CGRect(x: 14, y: 12, width: 320, height: 190),
            CGRect(x: 14, y: 12, width: 321, height: 190), CGRect(x: -28, y: 9, width: 199, height: 210),
            CGRect(x: 250, y: 110, width: 131, height: 122), CGRect(x: 480, y: 50, width: 44, height: 87), nil]
        for scale in [1, 2] {
            let width = Int(bounds.width) * scale, height = Int(bounds.height) * scale
            let incremental = bitmap(width, height), reference = bitmap(width, height)
            incremental.scaleBy(x: CGFloat(scale), y: CGFloat(scale)); reference.scaleBy(x: CGFloat(scale), y: CGFloat(scale))
            SelectionDrawing.draw(in: incremental, bounds: bounds, selection: nil, dirty: bounds)
            var old: CGRect?, same = true
            for rect in states {
                for dirty in SelectionDrawing.damage(from: old, to: rect) {
                    SelectionDrawing.draw(in: incremental, bounds: bounds, selection: rect, dirty: dirty)
                }
                SelectionDrawing.draw(in: reference, bounds: bounds, selection: rect, dirty: bounds)
                same = same && memcmp(incremental.data!, reference.data!, height * incremental.bytesPerRow) == 0
                old = rect
            }
            check(same, "反向、跨屏、移出及清除选区局部绘制与整画逐像素一致，\(scale)×")
        }
        let rect = CGRect(x: 20, y: 80, width: 2600, height: 1300)
        let strips = SelectionDrawing.damage(from: rect, to: CGRect(x: 20, y: 80, width: 2601, height: 1300))
        check(strips.count == 1 && strips[0].width <= 7, "大选区边缘移动一像素只更新一条窄带")
        benchmark()
    }
    private static func bitmap(_ width: Int, _ height: Int) -> CGContext {
        CGContext(data: nil, width: width, height: height, bitsPerComponent: 8, bytesPerRow: width * 4,
                  space: CGColorSpaceCreateDeviceRGB(), bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue)!
    }
    private static func benchmark() {
        let bounds = CGRect(x: 0, y: 0, width: 3840, height: 1080)
        for incremental in [false, true] {
            let context = bitmap(3840, 1080)
            var rect = CGRect(x: 50, y: 25, width: 2750, height: 920)
            var samples: [Double] = []
            SelectionDrawing.draw(in: context, bounds: bounds, selection: rect, dirty: bounds)
            for _ in 0..<30 {
                let next = CGRect(x: rect.minX, y: rect.minY, width: rect.width + 1, height: rect.height + 1)
                let start = ProcessInfo.processInfo.systemUptime
                for dirty in incremental ? SelectionDrawing.damage(from: rect, to: next) : [bounds] {
                    SelectionDrawing.draw(in: context, bounds: bounds, selection: next, dirty: dirty)
                }
                context.flush()
                samples.append((ProcessInfo.processInfo.systemUptime - start) * 1000); rect = next
            }
            samples.sort()
            print(String(format: "框选位图 3840×1080 %@ 30 帧 median=%.3f ms p95=%.3f ms", incremental ? "局部" : "整画", (samples[14] + samples[15]) / 2, samples[28]))
        }
    }
}
