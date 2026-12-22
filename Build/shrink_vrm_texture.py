"""Shrink the embedded albedo of a GLB/VRM in place.

The pet model ships one 8192x8192 RGB image, which Unity imports as an
uncompressed RGBA32 texture (268 MB in the build, no mips). The character is
never drawn larger than ~800 px on screen, so downscaling the source image is
visually lossless at desk-pet scale and removes a quarter of a gigabyte from
the package and from VRAM.

The image lives inside the GLB BIN chunk, so the chunk has to be rebuilt:
bufferView offsets are recomputed for every view (order preserved, so all
accessor indices stay valid) and the JSON chunk is re-serialised.
"""

import io
import json
import struct
import sys

from PIL import Image

JSON_CHUNK = 0x4E4F534A
BIN_CHUNK = 0x004E4942
GLB_MAGIC = 0x46546C67


def read_glb(path):
    with open(path, "rb") as f:
        data = f.read()

    magic, version, total = struct.unpack_from("<III", data, 0)
    if magic != GLB_MAGIC:
        raise SystemExit(f"{path}: not a GLB (magic={magic:#x})")

    offset = 12
    json_bytes = None
    bin_bytes = b""
    while offset < total:
        length, ctype = struct.unpack_from("<II", data, offset)
        offset += 8
        payload = data[offset:offset + length]
        offset += length
        if ctype == JSON_CHUNK:
            json_bytes = payload
        elif ctype == BIN_CHUNK:
            bin_bytes = payload

    if json_bytes is None:
        raise SystemExit(f"{path}: missing JSON chunk")
    return json.loads(json_bytes.decode("utf-8")), bin_bytes


def write_glb(path, doc, bin_bytes):
    js = json.dumps(doc, separators=(",", ":")).encode("utf-8")
    js += b" " * ((4 - len(js) % 4) % 4)
    bin_bytes += b"\0" * ((4 - len(bin_bytes) % 4) % 4)

    total = 12 + 8 + len(js) + 8 + len(bin_bytes)
    with open(path, "wb") as f:
        f.write(struct.pack("<III", GLB_MAGIC, 2, total))
        f.write(struct.pack("<II", len(js), JSON_CHUNK))
        f.write(js)
        f.write(struct.pack("<II", len(bin_bytes), BIN_CHUNK))
        f.write(bin_bytes)


def shrink(path, size, quality):
    doc, bin_bytes = read_glb(path)

    if len(doc.get("buffers", [])) != 1:
        raise SystemExit(f"{path}: expecting exactly one buffer")

    # Pull every bufferView out of the single buffer in its original order.
    views = []
    for bv in doc["bufferViews"]:
        start = bv.get("byteOffset", 0)
        views.append(bytearray(bin_bytes[start:start + bv["byteLength"]]))

    images = doc.get("images", [])
    if not images:
        raise SystemExit(f"{path}: no images")

    for index, image in enumerate(images):
        if "bufferView" not in image:
            continue
        view_index = image["bufferView"]
        original = bytes(views[view_index])
        if len(original) < 512 * 1024:
            print(f"  image[{index}] already small ({len(original) / 1048576:.2f} MB), skipped")
            continue

        img = Image.open(io.BytesIO(original))
        had_alpha = img.mode in ("RGBA", "LA") and _alpha_used(img)
        before = len(original)

        if had_alpha:
            small = img.resize((size, size), Image.LANCZOS)
            buf = io.BytesIO()
            small.save(buf, "PNG", optimize=True)
            image["mimeType"] = "image/png"
        else:
            small = img.convert("RGB").resize((size, size), Image.LANCZOS)
            buf = io.BytesIO()
            small.save(buf, "JPEG", quality=quality, subsampling=0, optimize=True)
            image["mimeType"] = "image/jpeg"

        views[view_index] = bytearray(buf.getvalue())
        print(f"  image[{index}] {img.size} -> {small.size} "
              f"{before / 1048576:.1f} MB -> {len(views[view_index]) / 1048576:.2f} MB"
              f" ({'png+alpha' if had_alpha else 'jpeg'})")

    # Rebuild the BIN chunk, keeping every view 4-byte aligned and in order.
    out = bytearray()
    for i, bv in enumerate(doc["bufferViews"]):
        while len(out) % 4:
            out.append(0)
        bv["byteOffset"] = len(out)
        bv["byteLength"] = len(views[i])
        out += views[i]
    doc["buffers"][0]["byteLength"] = len(out)

    write_glb(path, doc, bytes(out))


def _alpha_used(img):
    alpha = img.convert("RGBA").getchannel("A")
    low, high = alpha.getextrema()
    return low < 250


if __name__ == "__main__":
    target_size = int(sys.argv[1]) if len(sys.argv) > 1 else 2048
    quality = int(sys.argv[2]) if len(sys.argv) > 2 else 95
    for target in sys.argv[3:]:
        print(f"{target} @ {target_size}px")
        shrink(target, target_size, quality)
