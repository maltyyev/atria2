/// No estimate may span a charger connection, unavailable reading or suspended app.
@main enum BatteryRunChecks {
    static func main() {
        var run = BatteryRun()
        precondition(run.sample(at: 0, level: -1, unplugged: true) == "segment=0")
        precondition(run.sample(at: 1, level: 0.8, unplugged: true).contains("segment=1 unpluggedMs=0"))
        let halfHour = run.sample(at: 1801, level: 0.75, unplugged: true)
        precondition(halfHour.contains("unpluggedMs=1800000") && halfHour.contains("dropPp=5.0"))
        precondition(run.sample(at: 1802, level: 0.75, unplugged: false) == "segment=0")
        precondition(run.sample(at: 1900, level: 0.9, unplugged: true).contains("segment=2 unpluggedMs=0"))
        run.suspend()
        precondition(run.sample(at: 2500, level: 0.85, unplugged: true).contains("segment=3 unpluggedMs=0"))
        precondition(run.sample(at: 2510, level: 0.86, unplugged: true).contains("dropPp=-1.0"))
        precondition(run.sample(at: 2520, level: -1, unplugged: true) == "segment=0")
        precondition(run.sample(at: 2530, level: 0.8, unplugged: true).contains("segment=4 unpluggedMs=0"))
        print("BatteryRun checks passed")
    }
}
