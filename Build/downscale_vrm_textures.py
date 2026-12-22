"""Downscale texture images inside a VRM/GLB to a maximum edge length.

The default avatar ships with a single 2048x2048 JPEG. Unpacked to RGBA32 that is 16 MB
of Unity native memory for a character that occupies ~300 px on screen. Rewriting the
embedded image to 1024x1024 keeps the same UVs/materials and cuts it to ~4 MB.

Usage:
    python downscale_vrm_textures.py <input.vrm> <output.vrm> [max_edge=1024] [jpeg_quality=90]
"""
import json
import struct
import sys
from io import BytesIO

from PIL import Image

GLB_MAGIC = 0x46546C67
JSON_CHUNK = 0x4E4F534A
BIN_CHUNK = 0x004E4942


def read_glb(path):
    with open(path, "rb") as f:
        blob = f.read()
    magic, version, declared = struct.unpack_from("<III", blob, 0)
    if magic != GLB_MAGIC:
        raise ValueError("not a GLB file")
    pos = 12
    js = None
    binary = None
    while pos + 8 <= declared:
        size, kind = struct.unpack_from("<II", blob, pos)
        payload = blob[pos + 8:pos + 8 + size]
        if kind == JSON_CHUNK:
            js = json.loads(payload.decode("utf-8"))
        elif kind == BIN_CHUNK:
            binary = payload
        pos += 8 + size
    if js is None or binary is None:
        raise ValueError("GLB is missing JSON or BIN chunk")
    return js, binary


def write_glb(path, js, binary):
    json_bytes = json.dumps(js, separators=(",", ":"), ensure_ascii=False).encode("utf-8")
    json_bytes += b" " * ((-len(json_bytes)) % 4)
    bin_bytes = binary + b"\x00" * ((-len(binary)) % 4)
    total = 12 + 8 + len(json_bytes) + 8 + len(bin_bytes)
    with open(path, "wb") as f:
        f.write(struct.pack("<III", GLB_MAGIC, 2, total))
        f.write(struct.pack("<II", len(json_bytes), JSON_CHUNK))
        f.write(json_bytes)
        f.write(struct.pack("<II", len(bin_bytes), BIN_CHUNK))
        f.write(bin_bytes)


def downscale(js, binary, max_edge, quality):
    views = js.get("bufferViews", [])
    replacements = {}
    changed = []

    for index, image in enumerate(js.get("images", [])):
        bv_index = image.get("bufferView")
        if bv_index is None:
            continue  # external URI, nothing embedded to rewrite
        view = views[bv_index]
        start = view.get("byteOffset", 0)
        raw = binary[start:start + view["byteLength"]]
        with Image.open(BytesIO(raw)) as src:
            width, height = src.size
            if max(width, height) <= max_edge:
                continue
            ratio = max_edge / float(max(width, height))
            new_size = (max(1, round(width * ratio)), max(1, round(height * ratio)))
            dst = src.convert("RGB").resize(new_size, Image.Resampling.LANCZOS)
            out = BytesIO()
            dst.save(out, format="JPEG", quality=quality, optimize=True, subsampling=0)
            new_raw = out.getvalue()

        mime = image.get("mimeType", "")
        if mime and mime != "image/jpeg":
            raise ValueError("image %d has mimeType %s; refusing to change its format" % (index, mime))
        image["mimeType"] = "image/jpeg"
        replacements[bv_index] = new_raw
        changed.append((index, (width, height), new_size, len(raw), len(new_raw)))

    if not changed:
        return []

    # Rebuild the BIN chunk, preserving every other bufferView byte-for-byte. Offsets are
    # recomputed and 4-byte aligned, which is what the glTF spec requires for accessors.
    rebuilt = bytearray()
    for index, view in enumerate(views):
        while len(rebuilt) % 4:
            rebuilt.append(0)
        start = view.get("byteOffset", 0)
        data = replacements.get(index, binary[start:start + view["byteLength"]])
        view["byteOffset"] = len(rebuilt)
        view["byteLength"] = len(data)
        rebuilt.extend(data)

    # Some exporters place tail padding or data not referenced by a bufferView. Keep it only
    # when it is past the last view; the default VRM's texture is the final view so this is
    # normally empty.
    if views:
        last_end = views[-1]["byteOffset"] + views[-1]["byteLength"]
        if last_end < len(binary):
            tail = binary[last_end:]
            while len(rebuilt) % 4:
                rebuilt.append(0)
            view_tail = len(rebuilt)
            rebuilt.extend(tail)
            js.setdefault("buffers", [{}])[0]["byteLength"] = len(rebuilt)
            js.setdefault("bufferViews", []).append(
                {"buffer": 0, "byteOffset": view_tail, "byteLength": len(tail)})

    if js.get("buffers"):
        js["buffers"][0]["byteLength"] = len(rebuilt)
    return changed, bytes(rebuilt)


def main():
    if len(sys.argv) < 3:
        print(__doc__)
        return 2
    src, dst = sys.argv[1], sys.argv[2]
    max_edge = int(sys.argv[3]) if len(sys.argv) > 3 else 1024
    quality = int(sys.argv[4]) if len(sys.argv) > 4 else 90
    js, binary = read_glb(src)
    result = downscale(js, binary, max_edge, quality)
    if not result:
        print("no image exceeded %d px; output left untouched" % max_edge)
        return 0
    changed, new_binary = result
    for index, old, new, before, after in changed:
        print("image %d: %s -> %s, JPEG %d -> %d bytes" % (index, old, new, before, after))
    write_glb(dst, js, new_binary)
    print("wrote", dst, "- GLB shrank from", len(open(src, "rb").read()), "to", len(open(dst, "rb").read()), "bytes")
    return 0


if __name__ == "__main__":
    sys.exit(main())
