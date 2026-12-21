#if ATRIA_FRAME_STATS
/// Time on the serial effects queue between draw entries, including commands spanning several draws.
struct EffectActivity {
    var plays = 0, loads = 0, commands = 0
    var busy = 0.0, maxDelay = 0.0
    var loading = 0.0, playing = 0.0, stopping = 0.0
    var scheduled = 0, late = 0
    var maxSchedule = 0.0

    mutating func add(_ sample: EffectActivity) {
        plays += sample.plays
        loads += sample.loads
        commands += sample.commands
        busy += sample.busy
        loading += sample.loading
        playing += sample.playing
        stopping += sample.stopping
        maxDelay = max(maxDelay, sample.maxDelay)
        scheduled += sample.scheduled
        late += sample.late
        maxSchedule = max(maxSchedule, sample.maxSchedule)
    }
}

/// Split a running operation at the sample boundary. Queue delay is measured once at its start.
struct EffectClock {
    private var started: Double?
    private var command: Int32?
    private var playQueued: Double?
    private var sample = EffectActivity()

    mutating func begin(at time: Double, queued: Double, command: Int32?) {
        started = time
        self.command = command
        playQueued = command == 0 ? queued : nil
        sample.commands += 1
        if command == nil { sample.loads += 1 }
        if command == 0 { sample.plays += 1 }
        sample.maxDelay = max(sample.maxDelay, time - queued)
    }

    /// Count only submitted buffers. Ignored repeats and plays deferred until resume have no sample.
    mutating func submitted(at time: Double) {
        guard let playQueued else { return }
        let delay = time - playQueued
        sample.scheduled += 1
        if delay > 0.050 { sample.late += 1 }
        sample.maxSchedule = max(sample.maxSchedule, delay)
    }

    /// Charge only the section inside this display interval, including an operation still in flight.
    private mutating func account(until time: Double) {
        guard let start = started else { return }
        let elapsed = max(0, time - start)
        sample.busy += elapsed
        switch command {
        case nil: sample.loading += elapsed
        case 0: sample.playing += elapsed
        case 1, 4: sample.stopping += elapsed
        default: break
        }
        started = time
    }

    mutating func end(at time: Double) {
        account(until: time)
        started = nil
        playQueued = nil
    }

    mutating func take(at time: Double) -> EffectActivity {
        account(until: time)
        defer { sample = EffectActivity() }
        return sample
    }
}

/// Main-thread work between the previous poll and entry to the next Metal draw.
struct MainLoopInterval {
    var effects = EffectActivity()
    var turns = 0, wakes = 0, layouts = 0
    var cpu = 0.0, waiting = 0.0, longestWait = 0.0, layout = 0.0
    private var sleepStart: Double?

    mutating func beforeWaiting(_ time: Double) { sleepStart = time }

    mutating func afterWaiting(_ time: Double) {
        guard let start = sleepStart else { return }
        sleepStart = nil
        let duration = max(0, time - start)
        waiting += duration
        longestWait = max(longestWait, duration)
        wakes += 1
    }

    mutating func add(_ sample: MainLoopInterval) {
        effects.add(sample.effects)
        turns += sample.turns
        wakes += sample.wakes
        layouts += sample.layouts
        cpu += sample.cpu
        waiting += sample.waiting
        longestWait = max(longestWait, sample.longestWait)
        layout += sample.layout
    }

    /// CPU, layout wall time and run-loop waits are independent measurements.
    var summary: String {
        func us(_ seconds: Double) -> Int { Int((seconds * 1_000_000).rounded()) }
        return "turns=\(turns) wakes=\(wakes) sleepUs=\(us(waiting)) maxSleepUs=\(us(longestWait))"
            + " mainCpuUs=\(us(cpu)) layouts=\(layouts) layoutUs=\(us(layout))"
            + " fxCommands=\(effects.commands) fxPlays=\(effects.plays) fxLoads=\(effects.loads)"
            + " fxBusyUs=\(us(effects.busy)) fxMaxDelayUs=\(us(effects.maxDelay))"
            + " fxScheduled=\(effects.scheduled) fxLate=\(effects.late) fxScheduleUs=\(us(effects.maxSchedule))"
            + " fxLoadUs=\(us(effects.loading)) fxPlayUs=\(us(effects.playing)) fxStopUs=\(us(effects.stopping))"
    }
}

/// Wall time in seconds. GPU execution overlaps submission and waiting.
struct FramePath {
    var main = MainLoopInterval()
    var callbacks = 0, missedDrawables = 0
    var outside = 0.0, longestGap = 0.0, stats = 0.0, ui = 0.0, errorCheck = 0.0
    var copy = 0.0, upload = 0.0
    var drawable = 0.0, encode = 0.0, wait = 0.0, gpu = 0.0

    /// Include callbacks that found the previous sequence or could not present a drawable.
    mutating func add(_ draw: FramePath, gap: Double) {
        main.add(draw.main)
        callbacks += 1
        missedDrawables += draw.missedDrawables
        outside += gap
        longestGap = max(longestGap, gap)
        stats += draw.stats
        ui += draw.ui
        errorCheck += draw.errorCheck
        copy += draw.copy
        upload += draw.upload
        drawable += draw.drawable
        encode += draw.encode
        wait += draw.wait
        gpu += draw.gpu
    }

    var summary: String {
        func us(_ seconds: Double) -> Int { Int((seconds * 1_000_000).rounded()) }
        return "callbacks=\(callbacks) missing=\(missedDrawables) outsideUs=\(us(outside)) maxGapUs=\(us(longestGap))"
            + " statsUs=\(us(stats)) uiUs=\(us(ui)) errorCheckUs=\(us(errorCheck))"
            + " copyUs=\(us(copy)) uploadUs=\(us(upload)) drawableUs=\(us(drawable))"
            + " encodeUs=\(us(encode)) waitUs=\(us(wait)) gpuUs=\(us(gpu))"
    }
}

/// Keep a bounded summary for a window and the full interval ending at its slowest fresh frame.
struct FramePaths {
    private var window = FramePath(), pending = FramePath(), peak = FramePath()
    private var longest = 0.0
    private var from: Int32 = 0, to: Int32 = 0
    private var gaps: [(from: Int32, to: Int32, seconds: Double, main: MainLoopInterval)] = []

    mutating func observe(_ draw: FramePath, gap: Double, previous: Int32, sequence: Int32, completedInterval: Double?) {
        window.add(draw, gap: gap)
        pending.add(draw, gap: gap)
        // Gaps are disjoint, hence at most 200 samples per ten-second window.
        if gap > 0.050 {
            gaps.append((previous, sequence, gap, draw.main))
        }
        guard let interval = completedInterval else { return }
        if interval > longest {
            longest = interval
            from = previous
            to = sequence
            peak = pending
        }
        pending = FramePath()
    }

    var summary: String {
        var text = "FrameStages " + window.summary
        if longest > 0 {
            text += "\nFramePeak from=\(from) to=\(to) intervalUs=\(Int((longest * 1_000_000).rounded())) " + peak.summary
        }
        text += "\nFrameLoop " + window.main.summary
        for sample in gaps {
            let us = Int((sample.seconds * 1_000_000).rounded())
            text += "\nFrameGap from=\(sample.from) to=\(sample.to) gapUs=\(us) " + sample.main.summary
        }
        return text
    }
}
#endif
