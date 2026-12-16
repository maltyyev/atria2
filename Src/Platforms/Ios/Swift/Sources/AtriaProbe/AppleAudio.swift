import Foundation
import AVFoundation
#if ATRIA_FRAME_STATS
import QuartzCore
#endif

/// The game polls music synchronously. It must never wait behind a pending effect.
enum AppleAudio {
    fileprivate static let effects = PlayerBank(label: "Atria effects")
    fileprivate static let music = PlayerBank(label: "Atria music")
#if ATRIA_FRAME_STATS
    static func takeEffectActivity() -> EffectActivity { effects.takeActivity() }
#endif

    static func setActive(_ active: Bool) {
        effects.setActive(active)
        music.setActive(active)
    }
}

/// Only the serial queue touches players and pause state. IDs are reserved before async decoding.
private final class PlayerBank: @unchecked Sendable {
    private let queue: DispatchQueue
    private let idLock = NSLock()
    private var nextID: Int64 = 1
    private var players: [Int64: AVAudioPlayer] = [:]
    private var paused: Set<Int64> = []
    private var active = true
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

    init(label: String) {
        queue = DispatchQueue(label: label, qos: .userInitiated)
    }

    private func reserveID() -> Int64 {
        idLock.withLock {
            defer { nextID += 1 }
            return nextID
        }
    }

    func loadEffect(_ data: Data) -> Int64 {
        let id = reserveID()
#if ATRIA_FRAME_STATS
        let queued = CACurrentMediaTime()
#endif
        queue.async { [self] in
#if ATRIA_FRAME_STATS
            beginEffect(queued, command: nil)
            defer { endEffect() }
#endif
            do { players[id] = try AVAudioPlayer(data: data) }
            catch { AppLog.write("Effect \(id) decode failed: \(error)") }
        }
        return id
    }

    func openMusic(_ url: URL) -> Int64 {
        queue.sync {
            do {
                let player = try AVAudioPlayer(contentsOf: url)
                let id = reserveID()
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

@_cdecl("apple_sound_create")
func soundCreate(_ bytes: UnsafeRawPointer?, _ count: Int32) -> Int64 {
    guard let bytes, count > 0 else { return 0 }
    // The managed buffer is pinned only until this call returns.
    return AppleAudio.effects.loadEffect(Data(bytes: bytes, count: Int(count)))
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
