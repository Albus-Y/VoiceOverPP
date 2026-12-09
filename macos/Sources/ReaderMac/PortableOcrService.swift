import CoreGraphics
import CryptoKit
import Foundation
import ImageIO
import ReaderCore
import UniformTypeIdentifiers

private final class WorkerCall: @unchecked Sendable {
    private let lock = NSLock()
    private var process: Process?
    private var ended = false
    private var cancelled = false
    private var timedOut = false

    func attach(_ process: Process) throws {
        try lock.withLock {
            guard !cancelled else { throw CancellationError() }
            self.process = process
        }
    }

    func check() throws {
        try lock.withLock { try checkStatus() }
    }

    private func checkStatus() throws {
        if timedOut { throw ReaderFailure.message("离线 OCR 超时，请缩小区域后重试。") }
        if cancelled { throw CancellationError() }
    }

    func cancel(timeout: Bool = false) {
        let target: Process? = lock.withLock {
            guard !ended && !cancelled else { return nil }
            cancelled = true
            timedOut = timeout
            return process
        }
        if let target { terminateWorker(target) }
    }

    func finish() throws {
        try lock.withLock {
            ended = true
            process = nil
            try checkStatus()
        }
    }
}

private func terminateWorker(_ process: Process) {
    guard process.isRunning else { return }
    process.terminate()
    DispatchQueue.global().asyncAfter(deadline: .now() + 1) {
        if process.isRunning { kill(process.processIdentifier, SIGKILL) }
    }
}

final class PortableOcrService: @unchecked Sendable {
    let root: URL
    private let queue = DispatchQueue(label: "reader.portable.ocr", qos: .userInitiated)
    private let lock = NSLock()
    // 代号和当前请求由 lock 保护。进程、管道和内存压力状态只由串行队列访问。
    private var generation: UInt64 = 0
    private var activeCall: WorkerCall?
    private let pressureSource: DispatchSourceMemoryPressure
    private var underMemoryPressure = false
    private var current: Process?
    private var input: FileHandle?
    private var output: FileHandle?
    private var verified = false

    init(root: URL? = nil) {
        self.root = root ?? Bundle.main.bundleURL.appendingPathComponent("Contents/Resources/ocr", isDirectory: true)
        pressureSource = DispatchSource.makeMemoryPressureSource(eventMask: [.normal, .warning, .critical], queue: nil)
        pressureSource.setEventHandler { [weak self] in
            guard let self else { return }
            memoryPressureChanged(pressureSource.data)
        }
        pressureSource.activate()
    }

    deinit {
        pressureSource.cancel()
        if let current { terminateWorker(current) }
    }

    var available: Bool { FileManager.default.isExecutableFile(atPath: root.appendingPathComponent("runtime/ReaderOcr").path) }

    func stop() {
        let call = lock.withLock {
            generation &+= 1
            // 在新代号的请求入队前，先排好旧进程的清理。
            queue.async { self.discardWorker() }
            return activeCall
        }
        call?.cancel()
    }

    func memoryPressureChanged(_ event: DispatchSource.MemoryPressureEvent) {
        // 与识别串行处理。即使告警在推理过程中到达，也先交付当前结果。
        queue.async {
            if !event.intersection([.warning, .critical]).isEmpty {
                self.underMemoryPressure = true
                self.discardWorker()
            } else if event.contains(.normal) {
                self.underMemoryPressure = false
            }
        }
    }

    private func discardWorker() {
        if let current { terminateWorker(current) }
        current = nil
        input = nil
        output = nil
    }

    func recognize(_ image: CGImage, engine: OcrEngine) async throws -> String {
        let call = WorkerCall()
        let ticket = lock.withLock { generation }
        return try await withTaskCancellationHandler(operation: {
            try Task.checkCancellation()
            return try await withCheckedThrowingContinuation { continuation in
                queue.async { [self] in
                    do {
                        try lock.withLock {
                            guard generation == ticket else { throw CancellationError() }
                            try call.check()
                            activeCall = call
                        }
                    } catch {
                        continuation.resume(throwing: error)
                        return
                    }

                    var result = Result { try request(image, engine: engine, call: call) }
                    // 完成和取消在同一把锁内定序，成功后迟到的取消不能终止下一次复用。
                    do {
                        try lock.withLock {
                            defer { activeCall = nil }
                            try call.finish()
                            guard generation == ticket else { throw CancellationError() }
                        }
                    } catch { result = .failure(error) }

                    switch result {
                    case .success where !underMemoryPressure: break
                    default: discardWorker()
                    }
                    continuation.resume(with: result)
                }
            }
        }, onCancel: { call.cancel() })
    }

    private func request(_ image: CGImage, engine: OcrEngine, call: WorkerCall) throws -> String {
        try call.check()
        guard engine != .vision else { throw ReaderFailure.message("无效的离线 OCR 引擎。") }
        guard image.width * image.height <= 16_000_000 else { throw ReaderFailure.message("图像过大，请缩小识别区域。") }
        let encoded = NSMutableData()
        guard let destination = CGImageDestinationCreateWithData(encoded, UTType.png.identifier as CFString, 1, nil) else {
            throw ReaderFailure.message("无法编码识别图像。")
        }
        CGImageDestinationAddImage(destination, image, nil)
        guard CGImageDestinationFinalize(destination), encoded.length <= 64 * 1024 * 1024 else {
            throw ReaderFailure.message("识别图像超过安全上限。")
        }
        try call.check()
        let process = try ensureProcess(call)
        try call.attach(process)
        let deadline = DispatchWorkItem { call.cancel(timeout: true) }
        DispatchQueue.global().asyncAfter(deadline: .now() + 45, execute: deadline)
        defer { deadline.cancel() }
        var payload = Data()
        for number: UInt32 in [engine == .tiny ? 1 : 2, UInt32(encoded.length)] {
            var value = number.littleEndian
            withUnsafeBytes(of: &value) { payload.append(contentsOf: $0) }
        }
        payload.append(encoded as Data)
        guard let input, let output else { throw ReaderFailure.message("离线 OCR 管道未就绪。") }
        try input.write(contentsOf: payload)
        let header = try Self.readExact(output, count: 8)
        let status = Self.integer(header, offset: 0)
        let length = Self.integer(header, offset: 4)
        guard length <= 2 * 1024 * 1024 else { throw ReaderFailure.message("离线 OCR 返回的数据无效。") }
        let body = try Self.readExact(output, count: Int(length))
        try call.check()
        guard status == 0, let text = String(data: body, encoding: .utf8) else {
            throw ReaderFailure.message("离线 OCR 识别失败。请检查资源完整性或切换 Apple Vision。")
        }
        return text
    }

    private func ensureProcess(_ call: WorkerCall) throws -> Process {
        if let current, current.isRunning { return current }
        guard available else { throw ReaderFailure.message("离线 OCR 组件未随包提供，请使用完整 Mac 应用或选择 Apple Vision。") }
        if !verified { try verifyResources(); verified = true }
        try call.check()
        let process = Process()
        process.executableURL = root.appendingPathComponent("runtime/ReaderOcr")
        process.arguments = ["--parent", String(getpid()), "--models", root.appendingPathComponent("models").path]
        let incoming = Pipe(), outgoing = Pipe()
        process.standardInput = incoming
        process.standardOutput = outgoing
        // 推理库诊断可能包含输入；不落盘，不转发给应用日志。
        process.standardError = FileHandle.nullDevice
        _ = fcntl(incoming.fileHandleForWriting.fileDescriptor, F_SETNOSIGPIPE, 1)
        try process.run()
        input = incoming.fileHandleForWriting
        output = outgoing.fileHandleForReading
        current = process
        return process
    }

    private func verifyResources() throws {
        let data = try Data(contentsOf: root.appendingPathComponent("manifest.json"))
        let files = try JSONDecoder().decode([String: String].self, from: data)
        guard files["runtime/ReaderOcr"] != nil,
              ["det_tiny", "rec_tiny", "det_small", "rec_small"].allSatisfy({ files["models/PP-OCRv6_\($0).onnx"] != nil }) else {
            throw ReaderFailure.message("离线 OCR 校验清单不完整。")
        }
        let base = root.resolvingSymlinksInPath().path + "/"
        for (relative, expected) in files {
            let file = root.appendingPathComponent(relative).resolvingSymlinksInPath()
            guard !relative.hasPrefix("/"), !relative.split(separator: "/").contains(".."), file.path.hasPrefix(base) else {
                throw ReaderFailure.message("离线 OCR 资源路径无效。")
            }
            let handle = try FileHandle(forReadingFrom: file)
            defer { try? handle.close() }
            var hash = SHA256()
            while let block = try handle.read(upToCount: 1024 * 1024), !block.isEmpty { hash.update(data: block) }
            let actual = hash.finalize().map { String(format: "%02x", $0) }.joined()
            guard actual == expected else { throw ReaderFailure.message("离线 OCR 资源校验失败，请重新复制完整应用。") }
        }
    }

    private static func integer(_ data: Data, offset: Int) -> UInt32 {
        (0..<4).reduce(0) { $0 | UInt32(data[offset + $1]) << (8 * $1) }
    }

    private static func readExact(_ file: FileHandle, count: Int) throws -> Data {
        var result = Data()
        while result.count < count {
            guard let part = try file.read(upToCount: count - result.count), !part.isEmpty else {
                throw ReaderFailure.message("离线 OCR 进程意外退出，下次识别会重新启动。")
            }
            result.append(part)
        }
        return result
    }
}
