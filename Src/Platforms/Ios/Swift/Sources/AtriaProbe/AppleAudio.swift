import Foundation
import AVFoundation
#if ATRIA_FRAME_STATS
import QuartzCore
#endif

/// The game polls music synchronously. It must never wait behind a pending effect.
enum AppleAudio {
    fileprivate static let effects = EffectMixer()
    fileprivate static let music = MusicBank()
#if ATRIA_FRAME_STATS
    static func takeEffectActivity() -> EffectActivity { effects.takeActivity() }
#endif

    static func setActive(_ active: Bool) {
        effects.setActive(active)
        music.setActive(active)
    }
}

/// Long music tracks stay on their original streaming player and serial queue.
private final class MusicBank: @unchecked Sendable {
    private let queue = DispatchQueue(label: "Atria music", qos: .userInitiated)
    private var nextID: Int64 = 1
    private var players: [Int64: AVAudioPlayer] = [:]
    private var paused: Set<Int64> = []
    private var active = true

    func openMusic(_ url: URL) -> Int64 {
        queue.sync {
            do {
                let player = try AVAudioPlayer(contentsOf: url)
                let id = nextID
                nextID += 1
                players[id] = player
                return id
            } catch { AppLog.write("Music open failed: \(error)"); return 0 }
        }
    }

    func setActive(_ value: Bool) {
        queue.sync {
            active = value
            if value {
                for id in paused where players[id]?.play() == true { paused.remove(id) }
            } else {
                for (id, player) in players where player.isPlaying {
                    paused.insert(id)
                    player.pause()
                }
            }
        }
    }

    func musicCommand(_ id: Int64, _ command: Int32, _ value: Float) -> Int32 {
        queue.sync { execute(id, command, value) }
    }

    private func execute(_ id: Int64, _ command: Int32, _ value: Float) -> Int32 {
        guard let player = players[id] else { return -1 }
        switch command {
        case 0:
            if !player.isPlaying {
                if active {
                    guard player.play() else { return -1 }
                } else { paused.insert(id) }
            }
        case 1:
            player.stop()
            player.currentTime = 0
            paused.remove(id)
        case 2: player.volume = min(1, max(0, value))
        case 3: return player.isPlaying || paused.contains(id) ? 1 : 0
        case 4:
            player.stop()
            players.removeValue(forKey: id)
            paused.remove(id)
        default: return -1
        }
        return 0
    }
}

/// Each rotation slot has independent volume and playback, while all slots share one sample.
private final class EffectMixer: @unchecked Sendable {
    private final class Voice {
        let buffer: AVAudioPCMBuffer
        var node: AVAudioPlayerNode?
        var volume: Float = 1
        var pending = false
        var generation = 0
        init(_ buffer: AVAudioPCMBuffer) { self.buffer = buffer }
    }

    private let queue = DispatchQueue(label: "Atria effects", qos: .userInitiated)
    private let idLock = NSLock()
    private var nextID: Int64 = 1
    private var voices: [Int64: Voice] = [:]
    private var idle: [AVAudioFormat: [AVAudioPlayerNode]] = [:]
    private lazy var engine = AVAudioEngine()
    private var active = true
    private var playing = 0
#if ATRIA_FRAME_STATS
    // Never hold the measurement lock while decoding or calling the player.
    private let clockLock = NSLock()
    private var clock = EffectClock()

    func takeActivity() -> EffectActivity {
        clockLock.withLock { clock.take(at: CACurrentMediaTime()) }
    }

    private func beginEffect(_ queued: Double, command: Int32?) {
        clockLock.withLock { clock.begin(at: CACurrentMediaTime(), queued: queued, command: command) }
    }

    private func endEffect() {
        clockLock.withLock { clock.end(at: CACurrentMediaTime()) }
    }
#endif


    /// Only ID reservation crosses queues. PCM conversion and all player operations stay serial.
    func loadEffect(_ data: Data, rate: UInt32, channels: Int, bits: Int, slots: Int64) -> Int64 {
        let first = idLock.withLock {
            defer { nextID += slots }
            return nextID
        }
#if ATRIA_FRAME_STATS
        let queued = CACurrentMediaTime()
#endif
        queue.async { [self] in
#if ATRIA_FRAME_STATS
            beginEffect(queued, command: nil)
            defer { endEffect() }
#endif
            let frames = data.count / (channels * (bits / 8))
            guard let format = AVAudioFormat(standardFormatWithSampleRate: Double(rate), channels: AVAudioChannelCount(channels)),
                  let buffer = AVAudioPCMBuffer(pcmFormat: format, frameCapacity: AVAudioFrameCount(frames)),
                  let samples = buffer.floatChannelData else {
                AppLog.write("Effect \(first) has an unsupported PCM format.")
                return
            }
            buffer.frameLength = buffer.frameCapacity
            data.withUnsafeBytes { raw in
                EffectPCM.unpack(raw, bits: bits, channels: channels, output: samples)
            }
            for id in first..<(first + slots) { voices[id] = Voice(buffer) }
        }
        return first
    }

    func setActive(_ value: Bool) {
        queue.sync {
            active = value
            if !value {
                if engine.isRunning { engine.pause() }
                return
            }
            if playing > 0 { _ = startEngine() }
            for (id, voice) in voices where voice.pending { play(id, voice) }
        }
    }

    /// Schedule volume, play, stop and release in the same order as creation.
    func enqueue(_ id: Int64, _ command: Int32, _ value: Float) -> Int32 {
        guard command == 0 || command == 1 || command == 2 || command == 4 else { return -1 }
#if ATRIA_FRAME_STATS
        let queued = CACurrentMediaTime()
#endif
        queue.async { [self] in
#if ATRIA_FRAME_STATS
            beginEffect(queued, command: command)
            defer { endEffect() }
#endif
            if execute(id, command, value) < 0 {
                AppLog.write("Effect \(id) command \(command) failed.")
            }
        }
        return 0
    }

    private func execute(_ id: Int64, _ command: Int32, _ value: Float) -> Int32 {
        guard let voice = voices[id] else { return -1 }
        switch command {
        case 0: play(id, voice)
        case 1, 4:
            voice.pending = false
            voice.node?.stop()
            recycle(voice)
            if command == 4 { voices.removeValue(forKey: id) }
        case 2:
            voice.volume = min(1, max(0, value))
            voice.node?.volume = voice.volume
        default: return -1
        }
        return 0
    }

    private func startEngine() -> Bool {
        if engine.isRunning { return true }
        do { try engine.start(); return true }
        catch { AppLog.write("Effect engine start failed: \(error)"); return false }
    }

    /// A player belongs to a voice only while it is sounding. Reuse nodes with the same bus format.
    private func play(_ id: Int64, _ voice: Voice) {
        guard voice.node == nil else { return }
        voice.pending = !active
        guard active else { return }
        let format = voice.buffer.format
        let node: AVAudioPlayerNode
        if let existing = idle[format, default: []].popLast() {
            node = existing
        } else {
            node = AVAudioPlayerNode()
            engine.attach(node)
            engine.connect(node, to: engine.mainMixerNode, format: format)
        }
        guard startEngine() else {
            idle[format, default: []].append(node)
            return
        }
        voice.node = node
        voice.generation += 1
        playing += 1
        let generation = voice.generation
        node.volume = voice.volume
        node.scheduleBuffer(voice.buffer, completionCallbackType: .dataPlayedBack) { [weak self] _ in
            // A stop can complete an earlier request after this slot has already started another sound.
            self?.queue.async { [weak self] in
                guard let self, let current = self.voices[id], current.generation == generation else { return }
                self.recycle(current)
            }
        }
        // A completed buffer leaves an empty player ready for another immediate schedule.
        if !node.isPlaying { node.play() }
#if ATRIA_FRAME_STATS
        clockLock.withLock { clock.submitted(at: CACurrentMediaTime()) }
#endif
    }

    private func recycle(_ voice: Voice) {
        guard let node = voice.node else { return }
        voice.node = nil
        idle[voice.buffer.format, default: []].append(node)
        playing -= 1
        if playing == 0 {
            queue.asyncAfter(deadline: .now() + 1) { [weak self] in
                guard let self, self.playing == 0, self.engine.isRunning else { return }
                self.engine.pause()
#if ATRIA_FRAME_STATS
                let buffers = Set(self.voices.values.map { ObjectIdentifier($0.buffer) })
                let nodes = self.idle.values.reduce(0) { $0 + $1.count }
                AppLog.write("EffectsIdle voices=\(self.voices.count) buffers=\(buffers.count) nodes=\(nodes)")
#endif
            }
        }
    }
}

@_cdecl("apple_sound_create")
func soundCreate(_ bytes: UnsafeRawPointer?, _ count: Int32, _ rate: UInt32, _ channels: Int32,
                 _ bits: Int32, _ slots: Int32) -> Int64 {
    guard let bytes, count > 0, rate > 0, channels > 0, slots > 0,
          [8, 16, 24, 32].contains(bits), count % (channels * (bits / 8)) == 0 else { return 0 }
    // The managed buffer is pinned only until this call returns.
    return AppleAudio.effects.loadEffect(Data(bytes: bytes, count: Int(count)), rate: rate,
        channels: Int(channels), bits: Int(bits), slots: Int64(slots))
}

@_cdecl("apple_sound_command")
func soundCommand(_ id: Int64, _ command: Int32, _ value: Float) -> Int32 {
    AppleAudio.effects.enqueue(id, command, value)
}

@_cdecl("apple_music_open")
func musicOpen(_ path: UnsafePointer<CChar>?) -> Int64 {
    guard let path else { return 0 }
    return AppleAudio.music.openMusic(URL(fileURLWithPath: String(cString: path)))
}

@_cdecl("apple_music_command")
func musicCommand(_ id: Int64, _ command: Int32, _ value: Float) -> Int32 {
    AppleAudio.music.musicCommand(id, command, value)
}
