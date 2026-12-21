/// Simulate repeated polls, a missing drawable and a slow callback without a GPU.
@main enum FramePathChecks {
    static func main() {
        var effects = EffectClock()
        effects.begin(at: 0.002, queued: 0.001, command: nil)
        effects.end(at: 0.003)
        effects.begin(at: 0.004, queued: 0.002, command: 0)
        let first = effects.take(at: 0.009)
        precondition(first.commands == 2 && first.loads == 1 && first.plays == 1)
        precondition(abs(first.busy - 0.006) < 1e-9 && abs(first.maxDelay - 0.002) < 1e-9)
        effects.submitted(at: 0.012)
        effects.end(at: 0.013)
        let second = effects.take(at: 0.015)
        precondition(second.commands == 0 && second.maxDelay == 0 && abs(second.busy - 0.004) < 1e-9)
        precondition(first.scheduled == 0 && second.scheduled == 1 && abs(second.maxSchedule - 0.010) < 1e-9)
        effects.submitted(at: 0.015)
        precondition(effects.take(at: 0.016).busy == 0)
        effects.begin(at: 0.070, queued: 0.017, command: 0)
        effects.end(at: 0.071)
        effects.begin(at: 0.072, queued: 0.018, command: 0)
        effects.submitted(at: 0.078)
        effects.end(at: 0.079)
        let delay = effects.take(at: 0.080)
        precondition(delay.plays == 2 && delay.scheduled == 1 && delay.late == 1)
        effects.begin(at: 0.081, queued: 0.080, command: 1)
        precondition(abs(effects.take(at: 0.092).stopping - 0.011) < 1e-9)
        effects.end(at: 0.095)
        effects.begin(at: 0.096, queued: 0.095, command: 4)
        effects.end(at: 0.100)
        effects.begin(at: 0.101, queued: 0.100, command: 2)
        effects.end(at: 0.102)
        let stops = effects.take(at: 0.103)
        precondition(abs(stops.stopping - 0.007) < 1e-9 && abs(stops.busy - 0.008) < 1e-9)
        var paths = FramePaths()
        paths.observe(FramePath(stats: 0.0001, ui: 0.0006, errorCheck: 0.0003),
            gap: 0.015, previous: 12, sequence: 12, completedInterval: nil)
        paths.observe(FramePath(missedDrawables: 1, copy: 0.002), gap: 0.014,
            previous: 12, sequence: 13, completedInterval: nil)
        var activity = MainLoopInterval()
        activity.effects = first
        activity.effects.add(second)
        activity.afterWaiting(0.001)
        activity.beforeWaiting(0.003)
        activity.afterWaiting(0.013)
        activity.beforeWaiting(0.016)
        activity.afterWaiting(0.051)
        activity.cpu = 0.006
        activity.turns = 3
        activity.layouts = 1
        activity.layout = 0.002
        paths.observe(FramePath(main: activity, wait: 0.004, gpu: 0.002), gap: 0.060,
            previous: 12, sequence: 16, completedInterval: 0.096)
        paths.observe(FramePath(upload: 0.003), gap: 0.013,
            previous: 16, sequence: 17, completedInterval: 0.016)
        let report = paths.summary.split(separator: "\n")
        precondition(report.count == 4 && report[0].hasPrefix("FrameStages callbacks=4 missing=1 outsideUs=102000"))
        precondition(report[1].hasPrefix("FramePeak from=12 to=16 intervalUs=96000 callbacks=3 missing=1 outsideUs=89000"))
        precondition(report[1].hasSuffix("maxGapUs=60000 statsUs=100 uiUs=600 errorCheckUs=300 copyUs=2000 uploadUs=0 drawableUs=0 encodeUs=0 waitUs=4000 gpuUs=2000"))
        let counters = "turns=3 wakes=2 sleepUs=45000 maxSleepUs=35000 mainCpuUs=6000 layouts=1 layoutUs=2000"
            + " fxCommands=2 fxPlays=1 fxLoads=1 fxBusyUs=10000 fxMaxDelayUs=2000"
            + " fxScheduled=1 fxLate=0 fxScheduleUs=10000"
            + " fxLoadUs=1000 fxPlayUs=9000 fxStopUs=0"
        precondition(report[2] == "FrameLoop " + counters)
        precondition(report[3] == "FrameGap from=12 to=16 gapUs=60000 " + counters)
        paths.observe(FramePath(), gap: 0.130, previous: 17, sequence: 21, completedInterval: 0.130)
        precondition(paths.summary.contains("from=17 to=21 intervalUs=130000 callbacks=1 missing=0"))
        precondition(!FramePaths().summary.contains("FramePeak"))
        var repeated = FramePaths()
        repeated.observe(FramePath(), gap: 0.050, previous: 23, sequence: 23, completedInterval: nil)
        precondition(!repeated.summary.contains("FrameGap"))
        repeated.observe(FramePath(), gap: 0.073, previous: 23, sequence: 23, completedInterval: nil)
        precondition(repeated.summary.contains("FrameGap from=23 to=23 gapUs=73000 turns=0 wakes=0"))
        print("Frame path PASS. Polls, retry, sequence jumps, main loop waits, slow gaps and reset.")
    }
}
