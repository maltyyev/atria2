#if ATRIA_FRAME_STATS
/// One uninterrupted foreground discharge. Keep the raw change, even when iOS revises it upward.
struct BatteryRun {
    private var initial: (time: Double, level: Float)?
    private var segment = 0

    mutating func sample(at time: Double, level: Float, unplugged: Bool) -> String {
        guard unplugged, (0...1).contains(level) else {
            initial = nil
            return "segment=0"
        }
        if initial == nil {
            initial = (time, level)
            segment += 1
        }
        guard let initial else { return "segment=0" }
        let change = (initial.level - level) * 100
        return "segment=\(segment) unpluggedMs=\(Int((time - initial.time) * 1000))"
            + " startPct=\(initial.level * 100) dropPp=\((change * 100).rounded() / 100)"
    }

    mutating func suspend() { initial = nil }
}
#endif
