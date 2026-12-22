"""Replace the built player's icon resources with the reference exe's, byte for byte.

Unity re-encodes the imported PNG: the shape matches but the pixel-art is resampled,
so it is not byte-identical to the reference. Both executables have the same icon
resource layout (9 RT_ICON entries + the RT_GROUP_ICON, same RVAs and sizes), so
overwriting those byte ranges in place gives a perfect match without changing the
PE structure. Run once after every build.

Note: ResourceDataEntry.OffsetToData is an RVA, NOT a file offset. Use
PE.get_offset_from_rva() before seeking/writing.
"""
import sys
import pefile

REF = r"E:/projects/InsideOut/InsideOut Beta1.4/InsideOut.exe"


def icon_resources(path):
    pe = pefile.PE(path)
    m = {}
    for e in pe.DIRECTORY_ENTRY_RESOURCE.entries:
        if e.id not in (3, 14) or not hasattr(e, "directory"):
            continue
        for lang in e.directory.entries:
            if not hasattr(lang, "directory"):
                continue
            for item in lang.directory.entries:
                if hasattr(item, "data"):
                    key = (e.id, lang.id, item.id)
                    rva = item.data.struct.OffsetToData
                    size = item.data.struct.Size
                    m[key] = (rva, size, pe.get_offset_from_rva(rva))
    return m


def main(target):
    ref_pe = pefile.PE(REF)
    ref_bytes = open(REF, "rb").read()
    src = icon_resources(REF)
    dst_pe = pefile.PE(target)
    dst = icon_resources(target)

    missing = [k for k in src if k not in dst]
    if missing:
        print("icon layout mismatch, missing:", missing)
        return 1

    data = bytearray(open(target, "rb").read())
    changed = 0
    for key, (rva, size, foff) in src.items():
        drva, dsize, dfoff = dst[key]
        if rva != drva or size != dsize:
            print("layout mismatch at", key, (rva, size), (drva, dsize))
            return 1
        raw = ref_bytes[foff:foff + size]
        if bytes(data[dfoff:dfoff + dsize]) != raw:
            data[dfoff:dfoff + dsize] = raw
            changed += 1
    if changed:
        with open(target, "r+b") as f:
            for key, (rva, size, foff) in src.items():
                dfoff = dst[key][2]
                f.seek(dfoff)
                f.write(ref_bytes[foff:foff + size])
    print("icon applied: %d/%d resources overwritten -> %s" % (changed, len(src), target))
    return 0


if __name__ == "__main__":
    target = sys.argv[1] if len(sys.argv) > 1 else "Build/StarryDeskPet.exe"
    sys.exit(main(target))
