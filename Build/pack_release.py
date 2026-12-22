import os, zipfile, shutil

PROJECT_ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
root = os.path.join(PROJECT_ROOT, "Release")
build = os.path.join(PROJECT_ROOT, "Build")
out = os.path.join(PROJECT_ROOT, "StarryDeskPet-Windows-x64.zip")
test_dir = os.path.join(PROJECT_ROOT, "StarryDeskPet-Windows-x64", "StarryDeskPet")
skip_dirs = {"Shots"}
# User owns these two; never repackage or overwrite them.
skip_files = {"SplashLauncher.exe", "启动桌宠.txt",
              "alpha_check.png", "alpha_crop.png", "alpha_full_small.png"}
# Transparency-check screenshots are debug artifacts, not part of the shipped player.
alpha_debug = ("alpha_check.png", "alpha_crop.png", "alpha_full_small.png")


def copy_tree(src, dst):
    for base, dirs, files in os.walk(src):
        rel = os.path.relpath(base, src)
        target = dst if rel == "." else os.path.join(dst, rel)
        os.makedirs(target, exist_ok=True)
        for f in files:
            shutil.copy2(os.path.join(base, f), os.path.join(target, f))


def purge_dsh_runtime(player_root):
    """The DSH runtime is downloaded on demand into persistentDataPath, not shipped in the
    player. Unity keeps stale StreamingAssets on incremental builds and copy_tree only adds, so
    explicitly drop any old bundled copy from a player tree before packaging/syncing."""
    stale = os.path.join(player_root, "StarryDeskPet_Data", "StreamingAssets", "dsh-runtime")
    if os.path.isdir(stale):
        shutil.rmtree(stale)
        print("removed stale bundled dsh-runtime:", stale)


# 0) Drop the legacy loose WeChat profile tree that older builds copied into the output.
#    Unity does not delete StreamingAssets that disappeared from Assets on an incremental
#    build, and copy_tree below only adds/overwrites. Without this the 85 MB / 3500-file
#    folder stays in Release (and in the zip) next to the new single wechat-profile/web.zip.
for stale in (
    os.path.join(build, "StarryDeskPet_Data", "StreamingAssets", "wechat-profile", "web"),
    os.path.join(root, "StarryDeskPet_Data", "StreamingAssets", "wechat-profile", "web"),
):
    if os.path.isdir(stale):
        shutil.rmtree(stale)
        print("removed stale", stale)

# 0b) Drop stale alpha-check screenshots that older delta syncs copied to the release root.
for name in alpha_debug:
    stale = os.path.join(root, name)
    if os.path.isfile(stale):
        os.unlink(stale)
        print("removed stale", stale)

# 1) Bring the FRESHLY COMPILED player into the release tree. Without this the zip and the
#    test folder silently keep the previous build's Assembly-CSharp.dll ("nothing changed").
purge_dsh_runtime(build)
shutil.copy2(os.path.join(build, "StarryDeskPet.exe"),
             os.path.join(root, "StarryDeskPet.exe"))
copy_tree(os.path.join(build, "StarryDeskPet_Data"),
          os.path.join(root, "StarryDeskPet_Data"))
purge_dsh_runtime(root)

# 2) Package the release tree, minus the two user-owned files.
tmp = out + ".tmp"
count = 0
with zipfile.ZipFile(tmp, "w", zipfile.ZIP_DEFLATED, compresslevel=6) as z:
    for base, dirs, files in os.walk(root):
        rel = os.path.relpath(base, root)
        if rel == ".":
            dirs[:] = [d for d in dirs if d not in skip_dirs]
            rel = ""
        for f in files:
            if rel == "" and f in skip_files:
                continue
            src = os.path.join(base, f)
            arc = os.path.join("StarryDeskPet", rel, f) if rel else os.path.join("StarryDeskPet", f)
            z.write(src, arc)
            count += 1
    print("added", count)

os.replace(tmp, out)
print("done", os.path.getsize(out))

# 3) Keep the user's actual test folder in sync. The launcher and readme there are untouched.
#    If the pet is running from that folder the exe is locked; skip cleanly instead of failing
#    the whole export (Release + zip are already complete).
if os.path.isdir(test_dir):
    try:
        shutil.copy2(os.path.join(root, "StarryDeskPet.exe"),
                     os.path.join(test_dir, "StarryDeskPet.exe"))
        copy_tree(os.path.join(root, "StarryDeskPet_Data"),
                  os.path.join(test_dir, "StarryDeskPet_Data"))
        purge_dsh_runtime(test_dir)
        print("synced", test_dir)
    except PermissionError as e:
        print("SKIPPED sync (file in use):", e)
        print("Close StarryDeskPet and extract the new zip, or re-run pack_release.py.")
