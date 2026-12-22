"""Inspect image sizes embedded in a VRM/GLB file (read only)."""
import json
import struct
import sys
from PIL import Image

def parse(path):
    with open(path, "rb") as f:
        blob = f.read()
    magic, version, length = struct.unpack_from("<III", blob, 0)
    assert magic == 0x46546C67, "not a GLB"
    pos = 12
    js = None
    bin_chunk = None
    while pos + 8 <= length:
        chunk_len, chunk_type = struct.unpack_from("<II", buffer=blob, offset=pos)
        if chunk_type == 0x4E4F534A:  # JSON
            js = json.loads(blob[pos + 8:pos + 8 + chunk_len].decode("utf-8"))
        elif chunk_type == 0x004E4942:  # BIN
            bin_start, bin_len = pos + 8, chunk_len
        pos += 8 + chunk_len
    print("file:", path, "glb bytes:", len(blob))
    print("images:", len(js.get("images", [])), "textures:", len(js.get("textures", [])))
    total = 0
    for i, img in enumerate(js.get("images", [])):
        bv = js["bufferViews"][img["bufferView"]]
        off = bin_start + bv.get("byteOffset", 0)
        data = blob[off:off + bv["byteLength"]]
        try:
            from io import BytesIO
            with Image.open(BytesIO(data)) as im:
                print(" ", i, img.get("name", ""), im.size, im.mode, img.get("mimeType"), len(data))
                total += im.size[0] * im.size[1] * 4
        except Exception as e:
            print(" ", i, img.get("name", ""), "decode error:", e)
    print("approx decoded RGBA bytes:", total)

if __name__ == "__main__":
    import sys
    parse(sys.argv[1])
