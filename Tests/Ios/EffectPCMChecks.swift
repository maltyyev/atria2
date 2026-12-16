/// Exercise signed little-endian PCM, unsigned bytes and stereo separation without audio hardware.
@main enum EffectPCMChecks {
    static func main() {
        for bits in [8, 16, 24, 32] {
            let width = bits / 8
            let zero = [UInt8](repeating: 0, count: width)
            let quarter = [UInt8](repeating: 0, count: width - 1) + [64]
            let half = [UInt8](repeating: 0, count: width - 1) + [128]
            let high = [UInt8](repeating: 255, count: width - 1) + [127]
            let bytes: [UInt8] = bits == 8 ? [0, 192, 128, 255, 129, 127] :
                half + quarter + zero + high + [1] + zero.dropLast() + [UInt8](repeating: 255, count: width)
            var left = [Float](repeating: 0, count: 3)
            var right = left
            left.withUnsafeMutableBufferPointer { l in
                right.withUnsafeMutableBufferPointer { r in
                    bytes.withUnsafeBytes { raw in
                        EffectPCM.unpack(raw, bits: bits, channels: 2, output: [l.baseAddress!, r.baseAddress!])
                    }
                }
            }
            let unit = 1 / Float(1 << (bits - 1))
            precondition(left == [-1, 0, unit])
            precondition(right == [0.5, 1 - unit, -unit])
            var mono = [Float](repeating: 0, count: 6)
            mono.withUnsafeMutableBufferPointer { m in
                bytes.withUnsafeBytes { raw in
                    EffectPCM.unpack(raw, bits: bits, channels: 1, output: [m.baseAddress!])
                }
            }
            precondition(mono == [-1, 0.5, 0, 1 - unit, unit, -unit])
        }
        print("Effect PCM PASS. Mono, stereo, silence, signed extrema and low bits at 8/16/24/32 bits.")
    }
}
