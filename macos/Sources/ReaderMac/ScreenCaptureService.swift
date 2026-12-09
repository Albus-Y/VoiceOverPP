import CoreGraphics
import CoreImage
import CoreMedia
import Foundation
import ScreenCaptureKit

enum ScreenCaptureFailure: LocalizedError {
    case permissionDenied, noDisplay, invalidRegion, timedOut, stopped, imageUnavailable

    var errorDescription: String? {
        switch self {
        case .permissionDenied: return "尚未获得屏幕录制权限，请在系统设置中允许后重启应用。"
        case .noDisplay: return "没有可捕获的显示器。"
        case .invalidRegion: return "识别区域已不在当前显示器范围内，请重新框选。"
        case .timedOut: return "屏幕捕获超时，请检查屏幕录制权限并重试。"
        case .stopped: return "屏幕捕获已取消。"
        case .imageUnavailable: return "无法生成屏幕图像。"
        }
    }
}

// 回调及超时只允许其中一个恢复 continuation；迟到回调不会再次恢复。
private final class CaptureCompletion<Value>: @unchecked Sendable {
    private let lock = NSLock()
    private var continuation: CheckedContinuation<Value, Error>?

    init(_ continuation: CheckedContinuation<Value, Error>) {
        self.continuation = continuation
    }

    @discardableResult
    func finish(_ result: Result<Value, Error>) -> Bool {
        lock.lock()
        let pending = continuation
        continuation = nil
        lock.unlock()
        pending?.resume(with: result)
        return pending != nil
    }
}

// 帧转换在专用串行队列进行；仅保留最新完整图像，不积压 OCR 截图。
private final class DisplayCapture: NSObject, SCStreamOutput, SCStreamDelegate, @unchecked Sendable {
    let display: SCDisplay
    let captureBounds: CGRect
    let scale: CGFloat
    private(set) var stream: SCStream!
    private let queue = DispatchQueue(label: "reader.screen.frames", qos: .userInitiated)
    private let context = CIContext(options: [.cacheIntermediates: false])
    private let lock = NSLock()
    private var latest: CGImage?
    private var failure: Error?
    private var invalidated = false

    init(display: SCDisplay, bounds: CGRect, excluding applications: [SCRunningApplication]) throws {
        self.display = display
        self.captureBounds = bounds
        let filter = SCContentFilter(display: display, excludingApplications: applications, exceptingWindows: [])
        scale = max(1, CGFloat(filter.pointPixelScale))
        super.init()
        let configuration = SCStreamConfiguration()
        configuration.sourceRect = CGRect(x: bounds.minX - display.frame.minX, y: bounds.minY - display.frame.minY, width: bounds.width, height: bounds.height)
        configuration.width = max(1, Int((bounds.width * scale).rounded()))
        configuration.height = max(1, Int((bounds.height * scale).rounded()))
        configuration.showsCursor = false
        configuration.capturesAudio = false
        configuration.minimumFrameInterval = CMTime(value: 1, timescale: 5)
        configuration.queueDepth = 3
        configuration.pixelFormat = kCVPixelFormatType_32BGRA
        stream = SCStream(filter: filter, configuration: configuration, delegate: self)
        try stream.addStreamOutput(self, type: .screen, sampleHandlerQueue: queue)
    }

    func start() async throws {
        try await withCheckedThrowingContinuation { (continuation: CheckedContinuation<Void, Error>) in
            let completion = CaptureCompletion(continuation)
            DispatchQueue.global().asyncAfter(deadline: .now() + 8) {
                completion.finish(.failure(ScreenCaptureFailure.timedOut))
            }
            stream.startCapture { [self] error in
                if let error { completion.finish(.failure(error)) }
                else if !completion.finish(.success(())) {
                    // 启动超时后到达的成功必须立即关闭，避免遗留后台采集。
                    stream.stopCapture(completionHandler: nil)
                }
            }
        }
    }

    func stop() async {
        lock.withLock {
            invalidated = true
            latest = nil
        }
        await withCheckedContinuation { (continuation: CheckedContinuation<Void, Never>) in
            // stopCapture 的迟到回调同样只恢复一次。
            let gate = StopCompletion(continuation)
            DispatchQueue.global().asyncAfter(deadline: .now() + 3) { gate.finish() }
            stream.stopCapture { _ in gate.finish() }
        }
        try? stream.removeStreamOutput(self, type: .screen)
    }

    func image() throws -> CGImage? {
        lock.lock()
        defer { lock.unlock() }
        if invalidated { throw ScreenCaptureFailure.stopped }
        if let failure { throw failure }
        return latest
    }

    func stream(_ stream: SCStream, didStopWithError error: Error) {
        lock.lock()
        failure = error
        latest = nil
        lock.unlock()
    }

    func stream(_ stream: SCStream, didOutputSampleBuffer buffer: CMSampleBuffer, of type: SCStreamOutputType) {
        guard type == .screen, buffer.isValid,
              let attachments = CMSampleBufferGetSampleAttachmentsArray(buffer, createIfNecessary: false) as? [[SCStreamFrameInfo: Any]],
              let status = attachments.first?[.status] as? Int else { return }
        guard status == SCFrameStatus.complete.rawValue else {
            // idle 表示画面未变化；blank/suspended 等状态不能沿用旧屏幕内容。
            if status != SCFrameStatus.idle.rawValue {
                lock.lock()
                latest = nil
                lock.unlock()
            }
            return
        }
        guard let pixels = CMSampleBufferGetImageBuffer(buffer) else { return }
        let image = CIImage(cvPixelBuffer: pixels)
        guard let rendered = context.createCGImage(image, from: image.extent) else { return }
        lock.lock()
        if !invalidated { latest = rendered }
        lock.unlock()
    }
}

private final class StopCompletion: @unchecked Sendable {
    private let lock = NSLock()
    private var continuation: CheckedContinuation<Void, Never>?
    init(_ continuation: CheckedContinuation<Void, Never>) { self.continuation = continuation }
    func finish() {
        lock.lock()
        let pending = continuation
        continuation = nil
        lock.unlock()
        pending?.resume()
    }
}

@MainActor
final class ScreenCaptureService {
    private let excludeReader: Bool
    init(excludeReader: Bool = false) { self.excludeReader = excludeReader }

    private var displays: [DisplayCapture] = []
    private var preparation: Task<Void, Error>?
    private var signature = ""
    private var requestedRegion: CGRect?
    private var generation = 0

    private static func activeDisplays() -> [CGDirectDisplayID] {
        var count: UInt32 = 0
        guard CGGetActiveDisplayList(0, nil, &count) == .success, count > 0 else { return [] }
        var ids = [CGDirectDisplayID](repeating: 0, count: Int(count))
        guard CGGetActiveDisplayList(count, &ids, &count) == .success else { return [] }
        return Array(ids.prefix(Int(count))).sorted()
    }

    static func layoutSignature() -> String {
        activeDisplays().map { id in
            let bounds = CGDisplayBounds(id)
            return "\(id):\(bounds.origin.x),\(bounds.origin.y),\(bounds.width),\(bounds.height):\(CGDisplayPixelsWide(id))x\(CGDisplayPixelsHigh(id)):\(CGDisplayRotation(id))"
        }.joined(separator: "|")
    }

    static func desktopBounds() -> CGRect {
        activeDisplays().reduce(CGRect.null) { $0.union(CGDisplayBounds($1)) }
    }

    func capture(region: CGRect?) async throws -> CGImage {
        guard CGPreflightScreenCaptureAccess() else { throw ScreenCaptureFailure.permissionDenied }
        let currentLayout = Self.layoutSignature()
        let desktop = Self.desktopBounds()
        let target = (region ?? desktop).standardized
        guard !target.isEmpty, !target.isNull, !target.isInfinite, desktop.contains(target) else {
            throw ScreenCaptureFailure.invalidRegion
        }
        if signature != currentLayout || requestedRegion != target {
            await stop(); signature = currentLayout; requestedRegion = target
        }
        try Task.checkCancellation()
        let token = generation
        if displays.isEmpty, preparation == nil {
            preparation = Task { [self] in try await prepare(token: token, target: target) }
        }
        if let preparation {
            do { try await preparation.value }
            catch { if token == generation { self.preparation = nil }; throw error }
            if token == generation { self.preparation = nil }
        }
        guard token == generation else { throw ScreenCaptureFailure.stopped }
        let selected = displays.filter { $0.display.frame.intersects(target) }
        guard !selected.isEmpty else { throw ScreenCaptureFailure.invalidRegion }
        let deadline = Date().addingTimeInterval(3)
        var frames: [(DisplayCapture, CGImage)] = []
        repeat {
            try Task.checkCancellation()
            guard token == generation, Self.layoutSignature() == signature else {
                throw ScreenCaptureFailure.stopped
            }
            frames = try selected.compactMap { display in try display.image().map { (display, $0) } }
            if frames.count == selected.count { break }
            try await Task.sleep(nanoseconds: 25_000_000)
        } while Date() < deadline
        guard frames.count == selected.count else { throw ScreenCaptureFailure.timedOut }
        return try Self.compose(frames: frames, target: target)
    }

    private func prepare(token: Int, target: CGRect) async throws {
        let content: SCShareableContent = try await withCheckedThrowingContinuation { continuation in
            let completion = CaptureCompletion(continuation)
            DispatchQueue.global().asyncAfter(deadline: .now() + 8) {
                completion.finish(.failure(ScreenCaptureFailure.timedOut))
            }
            Task {
                do { completion.finish(.success(try await SCShareableContent.excludingDesktopWindows(false, onScreenWindowsOnly: true))) }
                catch { completion.finish(.failure(error)) }
            }
        }
        guard token == generation, !Task.isCancelled else { throw ScreenCaptureFailure.stopped }
        guard !content.displays.isEmpty else { throw ScreenCaptureFailure.noDisplay }
        // 字幕持续采样时排除本应用，包括后来显示的错误提示，避免读回提示正文。
        let excluded = excludeReader ? content.applications.filter { $0.processID == getpid() } : []
        var created: [DisplayCapture] = []
        do {
            for display in content.displays where display.frame.intersects(target) {
                let capture = try DisplayCapture(display: display, bounds: display.frame.intersection(target), excluding: excluded)
                created.append(capture)
                try await capture.start()
                guard token == generation, !Task.isCancelled else { throw ScreenCaptureFailure.stopped }
            }
            displays = created
        } catch {
            for capture in created { await capture.stop() }
            throw error
        }
    }

    func stop() async {
        generation += 1
        let pending = preparation
        pending?.cancel()
        preparation = nil
        let previous = displays
        displays = []
        for display in previous { await display.stop() }
        _ = try? await pending?.value
    }

    // Both images come from compose() in the same RGBA format. Ignore row padding.
    static func samePixels(_ a: CGImage, _ b: CGImage) -> Bool {
        guard a.width == b.width, a.height == b.height, a.bitsPerPixel == 32, b.bitsPerPixel == 32,
              let ad = a.dataProvider?.data, let bd = b.dataProvider?.data,
              let ap = CFDataGetBytePtr(ad), let bp = CFDataGetBytePtr(bd),
              CFDataGetLength(ad) >= a.bytesPerRow * a.height,
              CFDataGetLength(bd) >= b.bytesPerRow * b.height else { return false }
        for y in 0..<a.height {
            if memcmp(ap + y * a.bytesPerRow, bp + y * b.bytesPerRow, a.width * 4) != 0 { return false }
        }
        return true
    }

    private static func compose(frames: [(DisplayCapture, CGImage)], target: CGRect) throws -> CGImage {
        // 混合 Retina 显示器统一到最高像素密度；超大桌面限制工作内存。
        let nativeScale = frames.map { $0.0.scale }.max() ?? 1
        let scale = min(nativeScale, sqrt(16_000_000 / (target.width * target.height)))
        let width = max(1, Int(floor(target.width * scale)))
        let height = max(1, Int(floor(target.height * scale)))
        guard let context = CGContext(data: nil, width: width, height: height, bitsPerComponent: 8,
                                      bytesPerRow: 0, space: CGColorSpaceCreateDeviceRGB(),
                                      bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue) else {
            throw ScreenCaptureFailure.imageUnavailable
        }
        context.setFillColor(CGColor(gray: 0, alpha: 1))
        context.fill(CGRect(x: 0, y: 0, width: CGFloat(width), height: CGFloat(height)))
        for (capture, image) in frames {
            let bounds = capture.captureBounds
            let intersection = target.intersection(bounds)
            let xScale = CGFloat(image.width) / bounds.width
            let yScale = CGFloat(image.height) / bounds.height
            let crop = CGRect(x: (intersection.minX - bounds.minX) * xScale,
                              y: (intersection.minY - bounds.minY) * yScale,
                              width: intersection.width * xScale, height: intersection.height * yScale).integral
            guard let portion = image.cropping(to: crop) else { throw ScreenCaptureFailure.imageUnavailable }
            // Quartz 显示器坐标向下，CGContext 绘图坐标向上。
            let destination = CGRect(x: (intersection.minX - target.minX) * scale,
                                     y: (target.maxY - intersection.maxY) * scale,
                                     width: intersection.width * scale, height: intersection.height * scale)
            context.draw(portion, in: destination)
        }
        guard let image = context.makeImage() else { throw ScreenCaptureFailure.imageUnavailable }
        return image
    }
}
