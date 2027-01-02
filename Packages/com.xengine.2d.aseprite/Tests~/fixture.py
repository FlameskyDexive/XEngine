"""Small RGBA Aseprite documents for import and reimport tests. No I/O."""

from struct import pack, pack_into


def aseprite_bytes(tagged=True, first_ms=70):
    """Return four frames including one empty cel and three different tag directions."""
    tags = [
        ("Idle", 0, 2, 2, 0),  # Ping-pong loop 0, 1, 2, 1
        ("Run", 1, 3, 1, 1),   # Reverse once 3, 2, 1
        ("Jump", 1, 3, 3, 2),  # Reverse ping-pong twice 3, 2, 1, 2, 3
    ]
    return _document(2, (first_ms, 140, 60, 210), tags if tagged else [])


def long_aseprite_bytes():
    """150 frames of 128x128, with asymmetric colors to test row and texture orientation."""
    return _document(128, (50,) * 150, [("Walk", 0, 149, 0, 0)])


def _document(size, durations, tags):
    def string(value):
        data = value.encode("utf-8")
        return pack("<H", len(data)) + data

    def chunk(kind, data):
        return pack("<IH", len(data) + 6, kind) + data

    layer = chunk(0x2004, pack("<6HB3x", 1, 0, 0, 0, 0, 0, 255) + string("Hero"))
    data = bytearray(128)
    for frame, ms in enumerate(durations):
        chunks = []
        if frame == 0:
            chunks.append(layer)
            if tags:
                payload = pack("<H8x", len(tags))
                for name, start, end, direction, repeat in tags:
                    payload += pack("<HHBH10x", start, end, direction, repeat) + string(name)
                chunks.append(chunk(0x2018, payload))
        if frame != 1:
            if size == 2:
                pixels = bytes((40 * frame, 35, 100, 255)) * 4
            else:
                pixels = b"".join(bytes((frame, y, 100, 255)) * size for y in range(size))
            chunks.append(chunk(0x2005, pack("<HhhBHh5xHH", 0, 0, 0, 255, 0, 0, size, size) + pixels))
        body = b"".join(chunks)
        data += pack("<IHHH2xI", len(body) + 16, 0xF1FA, len(chunks), ms, len(chunks)) + body

    pack_into("<I5HIH", data, 0, len(data), 0xA5E0, len(durations), size, size, 32, 1, durations[0])
    pack_into("<BB", data, 34, 1, 1)
    return bytes(data)
