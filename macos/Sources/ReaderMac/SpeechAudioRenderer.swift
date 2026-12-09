import AVFoundation

@MainActor
protocol SpeechRendering: AnyObject {
    func render(_ utterance: AVSpeechUtterance, completion: @escaping (Result<Data?, Error>) -> Void)
    func cancel()
}

// 每次只在内存合成一小段。零帧表示该段没有音频，音量和静音采样不参与判断。
private final class SpeechPCM {
    private var pcm = Data()
    private var converter: AVAudioConverter?
    private let lock = NSLock()
    private var ended = false

    func receive(_ buffer: AVAudioBuffer) -> Result<Data?, Error>? {
        lock.lock()
        defer { lock.unlock() }
        guard !ended else { return nil }
        do {
            guard let input = buffer as? AVAudioPCMBuffer else { throw ReaderFailure.message("系统语音返回了未知音频格式。") }
            if input.frameLength == 0 {
                ended = true
                guard !pcm.isEmpty, let format = converter?.outputFormat else { return .success(nil) }
                return .success(wave(format: format))
            }
            if converter == nil, let target = AVAudioFormat(commonFormat: .pcmFormatInt16, sampleRate: input.format.sampleRate,
                                                            channels: input.format.channelCount, interleaved: true) {
                converter = AVAudioConverter(from: input.format, to: target)
            }
            guard let converter, converter.inputFormat == input.format,
                  let output = AVAudioPCMBuffer(pcmFormat: converter.outputFormat, frameCapacity: input.frameLength) else {
                throw ReaderFailure.message("无法转换系统语音的音频格式。")
            }
            try converter.convert(to: output, from: input)
            let audio = output.audioBufferList.pointee.mBuffers
            if let bytes = audio.mData, audio.mDataByteSize > 0 {
                pcm.append(bytes.assumingMemoryBound(to: UInt8.self), count: Int(audio.mDataByteSize))
            }
            return nil
        } catch { ended = true; return .failure(error) }
    }

    private func wave(format: AVAudioFormat) -> Data {
        var data = Data()
        func tag(_ value: String) { data.append(contentsOf: value.utf8) }
        func number<T: FixedWidthInteger>(_ value: T) {
            withUnsafeBytes(of: value.littleEndian) { data.append(contentsOf: $0) }
        }
        let channels = UInt16(format.channelCount), rate = UInt32(format.sampleRate)
        tag("RIFF"); number(UInt32(pcm.count + 36)); tag("WAVE")
        tag("fmt "); number(UInt32(16)); number(UInt16(1)); number(channels)
        number(rate); number(rate * UInt32(channels) * 2); number(channels * 2); number(UInt16(16))
        tag("data"); number(UInt32(pcm.count)); data.append(pcm)
        return data
    }
}

@MainActor
final class SpeechAudioRenderer: NSObject, SpeechRendering, AVSpeechSynthesizerDelegate {
    private var synth = AVSpeechSynthesizer()
    private var pending: ((Result<Data?, Error>) -> Void)?
    private var timeout: Task<Void, Never>?
    private var request: AVSpeechUtterance?

    func render(_ utterance: AVSpeechUtterance, completion: @escaping (Result<Data?, Error>) -> Void) {
        cancel()
        pending = completion
        request = utterance
        synth.delegate = self
        let audio = SpeechPCM()
        synth.write(utterance) { [weak self] buffer in
            guard let result = audio.receive(buffer) else { return }
            Task { @MainActor in self?.finish(utterance, result) }
        }
        timeout = Task { [weak self] in
            do { try await Task.sleep(nanoseconds: 60_000_000_000) } catch { return }
            self?.finish(utterance, .failure(ReaderFailure.message("系统语音合成超时，请重新朗读。")))
        }
    }
    private func finish(_ utterance: AVSpeechUtterance, _ result: Result<Data?, Error>) {
        guard request === utterance else { return }
        let done = pending
        if case .failure = result { cancel() }
        else { timeout?.cancel(); timeout = nil; request = nil; pending = nil }
        done?(result)
    }
    func cancel() {
        timeout?.cancel(); timeout = nil
        guard request != nil else { return }
        request = nil; pending = nil
        synth.delegate = nil
        synth.stopSpeaking(at: .immediate)
        synth = AVSpeechSynthesizer()
    }
    nonisolated func speechSynthesizer(_ synthesizer: AVSpeechSynthesizer, didCancel utterance: AVSpeechUtterance) {
        Task { @MainActor in finish(utterance, .failure(ReaderFailure.message("系统中断了语音合成，请重新朗读。"))) }
    }
}
