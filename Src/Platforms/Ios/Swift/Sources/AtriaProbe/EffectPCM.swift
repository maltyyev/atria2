/// Convert validated little-endian integer WAV samples to planar, normalized floats.
enum EffectPCM {
    static func unpack(_ raw: UnsafeRawBufferPointer, bits: Int, channels: Int,
                       output: UnsafePointer<UnsafeMutablePointer<Float>>) {
        let width = bits / 8
        let stride = width * channels
        for c in 0..<channels {
            let samples = output[c]
            var offset = c * width
            for frame in 0..<(raw.count / stride) {
                if width == 1 {
                    samples[frame] = Float(Int(raw[offset]) - 128) / 128
                } else {
                    var value = Int32(Int8(bitPattern: raw[offset + width - 1]))
                    for byte in (0..<(width - 1)).reversed() {
                        value = (value << 8) | Int32(raw[offset + byte])
                    }
                    samples[frame] = Float(value) / Float(1 << (bits - 1))
                }
                offset += stride
            }
        }
    }
}
