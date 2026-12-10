import AVFoundation
import CoreAudio
import Foundation

struct InputDevice: Identifiable, Hashable {
    let id: AudioDeviceID
    let uid: String
    let name: String
    let isBluetooth: Bool
}

enum AudioDevices {
    private static func prop<T>(_ dev: AudioObjectID, _ sel: AudioObjectPropertySelector,
                                _ scope: AudioObjectPropertyScope = kAudioObjectPropertyScopeGlobal, _ value: inout T) -> Bool {
        var addr = AudioObjectPropertyAddress(mSelector: sel, mScope: scope, mElement: kAudioObjectPropertyElementMain)
        var size = UInt32(MemoryLayout<T>.size)
        return AudioObjectGetPropertyData(dev, &addr, 0, nil, &size, &value) == noErr
    }

    private static func string(_ dev: AudioObjectID, _ sel: AudioObjectPropertySelector) -> String? {
        var cf: Unmanaged<CFString>?
        guard prop(dev, sel, kAudioObjectPropertyScopeGlobal, &cf), let s = cf?.takeRetainedValue() else { return nil }
        return s as String
    }

    static func inputs() -> [InputDevice] {
        var addr = AudioObjectPropertyAddress(mSelector: kAudioHardwarePropertyDevices,
                                              mScope: kAudioObjectPropertyScopeGlobal,
                                              mElement: kAudioObjectPropertyElementMain)
        var size: UInt32 = 0
        guard AudioObjectGetPropertyDataSize(AudioObjectID(kAudioObjectSystemObject), &addr, 0, nil, &size) == noErr else { return [] }
        var ids = [AudioDeviceID](repeating: 0, count: Int(size) / MemoryLayout<AudioDeviceID>.size)
        guard AudioObjectGetPropertyData(AudioObjectID(kAudioObjectSystemObject), &addr, 0, nil, &size, &ids) == noErr else { return [] }
        return ids.compactMap { id in
            var saddr = AudioObjectPropertyAddress(mSelector: kAudioDevicePropertyStreams,
                                                   mScope: kAudioDevicePropertyScopeInput,
                                                   mElement: kAudioObjectPropertyElementMain)
            var ssize: UInt32 = 0
            guard AudioObjectGetPropertyDataSize(id, &saddr, 0, nil, &ssize) == noErr, ssize > 0,
                  let uid = string(id, kAudioDevicePropertyDeviceUID),
                  let name = string(id, kAudioObjectPropertyName) else { return nil }
            var transport: UInt32 = 0
            _ = prop(id, kAudioDevicePropertyTransportType, kAudioObjectPropertyScopeGlobal, &transport)
            let bt = transport == kAudioDeviceTransportTypeBluetooth || transport == kAudioDeviceTransportTypeBluetoothLE
            return InputDevice(id: id, uid: uid, name: name, isBluetooth: bt)
        }
    }

    static func defaultInput() -> InputDevice? {
        var id = AudioDeviceID(0)
        guard prop(AudioObjectID(kAudioObjectSystemObject), kAudioHardwarePropertyDefaultInputDevice,
                   kAudioObjectPropertyScopeGlobal, &id) else { return nil }
        return inputs().first { $0.id == id }
    }

    static func device(uid: String) -> InputDevice? { inputs().first { $0.uid == uid } }
}

/// Captures the microphone as 16 kHz mono float32 with an IO-cycle-sized sink (~10 ms),
/// not a tap (which batches ~100 ms), so the last word is in hand the moment you let go.
final class AudioCapture {
    private var engine = AVAudioEngine()
    private var converter: AVAudioConverter?
    private let outFormat = AVAudioFormat(commonFormat: .pcmFormatFloat32, sampleRate: 16000, channels: 1, interleaved: false)!
    private var configObserver: NSObjectProtocol?
    private let lock = NSLock()
    private(set) var isRunning = false
    private(set) var activeDeviceName = ""
    var deviceUID = ""
    var onSamples: (([Float]) -> Void)?
    var onError: ((String) -> Void)?

    func start() {
        lock.lock(); defer { lock.unlock() }
        guard !isRunning else { return }
        engine = AVAudioEngine()
        let input = engine.inputNode
        var dev: InputDevice? = deviceUID.isEmpty ? AudioDevices.defaultInput() : AudioDevices.device(uid: deviceUID)
        if dev == nil { dev = AudioDevices.defaultInput() }
        if let d = dev, let au = input.audioUnit {
            var id = d.id
            AudioUnitSetProperty(au, kAudioOutputUnitProperty_CurrentDevice, kAudioUnitScope_Global, 0,
                                 &id, UInt32(MemoryLayout<AudioDeviceID>.size))
        }
        activeDeviceName = dev?.name ?? "Default input"
        let inFormat = input.outputFormat(forBus: 0)
        guard inFormat.sampleRate > 0, inFormat.channelCount > 0 else {
            onError?("No microphone input available")
            return
        }
        let mono = AVAudioFormat(commonFormat: .pcmFormatFloat32, sampleRate: inFormat.sampleRate, channels: 1, interleaved: false)!
        converter = AVAudioConverter(from: mono, to: outFormat)
        let channels = Int(inFormat.channelCount)
        let sink = AVAudioSinkNode { [weak self] _, frames, abl -> OSStatus in
            self?.handle(abl, frames: Int(frames), channels: channels, mono: mono)
            return noErr
        }
        engine.attach(sink)
        engine.connect(input, to: sink, format: inFormat)
        engine.prepare()
        do {
            try engine.start()
            isRunning = true
        } catch {
            onError?("Microphone failed to start: \(error.localizedDescription)")
            return
        }
        configObserver = NotificationCenter.default.addObserver(
            forName: .AVAudioEngineConfigurationChange, object: engine, queue: .main
        ) { [weak self] _ in self?.restart() }
    }

    func stop() {
        lock.lock(); defer { lock.unlock() }
        guard isRunning else { return }
        if let o = configObserver { NotificationCenter.default.removeObserver(o) }
        configObserver = nil
        engine.stop()
        isRunning = false
    }

    func restart() {
        stop()
        start()
    }

    private func handle(_ abl: UnsafePointer<AudioBufferList>, frames: Int, channels: Int, mono: AVAudioFormat) {
        guard frames > 0, let converter else { return }
        let list = UnsafeMutableAudioBufferListPointer(UnsafeMutablePointer(mutating: abl))
        guard let inBuf = AVAudioPCMBuffer(pcmFormat: mono, frameCapacity: AVAudioFrameCount(frames)),
              let dst = inBuf.floatChannelData?[0] else { return }
        inBuf.frameLength = AVAudioFrameCount(frames)
        // Average the channels into mono (non-interleaved float buffers from the input node).
        if list.count >= 1, let first = list[0].mData?.assumingMemoryBound(to: Float.self) {
            let n = min(channels, list.count)
            if n == 1 {
                dst.update(from: first, count: frames)
            } else {
                for i in 0..<frames {
                    var s: Float = 0
                    for c in 0..<n { s += list[c].mData!.assumingMemoryBound(to: Float.self)[i] }
                    dst[i] = s / Float(n)
                }
            }
        }
        let cap = AVAudioFrameCount(Double(frames) * outFormat.sampleRate / mono.sampleRate + 32)
        guard let out = AVAudioPCMBuffer(pcmFormat: outFormat, frameCapacity: cap) else { return }
        var fed = false
        var err: NSError?
        converter.convert(to: out, error: &err) { _, status in
            if fed { status.pointee = .noDataNow; return nil }
            fed = true
            status.pointee = .haveData
            return inBuf
        }
        if out.frameLength > 0, let ch = out.floatChannelData?[0] {
            onSamples?(Array(UnsafeBufferPointer(start: ch, count: Int(out.frameLength))))
        }
    }
}
