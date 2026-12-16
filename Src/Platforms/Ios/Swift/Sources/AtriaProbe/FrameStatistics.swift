#if ATRIA_FRAME_STATS
import CoreFoundation
import Darwin
import Foundation
import QuartzCore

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
            DispatchQueue.global(qos: .utility).async { [paths] in
                AppLog.write(report + "\n" + paths.summary)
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
