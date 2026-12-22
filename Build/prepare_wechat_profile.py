"""Build the bundled DSH web-profile template that carries the @xmanrui/dsh-im plugin.

The pet's own bundled DSH runtime (Assets/StreamingAssets/dsh-runtime/*.exe, DSH 0.2.3-alpha.3)
installs plugins by forwarding `dsh plugin --profile web add ...` to pnpm. End-user machines are
not guaranteed to have pnpm (or a healthy npm registry), so we build the profile ONCE here and
ship it as a template under Assets/StreamingAssets/wechat-profile/web. On first enable, the pet
copies it into %persistentDataPath%/dsh-im-home/profiles/web and boots `--profile web`.

Key details:
  * `--config.node-linker=hoisted` -> flat node_modules with real files, no symlinks/junctions,
    so the template survives a plain recursive copy to another directory (verified).
  * explicit npmjs registry: a machine-wide taobao mirror with an expired certificate otherwise
    fails the install.
  * pnpm itself is borrowed from the locally installed DSH Desktop runtime when it is not on PATH.

Usage:  python Build/prepare_wechat_profile.py
"""
import json
import os
import shutil
import subprocess
import sys
import time
import zipfile

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))


def _find_runtime_exe():
    """DSH runtime is no longer shipped in Assets/StreamingAssets; look in the dev cache or the
    on-demand installed copy under persistentDataPath."""
    candidates = [
        os.path.join(ROOT, "Build", "dsh-runtime-cache", "deepseek-harness-sdk-runtime-win-x64.exe"),
        os.path.join(os.environ.get("LOCALAPPDATA", ""), "Low", "DefaultCompany",
                     "Starry Desk Pet", "dsh-runtime", "deepseek-harness-sdk-runtime-win-x64.exe"),
    ]
    for p in candidates:
        if os.path.isfile(p):
            return p
    return candidates[0]


RUNTIME_EXE = _find_runtime_exe()
OUT_ZIP = os.path.join(ROOT, "Assets", "StreamingAssets", "wechat-profile", "web.zip")
LEGACY_DIR = os.path.join(ROOT, "Assets", "StreamingAssets", "wechat-profile", "web")
STAGING = os.path.join(ROOT, "Build", "wechat_profile_build")
PLUGIN = "@xmanrui/dsh-im@5.14.1"
REGISTRY = "https://registry.npmjs.org/"

DESKTOP_DEPS = os.path.join(
    os.environ.get("LOCALAPPDATA", ""), "Programs", "DeepSeek Harness", "resources",
    "runtime", "primary-runtime", "dependencies")


def ensure_pnpm_shim():
    """Return a directory to prepend to PATH that contains a `pnpm` shim, or None if PATH works."""
    if shutil.which("pnpm"):
        return None
    node = os.path.join(DESKTOP_DEPS, "node", "bin", "node.exe")
    pnpm_cjs = os.path.join(DESKTOP_DEPS, "pnpm", "bin", "pnpm.cjs")
    if not (os.path.isfile(node) and os.path.isfile(pnpm_cjs)):
        raise SystemExit("pnpm not on PATH and DSH Desktop's bundled pnpm was not found at " + DESKTOP_DEPS)
    bin_dir = os.path.join(STAGING, "bin")
    os.makedirs(bin_dir, exist_ok=True)
    with open(os.path.join(bin_dir, "pnpm.cmd"), "w", encoding="ascii", newline="\r\n") as f:
        f.write('@echo off\n"%s" "%s" %%*\n' % (node, pnpm_cjs))
    return bin_dir


# ---- pruning ---------------------------------------------------------------
# The pet only ever uses the WeChat (weixin) channel. Everything below is either an
# optional dependency for other channels, docs/tests/type stubs, or the plugin's npm
# source copy that the bundled lib/*.js already contains. Removing them shrinks the
# template from ~81 MB / 3560 files to ~25 MB / ~1580 files (~7.5 MB zipped).
PRUNE_PATHS = [
    "node_modules/@img/sharp-win32-x64",       # optional (WhatsApp image resize only)
    "node_modules/sharp",
    "node_modules/@tencent-qqmail/agently-cli-win32-x64",  # optional (QQ mail only)
    "node_modules/@tencent-qqmail/agently-cli",
    "node_modules/@matrix-org/olm",            # Matrix channel only
    "node_modules/@xmanrui/dsh-im/plugin-src", # build-time sources (lib is bundled)
    "node_modules/@xmanrui/dsh-im/src",        # source copy, not imported at runtime
    "node_modules/@xmanrui/dsh-im/docs",
    "node_modules/@xmanrui/dsh-im/scripts",
    "node_modules/@xmanrui/dsh-im/assets/sponsors",
    "node_modules/@xmanrui/dsh-im/assets/logo_cn.png",
    "node_modules/@xmanrui/dsh-im/assets/logo-dsh-im-chinese-readme-3x2.png",
    "node_modules/@xmanrui/dsh-im/assets/logo-dsh-im-connecting-readme-3x2.png",
    "node_modules/@xmanrui/dsh-im/assets/logo-dsh-im-connecting-square-v4.png",
    "node_modules/@xmanrui/dsh-im/README.md",
    "node_modules/@xmanrui/dsh-im/README.en.md",
    "node_modules/@xmanrui/dsh-im/PROACTIVE_DELIVERY.md",
    "node_modules/@xmanrui/dsh-im/PROACTIVE_DELIVERY.en.md",
    "node_modules/@xmanrui/dsh-im/THIRD_PARTY_NOTICES.md",
]
STRIP_DIR_NAMES = {"test", "tests", "__tests__", "docs", "doc", "example", "examples", ".github"}
STRIP_EXTS = (".d.ts", ".map", ".md", ".markdown", ".tsbuildinfo")


def prune_profile(profile):
    """Strip non-runtime files from the installed profile in place."""
    for rel in PRUNE_PATHS:
        p = os.path.join(profile, rel.replace("/", os.sep))
        if os.path.isdir(p):
            shutil.rmtree(p)
        elif os.path.exists(p):
            os.remove(p)

    node_modules = os.path.join(profile, "node_modules")
    for base, dirs, files in os.walk(node_modules, topdown=True):
        for d in list(dirs):
            if d.lower() in STRIP_DIR_NAMES:
                shutil.rmtree(os.path.join(base, d), ignore_errors=True)
                dirs.remove(d)
        for name in files:
            low = name.lower()
            if low.endswith(STRIP_EXTS):
                try:
                    os.remove(os.path.join(base, name))
                except OSError:
                    pass


def build_zip(profile, zip_path):
    """Write the pruned profile as one deterministic, forward-slash zip archive."""
    os.makedirs(os.path.dirname(zip_path), exist_ok=True)
    tmp = zip_path + ".tmp"
    count = 0
    with zipfile.ZipFile(tmp, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as z:
        for base, dirs, files in os.walk(profile):
            dirs.sort()
            for name in sorted(files):
                p = os.path.join(base, name)
                arc = os.path.relpath(p, profile).replace(os.sep, "/")
                z.write(p, arc)
                count += 1
    os.replace(tmp, zip_path)
    return count


def main():
    if not os.path.isfile(RUNTIME_EXE):
        raise SystemExit("runtime exe missing: " + RUNTIME_EXE)

    if os.path.isdir(STAGING):
        shutil.rmtree(STAGING)
    home = os.path.join(STAGING, "home")
    os.makedirs(home, exist_ok=True)

    shim = ensure_pnpm_shim()
    env = os.environ.copy()
    env["DSH_HOME"] = home
    if shim:
        env["PATH"] = shim + os.pathsep + env.get("PATH", "")
    env["npm_config_registry"] = REGISTRY

    cmd = [RUNTIME_EXE, "plugin", "--profile", "web", "add", "-w", PLUGIN,
           "--registry=" + REGISTRY, "--config.node-linker=hoisted"]
    print("== installing", PLUGIN, "==")
    rc = subprocess.call(cmd, cwd=STAGING, env=env)
    if rc != 0:
        raise SystemExit("pnpm install failed with exit code %d" % rc)

    profile = os.path.join(home, "profiles", "web")
    pkg_path = os.path.join(profile, "package.json")
    if not os.path.isfile(pkg_path):
        raise SystemExit("profile was not created: " + pkg_path)
    with open(pkg_path, "r", encoding="utf-8") as f:
        pkg = json.load(f)
    bundles = (pkg.get("dsh") or {}).get("profile", {}).get("bundles") or []
    if "@xmanrui/dsh-im" not in bundles:
        raise SystemExit("plugin bundle missing in profile package.json: %r" % bundles)
    installed = os.path.join(profile, "node_modules", "@xmanrui", "dsh-im", "package.json")
    if not os.path.isfile(installed):
        raise SystemExit("plugin not installed: " + installed)
    with open(installed, "r", encoding="utf-8") as f:
        version = json.load(f).get("version")

    # Refuse to ship a template with symlinks/junctions (they break after a plain copy).
    links = []
    for base, dirs, files in os.walk(profile):
        for name in list(dirs) + list(files):
            p = os.path.join(base, name)
            if os.path.islink(p):
                links.append(p)
    if links:
        raise SystemExit("template contains symlinks, relink with node-linker=hoisted: %r" % links[:5])

    stamp = {
        "plugin": "@xmanrui/dsh-im@" + str(version),
        "templateRevision": 2,
        "pruned": True,
        "builtAt": time.strftime("%Y-%m-%d %H:%M:%S"),
    }
    with open(os.path.join(profile, ".template.json"), "w", encoding="utf-8") as f:
        json.dump(stamp, f, ensure_ascii=False, indent=2)

    prune_profile(profile)
    entries = build_zip(profile, OUT_ZIP)
    if os.path.isdir(LEGACY_DIR):
        shutil.rmtree(LEGACY_DIR)
    if os.path.exists(LEGACY_DIR + ".meta"):
        os.remove(LEGACY_DIR + ".meta")

    print("== template zip written:", OUT_ZIP, "entries=%d size=%.1f MB" % (
        entries, os.path.getsize(OUT_ZIP) / 1048576.0))
    print("== stamp:", json.dumps(stamp, ensure_ascii=False))
    return 0


if __name__ == "__main__":
    sys.exit(main())
