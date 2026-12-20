#if ATRIA_FRAME_STATS
import CoreFoundation
import Darwin
import NativeCore
import Foundation
import QuartzCore
import UIKit
import AVFoundation

/// Diagnostic builds only. Measure completed Metal work and distinct Core submissions separately.
@MainActor final class FrameStatistics {
    private var scene = "startup"
    private var width = 0, height = 0
    private var start = 0.0, previous = 0.0
    private var cpuStart = 0.0
    private var last: Int32 = 0
    private var polls = 0, submissions = 0, skipped = 0
    private var intervals: [Double] = []
    private var paths = FramePaths()
    private var lastPoll = 0.0
    private var observers: [CFRunLoopObserver] = []
    private var main = MainLoopInterval()
    private var lastThreadCPU: UInt64 = 0
    private var battery = BatteryRun()
    private weak var screen: UIScreen?
    private var monitoring = false
    private var enabledHere = false

    /// Focus changes delimit the measurement even if no Metal frame is pending.
    func setActive(_ active: Bool, screen: UIScreen?) {
        if let screen { self.screen = screen }
        guard active != monitoring else { return }
        let device = UIDevice.current
        if active {
            enabledHere = !device.isBatteryMonitoringEnabled
            if enabledHere { device.isBatteryMonitoringEnabled = true }
            monitoring = true
            logPower("start")
        } else {
            finish()
            logPower("stop")
            monitoring = false
            battery.suspend()
            if enabledHere { device.isBatteryMonitoringEnabled = false }
        }
    }

    /// Read system settings on the main actor. Only immutable log text crosses to the writer.
    func powerSnapshot(_ reason: String) -> String? {
        guard monitoring else { return nil }
        let device = UIDevice.current
        let state = device.batteryState
        let level = device.batteryLevel
        let now = CACurrentMediaTime()
        let run = battery.sample(at: now, level: level, unplugged: state == .unplugged)
        let pct = (0...1).contains(level) ? level * 100 : -1
        let brightness = screen.map { $0.brightness * 100 } ?? -1
        let output = AVAudioSession.sharedInstance().outputVolume * 100
        return "PowerStats event=\(reason) scene=\(scene) tickMs=\(Int(now * 1000))"
            + " batteryPct=\(pct) state=\(state.rawValue) brightnessPct=\(brightness)"
            + " volumePct=\(output) lowPower=\(ProcessInfo.processInfo.isLowPowerModeEnabled) \(run)"
    }

    func logPower(_ reason: String) {
        if let line = powerSnapshot(reason) { AppLog.write(line) }
    }

    /// Observe only existing wakeups. Bracket the wait after other work and before wake handlers.
    private func observeMainLoop() {
        let wakeMask = CFRunLoopActivity.beforeTimers.rawValue | CFRunLoopActivity.afterWaiting.rawValue
        let wake = CFRunLoopObserverCreateWithHandler(nil, wakeMask, true, Int.min) { [weak self] _, phase in
            MainActor.assumeIsolated {
                if phase == .beforeTimers { self?.main.turns += 1 }
                else { self?.main.afterWaiting(CACurrentMediaTime()) }
            }
        }
        let sleep = CFRunLoopObserverCreateWithHandler(nil, CFRunLoopActivity.beforeWaiting.rawValue,
                                                     true, Int.max) { [weak self] _, _ in
            MainActor.assumeIsolated { self?.main.beforeWaiting(CACurrentMediaTime()) }
        }
        guard let wake, let sleep else {
            AppLog.write("Main loop observation unavailable.")
            return
        }
        observers = [wake, sleep]
        for observer in observers { CFRunLoopAddObserver(CFRunLoopGetMain(), observer, .commonModes) }
    }

    /// Snapshot before input, pixel copying and Metal work so their CPU time stays outside the gap.
    func beginDraw() -> MainLoopInterval {
        let effects = AppleAudio.takeEffectActivity()
        guard start != 0 else { return MainLoopInterval() }
        main.effects = effects
        let cpu = clock_gettime_nsec_np(CLOCK_THREAD_CPUTIME_ID)
        if cpu >= lastThreadCPU { main.cpu = Double(cpu - lastThreadCPU) / 1_000_000_000 }
        return main
    }

    func recordLayout(_ duration: Double) {
        main.layouts += 1
        main.layout += duration
    }

    func changeScene(_ next: String) {
        guard scene != next else { return }
        finish()
        scene = next
    }

    /// One interval spans two successful completions with different Core sequence numbers.
    func poll(sequence: Int32, width: Int, height: Int, submitted: Bool, started: Double, path: FramePath) {
        let now = CACurrentMediaTime()
        lastThreadCPU = clock_gettime_nsec_np(CLOCK_THREAD_CPUTIME_ID)
        main = MainLoopInterval()
        if self.width != width || self.height != height {
            finish()
            self.width = width
            self.height = height
        }
        if start == 0 {
            observeMainLoop()
            start = now
            cpuStart = Double(clock()) / Double(CLOCKS_PER_SEC)
            previous = now
            lastPoll = now
            last = sequence
            return
        }
        let fresh = submitted && last != sequence
        paths.observe(path, gap: max(0, started - lastPoll), previous: last, sequence: sequence,
            completedInterval: fresh ? now - previous : nil)
        lastPoll = now
        polls += 1
        if submitted { submissions += 1 }
        if fresh {
            intervals.append((now - previous) * 1000)
            skipped += max(0, Int(sequence) - Int(last) - 1)
            previous = now
            last = sequence
        }
        if now - start >= 10 { finish() }
    }

    /// Flush at a scene boundary or suspend so background time never lowers the reported rate.
    func finish() {
        guard start != 0 else { return }
        for observer in observers { CFRunLoopObserverInvalidate(observer) }
        observers.removeAll()
        let elapsed = CACurrentMediaTime() - start
        let cpu = Double(clock()) / Double(CLOCKS_PER_SEC) - cpuStart
        if elapsed >= 1 {
            intervals.sort()
            func percentile(_ p: Int) -> Double {
                intervals.isEmpty ? 0 : intervals[(intervals.count * p - 1) / 100]
            }
            var usage = rusage()
            let peak = getrusage(RUSAGE_SELF, &usage) == 0 ? Int(usage.ru_maxrss) : -1
            let thermal = ProcessInfo.processInfo.thermalState.rawValue
            let report = "FrameStats scene=\(scene) size=\(width)x\(height) ms=\(Int(elapsed * 1000))"
                + " polls=\(polls) metal=\(submissions) new=\(intervals.count) skipped=\(skipped)"
                + " p50ms=\(percentile(50)) p95ms=\(percentile(95)) p99ms=\(percentile(99))"
                + " maxMs=\(intervals.last ?? 0) over50=\(intervals.filter { $0 > 50 }.count)"
                + " cpuMs=\(Int(cpu * 1000)) peakRSS=\(peak) thermal=\(thermal)"
                + " rssBytes=\(atria_resident_bytes()) heapBytes=\(atria_managed_bytes()) collections=\(atria_collection_count())"
            let power = powerSnapshot("window").map { "\n" + $0 } ?? ""
            DispatchQueue.global(qos: .utility).async { [paths] in
                AppLog.write(report + "\n" + paths.summary + power)
            }
        }
        intervals.removeAll(keepingCapacity: true)
        paths = FramePaths()
        polls = 0
        submissions = 0
        skipped = 0
        start = 0
    }
}
#endif
