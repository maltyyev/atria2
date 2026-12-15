/// Simulate repeated polls, a missing drawable and a slow callback without a GPU.
@main enum FramePathChecks {
    static func main() {
        var paths = FramePaths()
        paths.observe(FramePath(input: 0.001), gap: 0.015, previous: 12, sequence: 12, completedInterval: nil)
        paths.observe(FramePath(missedDrawables: 1, copy: 0.002), gap: 0.014,
            previous: 12, sequence: 13, completedInterval: nil)
        paths.observe(FramePath(wait: 0.004, gpu: 0.002), gap: 0.060,
            previous: 12, sequence: 16, completedInterval: 0.096)
        paths.observe(FramePath(upload: 0.003), gap: 0.013,
            previous: 16, sequence: 17, completedInterval: 0.016)
        let report = paths.summary.split(separator: "\n")
        precondition(report.count == 2 && report[0].hasPrefix("FrameStages callbacks=4 missing=1 outsideUs=102000"))
        precondition(report[1].hasPrefix("FramePeak from=12 to=16 intervalUs=96000 callbacks=3 missing=1 outsideUs=89000"))
        precondition(report[1].hasSuffix("maxGapUs=60000 inputUs=1000 copyUs=2000 uploadUs=0 drawableUs=0 encodeUs=0 waitUs=4000 gpuUs=2000"))
        paths.observe(FramePath(), gap: 0.130, previous: 17, sequence: 21, completedInterval: 0.130)
        precondition(paths.summary.contains("from=17 to=21 intervalUs=130000 callbacks=1 missing=0"))
        precondition(!FramePaths().summary.contains("FramePeak"))
        print("Frame path PASS: repeated polls, retry, sequence jumps, overlapping GPU time and peak reset.")
    }
}
