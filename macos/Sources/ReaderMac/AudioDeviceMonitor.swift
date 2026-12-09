import CoreAudio
import Foundation

/// 系统切换默认输出时暂停，避免继续向已断开的设备累积内容。
@MainActor
final class AudioDeviceMonitor {
    var onChange: (() -> Void)?
    private var listener: AudioObjectPropertyListenerBlock?
    private var address = AudioObjectPropertyAddress(mSelector: kAudioHardwarePropertyDefaultOutputDevice,
                                                      mScope: kAudioObjectPropertyScopeGlobal,
                                                      mElement: kAudioObjectPropertyElementMain)
    func start() {
        guard listener == nil else { return }
        let callback: AudioObjectPropertyListenerBlock = { [weak self] _, _ in
            Task { @MainActor in self?.onChange?() }
        }
        if AudioObjectAddPropertyListenerBlock(AudioObjectID(kAudioObjectSystemObject), &address, .main, callback) == noErr {
            listener = callback
        }
    }
    func stop() {
        if let listener { AudioObjectRemovePropertyListenerBlock(AudioObjectID(kAudioObjectSystemObject), &address, .main, listener) }
        listener = nil
    }
}
