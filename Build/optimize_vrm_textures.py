"""Create a startup-friendly copy of a VRM/GLB by downscaling oversized textures.

The shipped avatar uses an 8192x8192 PNG (54 MB, 256 MB decoded). Unity's splash stays up
while that texture is decoded on the main thread, and the pet process commits 1 GB+ before
settling. The character is drawn at ~259x368 px, so 2048 is far more than enough.

Usage:
    python Build/optimize_vrm_textures.py "path/to/model.vrm" [output.vrm] [--max 2048]

The default output is "<input>.opt.vrm". The original file is never modified. VRMLoader
automatically prefers <selected>.vrm.opt.vrm when it is newer than the source file.
Requires Pillow (already available in this workspace).
"""
import argparse
import io
import json
import os
import struct
import sys

from PIL import Image


def read_glb(path):
    with open(path, "rb") as f:
        header = f.read(12)
        if len(header) != 12:
            raise ValueError("not a GLB file")
        magic, version, total = struct.unpack("<4sII", header)
        if magic != b"glTF" or version != 2:
            raise ValueError("unsupported GLB version")
        chunks = []
        while f.tell() < total:
            chunk_header = f.read(8)
            if len(chunk_header) != 8:
                raise ValueError("truncated GLB chunk header")
            length, ctype = struct.unpack("<I4s", chunk_header)
            data = f.read(length)
            if len(data) != length:
                raise ValueError("truncated GLB chunk")
            chunks.append((ctype, data))
    return chunks


def write_glb(path, gltf, bin_data):
    gltf["buffers"][0]["byteLength"] = len(bin_data)
    js = json.dumps(gltf, ensure_ascii=False, separators=(",", ":")).encode("utf-8")
    js += b" " * ((-len(js)) % 4)
    bin_data += b"\x00" * ((-len(bin_data)) % 4)
    total = 12 + 8 + len(js) + 8 + len(bin_data)
    with open(path, "wb") as f:
        f.write(struct.pack("<4sII", b"glTF", 2, total))
        f.write(struct.pack("<I4s", len(js), b"JSON"))
        f.write(js)
        f.write(struct.pack("<I4s", len(bin_data), b"BIN\x00"))
        f.write(bin_data)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("input", help="source .vrm/.glb")
    ap.add_argument("output", nargs="?", help="defaults to <input>.opt.vrm")
    ap.add_argument("--max", type=int, default=2048, help="max texture edge (default 2048)")
    ap.add_argument("--quality", type=int, default=90, help="JPEG quality for opaque textures")
    args = ap.parse_args()

    src = os.path.abspath(args.input)
    dst = os.path.abspath(args.output) if args.output else src + ".opt.vrm"
    if not os.path.isfile(src):
        print("input not found:", src)
        return 1

    chunks = read_glb(src)
    if len(chunks) != 2 or chunks[0][0] != b"JSON" or chunks[1][0] != b"BIN\x00":
        raise ValueError("expected a GLB with exactly JSON + BIN chunks")
    gltf = json.loads(chunks[0][1].decode("utf-8").rstrip(" \x00"))
    binary = bytearray(chunks[1][1])

    views = gltf.get("bufferViews", [])
    spans = sorted((v.get("byteOffset", 0), v.get("byteOffset", 0) + v["byteLength"], i)
                   for i, v in enumerate(views))
    for a, b in zip(spans, spans[1:]):
        if b[0] < a[1]:
            raise ValueError("overlapping bufferViews are not supported by this optimizer")

    replacements = {}
    changed = []
    for img in gltf.get("images", []):
        vi = img.get("bufferView")
        if vi is None:
            continue
        view = views[vi]
        if view.get("buffer", 0) != 0:
            raise ValueError("image in a non-default buffer is unsupported")
        off = view.get("byteOffset", 0)
        raw = bytes(binary[off:off + view["byteLength"]])
        im = Image.open(io.BytesIO(raw))
        im.load()
        longest = max(im.size)
        if longest <= args.max:
            continue
        scale = args.max / float(longest)
        new_size = (max(1, round(im.width * scale)), max(1, round(im.height * scale)))
        im = im.resize(new_size, Image.LANCZOS)
        buf = io.BytesIO()
        if "A" in im.getbands():
            im.save(buf, format="PNG", optimize=True)
            img["mimeType"] = "image/png"
        else:
            im.save(buf, format="JPEG", quality=args.quality, optimize=True)
            img["mimeType"] = "image/jpeg"
        replacements[vi] = buf.getvalue()
        changed.append((img.get("name"), (im.width, im.height), longest, len(raw), len(buf.getvalue())))

    if not replacements:
        print("no texture exceeds", args.max, "px; nothing to do")
        return 0

    rebuilt = bytearray()
    for i, view in enumerate(views):
        off = view.get("byteOffset", 0)
        data = replacements.get(i, bytes(binary[off:off + view["byteLength"]]))
        rebuilt.extend(b"\x00" * ((-len(rebuilt)) % 4))
        view["byteOffset"] = len(rebuilt)
        view["byteLength"] = len(data)
        rebuilt.extend(data)

    write_glb(dst, gltf, rebuilt)
    for name, size, old, before, after in changed:
        print("resized %-24s %d -> %d  %d B -> %d B" % (str(name)[:24], old, max(size), before, after))
    print("written:", dst, os.path.getsize(src), "->", os.path.getsize(dst), "bytes")
    return 0


if __name__ == "__main__":
    sys.exit(main())
