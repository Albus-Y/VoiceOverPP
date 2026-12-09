import CoreGraphics
import Foundation
import Vision

enum VisionOcrFailure: LocalizedError {
    case unsupportedLanguages
    var errorDescription: String? { "系统 Vision OCR 未提供所需的中文或英文识别语言。" }
}

final class VisionOcrService: @unchecked Sendable {
    private let queue = DispatchQueue(label: "reader.vision.ocr", qos: .userInitiated)

    func recognize(_ image: CGImage) async throws -> String {
        let call = VisionCall()
        return try await withTaskCancellationHandler(operation: {
        try Task.checkCancellation()
        let text: String = try await withCheckedThrowingContinuation { continuation in
            queue.async {
                let deadline = DispatchWorkItem { call.cancel(timeout: true) }
                DispatchQueue.global().asyncAfter(deadline: .now() + 20, execute: deadline)
                defer { deadline.cancel(); call.finish() }
                do {
                    let request = VNRecognizeTextRequest()
                    try call.attach(request)
                    request.recognitionLevel = .accurate
                    request.usesLanguageCorrection = true
                    let supported = try request.supportedRecognitionLanguages()
                    let preferred = ["zh-Hans", "zh-Hant", "en-US", "en-GB"]
                    let languages = preferred.filter { supported.contains($0) }
                    guard !languages.isEmpty else { throw VisionOcrFailure.unsupportedLanguages }
                    request.recognitionLanguages = languages
                    request.automaticallyDetectsLanguage = true
                    try VNImageRequestHandler(cgImage: image, orientation: .up, options: [:]).perform([request])
                    try call.check()
                    // Vision 坐标原点在左下：从上到下，同一行从左到右。
                    let observations = (request.results ?? []).sorted { lhs, rhs in
                        if lhs.boundingBox.midY != rhs.boundingBox.midY {
                            return lhs.boundingBox.midY > rhs.boundingBox.midY
                        }
                        return lhs.boundingBox.minX < rhs.boundingBox.minX
                    }
                    let text = observations.compactMap { $0.topCandidates(1).first?.string }
                        .map { $0.trimmingCharacters(in: .whitespacesAndNewlines) }
                        .filter { !$0.isEmpty }.joined(separator: "\n")
                    continuation.resume(returning: text)
                } catch {
                    do { try call.check(); continuation.resume(throwing: ReaderFailure.message("Apple Vision 识别失败，请缩小区域或切换引擎。")) }
                    catch { continuation.resume(throwing: error) }
                }
            }
        }
        try Task.checkCancellation()
        return text
        }, onCancel: { call.cancel() })
    }
}

private final class VisionCall: @unchecked Sendable {
    private let lock = NSLock()
    private var request: VNRequest?
    private var cancelled = false
    private var timedOut = false
    private var ended = false
    func attach(_ request: VNRequest) throws {
        try lock.withLock {
            guard !cancelled else { throw CancellationError() }
            self.request = request
        }
    }
    func check() throws {
        try lock.withLock {
            if timedOut { throw ReaderFailure.message("Apple Vision 识别超时，请缩小区域后重试。") }
            if cancelled { throw CancellationError() }
        }
    }
    func cancel(timeout: Bool = false) {
        let target: VNRequest? = lock.withLock {
            guard !ended else { return nil }
            cancelled = true; timedOut = timeout
            return request
        }
        target?.cancel()
    }
    func finish() { lock.withLock { ended = true; request = nil } }
}
