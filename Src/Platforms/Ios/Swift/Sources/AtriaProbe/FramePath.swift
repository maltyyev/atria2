#if ATRIA_FRAME_STATS
/// Wall time in seconds. GPU execution overlaps submission and waiting.
struct FramePath {
    var callbacks = 0, missedDrawables = 0
    var outside = 0.0, longestGap = 0.0, input = 0.0, copy = 0.0, upload = 0.0
    var drawable = 0.0, encode = 0.0, wait = 0.0, gpu = 0.0

    /// Include callbacks that found the previous sequence or could not present a drawable.
    mutating func add(_ draw: FramePath, gap: Double) {
        callbacks += 1
        missedDrawables += draw.missedDrawables
        outside += gap
        longestGap = max(longestGap, gap)
        input += draw.input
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
            + " inputUs=\(us(input)) copyUs=\(us(copy)) uploadUs=\(us(upload)) drawableUs=\(us(drawable))"
            + " encodeUs=\(us(encode)) waitUs=\(us(wait)) gpuUs=\(us(gpu))"
    }
}

/// Keep a bounded summary for a window and the full interval ending at its slowest fresh frame.
struct FramePaths {
    private var window = FramePath(), pending = FramePath(), peak = FramePath()
    private var longest = 0.0
    private var from: Int32 = 0, to: Int32 = 0

    mutating func observe(_ draw: FramePath, gap: Double, previous: Int32, sequence: Int32, completedInterval: Double?) {
        window.add(draw, gap: gap)
        pending.add(draw, gap: gap)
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
        return text
    }
}
#endif
