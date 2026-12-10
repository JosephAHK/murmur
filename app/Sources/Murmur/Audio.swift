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

    private var defaultListener: AudioObjectPropertyListenerBlock?
    private var lastRestart = Date.distantPast

    /// Follow the system default mic: when it changes (headset plugged in, AirPods connect), restart on it.
    private func watchDefaultInput() {
        guard defaultListener == nil else { return }
        var addr = AudioObjectPropertyAddress(mSelector: kAudioHardwarePropertyDefaultInputDevice,
                                              mScope: kAudioObjectPropertyScopeGlobal, mElement: kAudioObjectPropertyElementMain)
        let block: AudioObjectPropertyListenerBlock = { [weak self] _, _ in
            guard let self, self.deviceUID.isEmpty, self.isRunning else { return }
            mlog("default input changed; restarting audio")
            self.restart()
        }
        defaultListener = block
        AudioObjectAddPropertyListenerBlock(AudioObjectID(kAudioObjectSystemObject), &addr, .main, block)
    }

    func start() {
        lock.lock(); defer { lock.unlock() }
        guard !isRunning else { return }
        watchDefaultInput()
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
        let hwFormat = input.inputFormat(forBus: 0)
        mlog("audio start device=\(activeDeviceName) out=\(inFormat.sampleRate)Hz/\(inFormat.channelCount)ch in=\(hwFormat.sampleRate)Hz/\(hwFormat.channelCount)ch")
        rateStart = nil; rateSamples = 0; rateFrames = 0; rateLogged = 0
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
        startedFormat = (activeDeviceName, inFormat.sampleRate, inFormat.channelCount)
        startedAt = Date()
        configObserver = NotificationCenter.default.addObserver(
            forName: .AVAudioEngineConfigurationChange, object: engine, queue: .main
        ) { [weak self] _ in self?.configurationChanged() }
    }

    func stop() {
        lock.lock(); defer { lock.unlock() }
        guard isRunning else { return }
        if let o = configObserver { NotificationCenter.default.removeObserver(o) }
        configObserver = nil
        engine.stop()
        isRunning = false
    }

    private var startedFormat: (String, Double, AVAudioChannelCount)?
    private var startedAt = Date.distantPast

    /// macOS posts a configuration change whenever *any* app starts or stops using the mic, which can
    /// ping-pong between apps. Restart only if our device or its format really changed, and not in a burst.
    private func configurationChanged() {
        guard Date().timeIntervalSince(startedAt) > 1.5 else { return }
        let dev = deviceUID.isEmpty ? AudioDevices.defaultInput() : AudioDevices.device(uid: deviceUID)
        let fmt = engine.inputNode.inputFormat(forBus: 0)
        if let s = startedFormat, s.0 == (dev?.name ?? s.0), s.1 == fmt.sampleRate, s.2 == fmt.channelCount, engine.isRunning {
            return
        }
        mlog("audio configuration changed (\(dev?.name ?? "?") \(fmt.sampleRate)Hz); restarting")
        restart()
    }

    func restart() {
        lastRestart = Date()
        stop()
        start()
    }

    private var rateStart: Date?
    private var rateSamples = 0
    private var rateFrames = 0
    private var rateLogged = 0

    private func handle(_ abl: UnsafePointer<AudioBufferList>, frames: Int, channels: Int, mono: AVAudioFormat) {
        guard frames > 0, let converter else { return }
        if rateStart == nil { rateStart = Date() }
        rateFrames += frames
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
        rateSamples += Int(out.frameLength)
        // Watchdog: if the device's real rate no longer matches the format we built for (it changed under
        // us), audio comes out sped up or slowed down. Rebuild the engine on the device's current format.
        if let t0 = rateStart, Date().timeIntervalSince(t0) > 2 {
            let el = Date().timeIntervalSince(t0)
            let inRate = Double(rateFrames) / el
            if rateLogged < 1 {
                mlog(String(format: "audio rate: in %.0f frames/s (declared %.0f), out %.0f samples/s, callback %d frames", inRate, mono.sampleRate, Double(rateSamples) / el, frames))
                rateLogged += 1
            }
            if abs(inRate / mono.sampleRate - 1) > 0.15, Date().timeIntervalSince(lastRestart) > 3 {
                mlog(String(format: "audio rate mismatch: %.0f frames/s vs declared %.0f; restarting", inRate, mono.sampleRate))
                DispatchQueue.main.async { [weak self] in self?.restart() }
            }
            rateStart = Date(); rateFrames = 0; rateSamples = 0
        }
        if out.frameLength > 0, let ch = out.floatChannelData?[0] {
            onSamples?(Array(UnsafeBufferPointer(start: ch, count: Int(out.frameLength))))
        }
    }
}
