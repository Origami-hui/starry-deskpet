"""Delta-sync the compiled player into an already extracted folder.

Unity only rewrites a handful of files under StarryDeskPet_Data when the C# code or
Resources change (typically Managed/Assembly-CSharp.dll plus resources.*). Copying just
those changed files is enough to update an extracted install - no zip rebuild needed.

Usage: python Build/sync_delta.py    (syncs Release and the user's test folder if present)
"""
import os
import shutil
import hashlib

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
BUILD = os.path.join(ROOT, "Build")
TARGETS = [
    os.path.join(ROOT, "Release"),
    os.path.join(ROOT, "StarryDeskPet-Windows-x64", "StarryDeskPet"),
]
# Build-only files that must never be copied into a player folder.
SKIP_TOP = {
    "Shots", "build", "build_tmp", "dist", "asar_extract", "iconsrc", "vrm_backup", "trim-backup", "wechat_profile_build", "trim-backup", "wechat_profile_build",
    "backup_host_20261219", "audio_probe", "dsh-runtime-cache", "SplashLauncher.exe", "SplashLauncher.spec",
    "InsideOut.ico", "ProjectSettings.before_icon.asset",
    "AvatarAnimatorControllerV2.backup.controller", "starry_expr_2048_backup.vrm",
    "whiteform.ps1",
}
# Debug screenshots from transparency checks must never re-enter a player folder.
ALPHA_DEBUG = {"alpha_check.png", "alpha_crop.png", "alpha_full_small.png"}
# The user owns these; never overwrite them.
SKIP_NAMES = {"SplashLauncher.exe", "启动桌宠.txt"} | ALPHA_DEBUG
# Only these top-level entries belong to the shipped player. Build/ also holds profile-variant
# builds (StarryDeskPet_cursor.exe / _speakup / _wechat and their _Data folders) produced by
# separate workflows; a blanket walk used to copy them into Release and the test folder.
PLAYER_ROOT_ENTRIES = {
    "StarryDeskPet.exe", "StarryDeskPet_Data",
    "UnityPlayer.dll", "UnityCrashHandler64.exe", "MonoBleedingEdge",
}


def md5(path):
    h = hashlib.md5()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def player_files():
    out = {}
    for base, dirs, files in os.walk(BUILD):
        rel = os.path.relpath(base, BUILD)
        if rel == ".":
            dirs[:] = [d for d in dirs if d in PLAYER_ROOT_ENTRIES and d not in SKIP_TOP]
            files = [f for f in files if f in PLAYER_ROOT_ENTRIES]
        for f in files:
            if f in SKIP_NAMES or f.endswith(".meta"):
                continue
            relpath = os.path.relpath(os.path.join(base, f), BUILD)
            out[relpath] = os.path.join(base, f)
    return out


def purge_dsh_runtime(root):
    """Remove a stale bundled dsh-runtime directory (the runtime is downloaded on demand now)."""
    stale = os.path.join(root, "StarryDeskPet_Data", "StreamingAssets", "dsh-runtime")
    if os.path.isdir(stale):
        try:
            shutil.rmtree(stale)
            print("removed stale bundled dsh-runtime:", stale)
        except OSError as e:
            print("WARN could not remove", stale, e)


def purge_stale_bundled_skills(dst_root):
    """Remove bundled skills that no longer ship with the build (user skills live in persistentDataPath)."""
    src_skills = os.path.join(BUILD, "StarryDeskPet_Data", "StreamingAssets", "skills")
    dst_skills = os.path.join(dst_root, "StarryDeskPet_Data", "StreamingAssets", "skills")
    if not (os.path.isdir(src_skills) and os.path.isdir(dst_skills)):
        return
    wanted = set(os.listdir(src_skills))
    for name in os.listdir(dst_skills):
        if name in wanted or name.endswith(".meta"):
            continue
        path = os.path.join(dst_skills, name)
        try:
            if os.path.isdir(path):
                shutil.rmtree(path)
            else:
                os.unlink(path)
            print("removed stale bundled skill:", os.path.relpath(path, dst_root))
        except OSError as e:
            print("WARN could not remove", path, e)


def purge_profile_variants(dst_root):
    """Remove profile-variant player copies (StarryDeskPet_<profile>.exe / _Data) that must not
    ship in the release or test folder."""
    for name in os.listdir(dst_root):
        if (not name.startswith("StarryDeskPet_") or name == "StarryDeskPet_Data" or
                not (name.endswith(".exe") or name.endswith("_Data"))):
            continue
        path = os.path.join(dst_root, name)
        try:
            if os.path.isdir(path):
                shutil.rmtree(path)
            else:
                os.unlink(path)
            print("removed profile variant:", name, "from", dst_root)
        except OSError as e:
            print("WARN could not remove", path, e)


def sync(dst_root):
    if not os.path.isdir(dst_root):
        print("skip (missing target):", dst_root)
        return
    purge_dsh_runtime(dst_root)
    purge_profile_variants(dst_root)
    purge_stale_bundled_skills(dst_root)
    changed = 0
    for name in ALPHA_DEBUG:
        stale = os.path.join(dst_root, name)
        if os.path.isfile(stale):
            try:
                os.unlink(stale)
                print("removed stale", name, "from", dst_root)
            except OSError:
                pass
    for rel, src in player_files().items():
        dst = os.path.join(dst_root, rel)
        if os.path.isfile(dst) and os.path.getsize(dst) == os.path.getsize(src) and md5(dst) == md5(src):
            continue
        # Never copy a target-owned launcher over the user's copy.
        if os.path.basename(rel) in SKIP_NAMES:
            continue
        os.makedirs(os.path.dirname(dst), exist_ok=True)
        shutil.copy2(src, dst)
        print("updated", rel, os.path.getsize(src))
        changed += 1
    print("synced", dst_root, "changed=", changed)


if __name__ == "__main__":
    purge_dsh_runtime(BUILD)
    for t in TARGETS:
        sync(t)
