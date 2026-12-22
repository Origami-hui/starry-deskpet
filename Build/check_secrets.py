"""Fail if tracked / staged files contain API keys or other secrets.

Usage:
    python Build/check_secrets.py            # scan every tracked file
    python Build/check_secrets.py --staged   # scan files staged in the index (pre-commit hook)

Exit code 0 = clean, 1 = findings printed. No third-party deps.
"""
import os
import re
import subprocess
import sys

MAX_BYTES = 4 * 1024 * 1024
TEXT_EXTENSIONS = {
    ".cs", ".py", ".md", ".txt", ".json", ".jsonl", ".yml", ".yaml", ".xml", ".csv",
    ".sh", ".bat", ".cmd", ".ps1", ".cfg", ".conf", ".ini", ".env", ".asset", ".meta",
    ".unity", ".prefab", ".controller", ".anim", ".mat", ".overridecontroller", ".spec",
    ".html", ".js", ".ts", ".tsx", ".jsx", ".css", ".toml", ".properties", ".gradle",
}

PATTERNS = [
    ("private key", re.compile(r"-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----")),
    ("API key (sk-...)", re.compile(r"\bsk-[A-Za-z0-9_-]{20,}\b")),
    ("AWS access key", re.compile(r"\bAKIA[0-9A-Z]{16}\b")),
    ("GitHub token", re.compile(r"\bgh[pousr]_[A-Za-z0-9]{30,}\b")),
    ("Google API key", re.compile(r"\bAIza[0-9A-Za-z_-]{30,}\b")),
    ("Slack token", re.compile(r"\bxox[baprs]-[A-Za-z0-9-]{10,}")),
    ("hard-coded credential",
     re.compile(r"(?i)\b(?:api[_-]?key|access[_-]?key|secret[_-]?key|app[_-]?secret|"
                r"access[_-]?token|auth[_-]?token|password|passwd)\b"
                r"\s*[:=]\s*[\"'][A-Za-z0-9_\-./+=]{16,}[\"']")),
]

FORBIDDEN_NAMES = re.compile(
    r"(^|/)(\.env(\..*)?|id_rsa.*|id_ed25519.*|secrets?\.json|credentials?\.json)$", re.I)
FORBIDDEN_EXTS = {".pem", ".key", ".pfx", ".p12", ".keystore"}


def git(*args):
    return subprocess.check_output(["git"] + list(args))


def list_files(staged):
    if staged:
        raw = git("diff", "--cached", "--name-only", "--diff-filter=ACMR", "-z")
    else:
        raw = git("ls-files", "-z")
    return [p for p in raw.decode("utf-8", "surrogateescape").split("\0") if p]


def is_text(path):
    ext = os.path.splitext(path)[1].lower()
    if ext in TEXT_EXTENSIONS:
        return True
    if ext and ext not in (".pyc", ".dll", ".exe", ".zip", ".whl", ".bin", ".vrm",
                           ".wav", ".mp3", ".ogg", ".png", ".jpg", ".jpeg", ".ico",
                           ".exr", ".bundle", ".fbx", ".pdf"):
        # unknown text-ish extension: sniff the first bytes below
        pass
    return ext not in (".pyc", ".dll", ".exe", ".zip", ".whl", ".bin", ".vrm",
                       ".wav", ".mp3", ".ogg", ".png", ".jpg", ".jpeg", ".ico",
                       ".exr", ".bundle", ".fbx", ".pdf")


def scan_file(path):
    findings = []
    name = os.path.basename(path)
    if FORBIDDEN_NAMES.search(path) or os.path.splitext(name)[1].lower() in FORBIDDEN_EXTS:
        findings.append((path, 0, "secret-bearing filename"))
    if not os.path.isfile(path) or os.path.getsize(path) > MAX_BYTES:
        return findings
    if not is_text(path):
        return findings
    try:
        data = open(path, "rb").read()
    except OSError:
        return findings
    if b"\x00" in data[:4096]:
        return findings
    text = data.decode("utf-8", "ignore")
    for lineno, line in enumerate(text.splitlines(), 1):
        if len(line) > 4000:
            line = line[:4000]
        for label, rx in PATTERNS:
            m = rx.search(line)
            if m:
                findings.append((path, lineno, label + ": " + m.group(0)[:80]))
                break
    return findings


def main():
    staged = "--staged" in sys.argv[1:]
    files = list_files(staged)
    findings = []
    for f in files:
        findings.extend(scan_file(f))
    if findings:
        print("check_secrets: potential secrets found (%d):" % len(findings))
        for path, line, why in findings[:80]:
            loc = "%s:%d" % (path, line) if line else path
            print("  " + loc + "  [" + why + "]")
        print("\nRemove the value from the files and from git history before pushing.")
        return 1
    print("check_secrets: clean (%d %s files scanned)" %
          (len(files), "staged" if staged else "tracked"))
    return 0


if __name__ == "__main__":
    sys.exit(main())
