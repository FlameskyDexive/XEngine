"""Minimal RGB PSD version 1, raw planes, Photoshop layer IDs and group sections. No I/O."""

from struct import pack


def psd_bytes(renamed=False):
    """Move Body into Art, rename it to Cloth and introduce a different Body for the second import."""
    def block(payload):
        return pack(">I", len(payload)) + payload

    layers = [("NoId", 0, 0), ("Body", 43, 0)]
    if renamed:
        # Records are stored bottom to top. Section divider and group wrap Cloth.
        layers = [("Body", 54, 0), ("End", 0, 3), ("Cloth", 43, 0), ("Art", 60, 1), ("NoId", 0, 0)]

    records = bytearray(pack(">h", len(layers)))
    pixels = bytearray()
    for name, layer_id, section in layers:
        pascal = bytes([len(name)]) + name.encode("ascii")
        extra = bytes(8) + pascal + bytes(-len(pascal) % 4)
        if layer_id:
            extra += b"8BIMlyid" + block(pack(">I", layer_id))
        if section:
            extra += b"8BIMlsct" + block(pack(">I", section))
        records += pack(">4iH", 0, 0, 2, 2, 4)
        for channel, value in ((0, layer_id), (1, 22), (2, 36), (-1, 255)):
            records += pack(">hI", channel, 6)
            pixels += bytes(2) + bytes([value]) * 4
        records += b"8BIMnorm" + bytes((255, 0, 0, 0)) + block(extra)

    header = b"8BPS" + pack(">H6xHIIHH", 1, 3, 2, 2, 8, 3)
    layer_info = block(records + pixels) + bytes(4)
    composite = bytes(2) + bytes([43]) * 4 + bytes([22]) * 4 + bytes([36]) * 4
    return header + bytes(8) + block(layer_info) + composite
