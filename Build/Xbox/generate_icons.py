"""Create the small package logos without a raster-image dependency."""

import binascii
import pathlib
import struct
import sys
import zlib

PATTERN = ("0011100", "0110110", "1100011", "1100011", "1111111", "1100011", "1100011")
BACKGROUND = (23, 38, 63)
FOREGROUND = (246, 248, 255)


def chunk(name: bytes, data: bytes) -> bytes:
    payload = name + data
    return struct.pack(">I", len(data)) + payload + struct.pack(">I", binascii.crc32(payload) & 0xFFFFFFFF)


def write_logo(path: pathlib.Path, size: int) -> None:
    cell = size // len(PATTERN)
    left = (size - cell * len(PATTERN[0])) // 2
    top = (size - cell * len(PATTERN)) // 2
    rows = bytearray()
    for y in range(size):
        rows.append(0)
        for x in range(size):
            row, column = (y - top) // cell, (x - left) // cell
            color = FOREGROUND if 0 <= row < len(PATTERN) and 0 <= column < len(PATTERN[0]) and PATTERN[row][column] == "1" else BACKGROUND
            rows.extend(color)

    header = struct.pack(">IIBBBBB", size, size, 8, 2, 0, 0, 0)
    image = b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", header) + chunk(b"IDAT", zlib.compress(rows, 9)) + chunk(b"IEND", b"")
    path.write_bytes(image)


def main() -> int:
    assets = pathlib.Path(sys.argv[1])
    assets.mkdir(parents=True, exist_ok=True)
    for name, size in (("Square150x150Logo.png", 150), ("Square44x44Logo.png", 44), ("StoreLogo.png", 50)):
        write_logo(assets / name, size)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
