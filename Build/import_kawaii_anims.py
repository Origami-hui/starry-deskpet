# -*- coding: utf-8 -*-
"""Unpack KAWAII ANIMATIONS 100 (v1.10.3) unitypackage FBX + meta into
Assets/Pet/Animations/IMPORT_ANIM/KAWAII_ANIMATIONS_100/, preserving the
author's sub-folder classification and Humanoid .meta files."""
import tarfile, os, collections, sys

SRC_DIR = os.path.join('E:/baidupan', [x for x in os.listdir('E:/baidupan') if x.startswith('Ani_0047')][0])
PKG = os.path.join(SRC_DIR, 'KAWAII ANIMATIONS 100 v1.10.3.unitypackage')
PROJ = 'E:/projects/Starry Desk Pet'
DEST_ROOT = os.path.join(PROJ, 'Assets/Pet/Animations/IMPORT_ANIM/KAWAII_ANIMATIONS_100')
# Prefix in the package to strip, keeping only the classification sub-folders.
STRIP = 'Assets/KAWAII_ANIMATIOMS_100/Assets/Animations/'

t = tarfile.open(PKG, 'r:gz')
members = t.getmembers()
# group files by their tar directory (= one asset GUID folder)
dirs = collections.defaultdict(dict)
for m in members:
    if m.isfile() and '/' in m.name:
        d, n = os.path.split(m.name)
        dirs[d][n] = m

fbx_written = 0
meta_written = 0
subfolders = collections.Counter()
skipped = []
for d, files in dirs.items():
    if 'pathname' not in files or 'asset' not in files:
        continue
    pth = t.extractfile(files['pathname']).read().decode('utf-8', 'replace').split('\n')[0].strip()
    if not pth.lower().endswith('.fbx'):
        continue
    rel = pth[len(STRIP):] if pth.startswith(STRIP) else os.path.basename(pth)
    rel = rel.replace('\\', '/').lstrip('/')
    out_path = os.path.join(DEST_ROOT, rel.replace('/', os.sep))
    os.makedirs(os.path.dirname(out_path), exist_ok=True)
    # FBX binary
    with open(out_path, 'wb') as f:
        f.write(t.extractfile(files['asset']).read())
    fbx_written += 1
    # author meta (Humanoid rig + clip definitions), keep original GUID
    if 'asset.meta' in files:
        with open(out_path + '.meta', 'wb') as f:
            f.write(t.extractfile(files['asset.meta']).read())
        meta_written += 1
    sub = os.path.dirname(rel) or '(root)'
    subfolders[sub] += 1

print('FBX written:', fbx_written)
print('META written:', meta_written)
print('Sub-folder distribution:')
for s, c in sorted(subfolders.items(), key=lambda x: -x[1]):
    print('  %-24s %d' % (s, c))
print('DEST:', DEST_ROOT)
